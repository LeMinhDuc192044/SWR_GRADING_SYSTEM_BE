using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Application.Common;
using Application.Common.Interfaces;
using Application.DTOs.GradingDiaries;
using Application.DTOs.Submissions;
using Application.Interfaces;
using Domain.Entities;
using Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace Application.Services;

public sealed class SubmissionService : ISubmissionService
{
    private readonly IApplicationDbContext _db;
    private readonly ISupabaseStorage _storage;
    private readonly IGeminiAIService _gemini;
    private readonly IImageUrlProvider _imageUrls;
    private readonly ISubmissionGradingService? _gradingService;

    public SubmissionService(
        IApplicationDbContext db,
        ISupabaseStorage storage,
        IGeminiAIService gemini,
        IImageUrlProvider imageUrls,
        ISubmissionGradingService? gradingService = null)
    {
        _db = db;
        _storage = storage;
        _gemini = gemini;
        _imageUrls = imageUrls;
        _gradingService = gradingService;
    }

    public async Task<Result<UploadSubmissionsResultDTO>> UploadSubmissionsAsync(
        IReadOnlyList<IDocumentFile> files, Guid currentUserId, Guid? examinationSessionId = null, CancellationToken ct = default)
    {
        var summaries = new List<UploadedSubmissionSummaryDTO>();
        var session = examinationSessionId.HasValue
            ? await _db.ExaminationSessions.AsNoTracking()
                .Include(item => item.Examination).ThenInclude(examination => examination.Semester)
                .FirstOrDefaultAsync(item => item.ExaminationSessionId == examinationSessionId.Value, ct)
            : await ResolveDefaultSessionAsync(ct);
        var sessionId = session?.ExaminationSessionId;
        var paperSetId = session?.PaperSetId ?? (await _db.PaperSets.AsNoTracking().Where(p => p.PaperSetId != Guid.Empty).OrderByDescending(p => p.PaperSetId).FirstOrDefaultAsync(ct))?.PaperSetId;

        if (session is null)
            return Result<UploadSubmissionsResultDTO>.Failure("Examination session not found.", "EXAMINATION_SESSION_NOT_FOUND");
        // Submissions are uploaded only after the examination session has ended.
        if (session.Status != ExaminationSessionStatus.ENDED)
            return Result<UploadSubmissionsResultDTO>.Failure(
                $"Cannot upload submissions for an examination session that is {session.Status}. The examination session must be ENDED.",
                "EXAMINATION_SESSION_NOT_ENDED");
        if (!paperSetId.HasValue)
            return Result<UploadSubmissionsResultDTO>.Failure("An examination session must be linked to a paper set.", "PAPER_SET_NOT_LINKED");

        // The diagram of each question (and its elements) is needed to connect every extracted
        // answer to the diagram element the question is graded against.
        var questions = await _db.Questions.AsNoTracking()
            .Include(question => question.Diagram)
                .ThenInclude(diagram => diagram!.Elements)
            .Where(question => question.PaperSetId == paperSetId.Value)
            .OrderBy(question => question.Title)
            .ToListAsync(ct);

        var roomStudentIds = sessionId.HasValue
            ? await _db.StudentExaminationSessions.AsNoTracking()
                .Where(ses => ses.ExaminationSessionId == sessionId.Value)
                .Select(ses => ses.StudentId)
                .ToListAsync(ct)
            : [];

        // Only the students on this session's roster can have a submission uploaded for it.
        var students = roomStudentIds.Count > 0
            ? await _db.Students.AsNoTracking()
                .Where(student => !student.IsDeleted && roomStudentIds.Contains(student.Id))
                .ToListAsync(ct)
            : [];

        if (students.Count == 0)
            return Result<UploadSubmissionsResultDTO>.Failure(
                "The examination session has no students. Add students to the session before uploading submissions.",
                "EXAM_SESSION_ROSTER_EMPTY");

        var staff = await _db.Staff.AsNoTracking().FirstOrDefaultAsync(item => item.Id == currentUserId, ct);
        if (staff is null)
            return Result<UploadSubmissionsResultDTO>.Failure("The current user is not a staff member.", "STAFF_NOT_FOUND");
        if (staff.Role != UserRole.Examiner)
            return Result<UploadSubmissionsResultDTO>.Failure("Only examiners can upload submissions.", "FORBIDDEN");

        foreach (var file in files)
        {
            // Exam-session bundle: root folder -> student folders -> one inner archive per student.
            var bundleSummaries = await TryProcessExamSessionBundleAsync(
                file, session, staff.Id, questions, students, ct);

            if (bundleSummaries is not null)
            {
                summaries.AddRange(bundleSummaries);
                continue;
            }

            // Everything else keeps the existing behaviour.
            foreach (var package in await ExtractPackagesFromFileAsync(file, ct))
            {
                var summary = await ProcessPackageAsync(package, sessionId!.Value, staff.Id, questions, students, ct);
                summaries.Add(summary);
            }
        }


        return Result<UploadSubmissionsResultDTO>.Success(new UploadSubmissionsResultDTO
        {
            TotalUploaded = summaries.Count,
            TotalSucceeded = summaries.Count(item => item.IsSuccess),
            Submissions = summaries
        });
    }

    // ------------------------------------------------------------ exam-session bundle

    /// <summary>
    /// Returns null when the uploaded file is not an exam-session bundle, so the caller
    /// falls back to the existing flat / single-student pipeline.
    /// </summary>
    private async Task<IReadOnlyList<UploadedSubmissionSummaryDTO>?> TryProcessExamSessionBundleAsync(
        IDocumentFile file,
        ExaminationSession session,
        Guid staffId,
        IReadOnlyList<Question> questions,
        IReadOnlyList<Student> students,
        CancellationToken ct)
    {
        if (!SubmissionArchive.IsArchiveExtension(Path.GetExtension(file.FileName)))
            return null;

        // Reject oversized archives before buffering the whole file into memory.
        if (file.Length > SubmissionArchive.MaxArchiveBytes)
        {
            return
            [
                new UploadedSubmissionSummaryDTO
                {
                    SubmissionFile = file.FileName,
                    IsSuccess = false,
                    ErrorMessage = "Submission file exceeds the 500 MB limit."
                }
            ];
        }

        byte[] bytes;
        using (var buffer = new MemoryStream())
        {
            await file.CopyToAsync(buffer, ct);
            bytes = buffer.ToArray();
        }

        IReadOnlyList<SubmissionArchive.RawEntry> entries;
        try
        {
            using var archiveStream = new MemoryStream(bytes, writable: false);
            entries = SubmissionArchive.ReadEntries(archiveStream);
        }
        catch
        {
            // A broken archive is reported by the regular pipeline with its original message.
            return null;
        }

        if (entries.Count == 0 || !SubmissionArchive.IsExamSessionBundle(entries))
            return null;

        var results = new List<UploadedSubmissionSummaryDTO>();

        // The bundle normally sits inside one exam-session folder.
        var topSegments = entries
            .Select(entry => entry.RelativePath.Split('/', StringSplitOptions.RemoveEmptyEntries)[0])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var rootFolder = topSegments.Count == 1 && entries.All(entry => entry.RelativePath.Contains('/'))
            ? topSegments[0]
            : string.Empty;

        if (!string.IsNullOrWhiteSpace(rootFolder) && !MatchesExaminationSessionFolder(rootFolder, session))
        {
            results.Add(BundleFailure(
                file.FileName,
                rootFolder,
                null,
                "EXAM_SESSION_FOLDER_MISMATCH",
                $"Folder '{rootFolder}' does not match examination session '{session.ExaminationCode}'."));
            return results;
        }

        // Student folders are the first segment below the root folder; files directly in the
        // root are junk for this layout. Folders are handled in sorted order so duplicates are stable.
        var studentFolders = entries
            .Select(entry => new
            {
                Entry = entry,
                Relative = rootFolder.Length == 0
                    ? entry.RelativePath
                    : entry.RelativePath[(rootFolder.Length + 1)..]
            })
            .Where(item => item.Relative.Contains('/'))
            .GroupBy(item => item.Relative.Split('/')[0], StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (studentFolders.Count == 0)
        {
            results.Add(BundleFailure(
                file.FileName, rootFolder, null, "NO_STUDENT_FOLDERS",
                "The exam-session bundle does not contain any student folder."));
            return results;
        }

        var processedCodes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // Codes that cannot be uploaded are collected here and reported once, as a list, after the
        // whole bundle has been processed, so every valid student is still uploaded.
        var notInSessionCodes = new List<string>();
        var notFoundCodes = new List<string>();

        foreach (var folder in studentFolders)
        {
            var folderName = folder.Key;
            var folderEntries = folder.Select(item => item.Entry).ToList();

            try
            {
                // 1. Student code from the folder name, else from the inner archive name.
                if (!StudentCodeParser.TryExtract(folderName, out var folderCode))
                {
                    var innerArchive = folderEntries.FirstOrDefault(entry =>
                        SubmissionArchive.IsArchiveExtension(entry.Extension));

                    if (innerArchive is null ||
                        !StudentCodeParser.TryExtract(
                            Path.GetFileNameWithoutExtension(innerArchive.FileName), out folderCode))
                    {
                        results.Add(BundleFailure(
                            file.FileName, folderName, null, "STUDENT_CODE_NOT_FOUND_IN_NAME",
                            $"No student code found in folder name '{folderName}'."));
                        continue;
                    }
                }

                folderCode = StudentCodeParser.Normalize(folderCode);

                // 2. Duplicate student folder within the same bundle.
                if (processedCodes.TryGetValue(folderCode, out var firstFolder))
                {
                    results.Add(BundleFailure(
                        file.FileName, folderName, folderCode, "DUPLICATE_STUDENT_FOLDER",
                        $"Student code {folderCode} appears in more than one folder: '{firstFolder}' and '{folderName}'."));
                    continue;
                }

                // 3. The student must exist and belong to this examination session's roster.
                var student = students.FirstOrDefault(item =>
                    item.StudentCode.Equals(folderCode, StringComparison.OrdinalIgnoreCase));

                if (student is null)
                {
                    var existsInDatabase = await _db.Students.AsNoTracking()
                        .AnyAsync(item => item.StudentCode.ToUpper() == folderCode && !item.IsDeleted, ct);

                    if (existsInDatabase)
                        AddDistinctCode(notInSessionCodes, folderCode);
                    else
                        AddDistinctCode(notFoundCodes, folderCode);

                    continue;
                }

                // 4. Exactly one inner archive per student folder.
                var innerArchives = folderEntries
                    .Where(entry => SubmissionArchive.IsArchiveExtension(entry.Extension))
                    .ToList();

                if (innerArchives.Count == 0)
                {
                    results.Add(BundleFailure(
                        file.FileName, folderName, folderCode, "NO_SUBMISSION_ARCHIVE",
                        $"Folder '{folderName}' does not contain a .zip or .rar submission."));
                    continue;
                }

                if (innerArchives.Count > 1)
                {
                    results.Add(BundleFailure(
                        file.FileName, folderName, folderCode, "MULTIPLE_SUBMISSION_ARCHIVES",
                        $"Folder '{folderName}' contains {innerArchives.Count} archives; exactly one is required."));
                    continue;
                }

                var inner = innerArchives[0];

                // 5. The inner archive must not name a different student.
                if (StudentCodeParser.TryExtract(
                        Path.GetFileNameWithoutExtension(inner.FileName), out var innerCode) &&
                    !string.Equals(
                        StudentCodeParser.Normalize(innerCode), folderCode, StringComparison.OrdinalIgnoreCase))
                {
                    results.Add(BundleFailure(
                        file.FileName, folderName, folderCode, "STUDENT_CODE_MISMATCH",
                        $"Folder '{folderName}' holds an archive for student {innerCode}."));
                    continue;
                }

                // From here on the folder is valid: only now does it claim the student code,
                // so an invalid folder can never block a valid folder for the same student.
                processedCodes[folderCode] = folderName;

                // 6. Hand the inner archive to the existing pipeline, hinted with the clean code only.
                using var innerStream = new MemoryStream(inner.Data, writable: false);
                var packages = SubmissionArchive.ReadPackages(innerStream, inner.FileName);

                foreach (var package in packages)
                {
                    var hinted = package with
                    {
                        StudentHints = [folderCode],
                        DisplayFileName = $"{folderName}/{package.DisplayFileName}"
                    };

                    var summary = await ProcessPackageAsync(
                        hinted, session.ExaminationSessionId, staffId, questions, students, ct);

                    summary.StudentCode = folderCode;
                    summary.FolderName = folderName;
                    results.Add(summary);
                }
            }
            catch (Exception exception)
            {
                // One broken student folder must never stop the others.
                results.Add(BundleFailure(
                    file.FileName, folderName, null, "STUDENT_FOLDER_FAILED", exception.Message));
            }
        }

        // A list of every code that could not be uploaded, instead of one entry per student.
        if (notInSessionCodes.Count > 0)
        {
            results.Add(BundleFailure(
                file.FileName, null, string.Join(", ", notInSessionCodes), "STUDENT_NOT_IN_SESSION",
                $"Student codes [{string.Join(", ", notInSessionCodes)}] are not in this examination session. The other students in the bundle were still uploaded."));
        }

        if (notFoundCodes.Count > 0)
        {
            results.Add(BundleFailure(
                file.FileName, null, string.Join(", ", notFoundCodes), "STUDENT_NOT_FOUND",
                $"Student codes [{string.Join(", ", notFoundCodes)}] do not exist. The other students in the bundle were still uploaded."));
        }

        return results;
    }

    private static void AddDistinctCode(List<string> codes, string code)
    {
        if (!codes.Contains(code, StringComparer.OrdinalIgnoreCase))
            codes.Add(code);
    }

    private static UploadedSubmissionSummaryDTO BundleFailure(
        string fileName, string? folderName, string? studentCode, string errorCode, string message) => new()
    {
        SubmissionFile = string.IsNullOrWhiteSpace(folderName) ? fileName : $"{fileName}/{folderName}",
        FolderName = folderName,
        StudentCode = studentCode,
        ErrorCode = errorCode,
        IsSuccess = false,
        ErrorMessage = message
    };

    private static bool MatchesExaminationSessionFolder(string folderName, ExaminationSession session)
    {
        var normalizedFolder = NormalizeForComparison(folderName);
        if (normalizedFolder.Length == 0)
            return true;

        var candidates = new[]
        {
            session.ExaminationCode,
            session.Examination?.Name,
            session.Examination?.Semester?.SemesterCode,
            session.Examination?.Semester?.Name
        };

        var normalizedCandidates = candidates
            .Where(candidate => !string.IsNullOrWhiteSpace(candidate))
            .Select(candidate => NormalizeForComparison(candidate!))
            .Where(candidate => candidate.Length > 0)
            .ToList();

        if (normalizedCandidates.Count == 0)
            return true;

        return normalizedCandidates.Any(candidate =>
            normalizedFolder.Contains(candidate, StringComparison.Ordinal) ||
            candidate.Contains(normalizedFolder, StringComparison.Ordinal));
    }

    private static string NormalizeForComparison(string value)
        => new(value.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    private static async Task<IReadOnlyList<SubmissionArchive.ExtractedPackage>> ExtractPackagesFromFileAsync(
        IDocumentFile file,
        CancellationToken ct)
    {
        try
        {
            var extension = Path.GetExtension(file.FileName);
            if (file.Length > SubmissionArchive.MaxArchiveBytes)
                throw new InvalidDataException("Submission file exceeds the 500 MB limit.");

            using var uploadStream = new MemoryStream();
            await file.CopyToAsync(uploadStream, ct);
            uploadStream.Position = 0;

            if (extension.Equals(".rar", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".zip", StringComparison.OrdinalIgnoreCase))
            {
                return SubmissionArchive.ReadPackages(uploadStream, file.FileName);
            }

            if (extension.Equals(".docx", StringComparison.OrdinalIgnoreCase))
            {
                var bytes = uploadStream.ToArray();
                var singleContent = new SubmissionArchive.Content(
                    bytes,
                    new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                    new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase));

                return
                [
                    new SubmissionArchive.ExtractedPackage(
                        IsSuccess: true,
                        DisplayFileName: file.FileName,
                        ErrorMessage: null,
                        OriginalBytes: bytes,
                        StorageExtension: ".docx",
                        StorageContentType: file.ContentType ?? "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                        Content: singleContent,
                        StudentHints: [Path.GetFileNameWithoutExtension(file.FileName)])
                ];
            }

            throw new InvalidDataException("Only Microsoft Word (.docx), RAR (.rar), or ZIP (.zip) submissions are supported.");
        }
        catch (Exception ex)
        {
            return
            [
                new SubmissionArchive.ExtractedPackage(
                    IsSuccess: false,
                    DisplayFileName: file.FileName,
                    ErrorMessage: ex.Message,
                    OriginalBytes: [],
                    StorageExtension: Path.GetExtension(file.FileName).ToLowerInvariant(),
                    StorageContentType: "application/octet-stream",
                    Content: null,
                    StudentHints: [])
            ];
        }
    }

    private async Task<UploadedSubmissionSummaryDTO> ProcessPackageAsync(
        SubmissionArchive.ExtractedPackage package,
        Guid sessionId,
        Guid staffId,
        IReadOnlyList<Question> questions,
        IReadOnlyList<Student> students,
        CancellationToken ct)
    {
        var summary = new UploadedSubmissionSummaryDTO { SubmissionFile = package.DisplayFileName };
        if (!package.IsSuccess || package.Content is null)
        {
            summary.IsSuccess = false;
            summary.ErrorMessage = package.ErrorMessage ?? "Cannot read submission package.";
            return summary;
        }

        try
        {
            var content = package.Content;

            // The file must name a student who is on this examination session's roster, even when
            // that code belongs to an existing student of the database.
            var outsideSessionCode = await FindStudentCodeOutsideSessionAsync(package.StudentHints, content, students, ct);
            if (outsideSessionCode is not null)
            {
                summary.IsSuccess = false;
                summary.ErrorCode = "STUDENT_NOT_IN_SESSION";
                summary.StudentCode = outsideSessionCode;
                summary.ErrorMessage = $"Student code {outsideSessionCode} is not in this examination session.";
                return summary;
            }

            // The student code in the file/folder name must be the same as the code inside the document.
            var codeMismatch = FindStudentCodeMismatch(package.StudentHints, content);
            if (codeMismatch is not null)
            {
                summary.IsSuccess = false;
                summary.ErrorCode = "STUDENT_CODE_MISMATCH";
                summary.StudentCode = codeMismatch.Value.NameCode;
                summary.ErrorMessage =
                    $"Student code {codeMismatch.Value.NameCode} in the file name does not match student code {codeMismatch.Value.DocumentCode} inside the submission.";
                return summary;
            }

            var student = ResolveStudent(package.StudentHints, content, students, package.DisplayFileName);

            // The full name in the document must match the student found by the code.
            var documentName = FindStudentNameMismatch(content, student);
            if (documentName is not null)
            {
                summary.IsSuccess = false;
                summary.ErrorCode = "STUDENT_NAME_MISMATCH";
                summary.StudentCode = student.StudentCode;
                summary.ErrorMessage =
                    $"Student name '{documentName}' in the submission does not match student code {student.StudentCode} ({student.FullName}).";
                return summary;
            }


            var existing = await _db.StudentSubmissions
                .Where(s => s.StudentId == student.Id && s.ExaminationSessionId == sessionId)
                .OrderByDescending(s => s.CreatedDate)
                .ToListAsync(ct);
            var previous = existing.FirstOrDefault();

            if (existing.Count > 0)
            {
                var existingIds = existing.Select(s => s.SubmissionId).ToList();

                // A submission that has already been graded (any grading history) must not be replaced;
                // the regrade flow has to be used instead.
                var hasGradingHistory = await _db.SubmissionGradingHistories
                    .AnyAsync(h => existingIds.Contains(h.SubmissionId), ct);

                if (hasGradingHistory)
                    throw new InvalidDataException(
                        $"Student {student.StudentCode} already has a grading history in this examination session; the submission cannot be replaced.");
            }

            var submissionId = previous?.SubmissionId ?? Guid.NewGuid();
            var imagePaths = new Dictionary<int, string>();
            var extractedText = string.Empty;
            var extractedImages = new List<DocxImageDto>();

            if (content.WordDocument is not null)
            {
                using var wordStream = new MemoryStream(content.WordDocument);
                var wordContent = await _gemini.ExtractContentFromDocxAsync(wordStream, ct);
                extractedText = wordContent.Text ?? string.Empty;
                extractedImages = wordContent.Images;
            }

            for (var index = 0; index < extractedImages.Count; index++)
            {
                var image = extractedImages[index];
                if (string.IsNullOrWhiteSpace(image.Base64Data)) continue;
                var mime = image.MimeType ?? "image/png";
                var ext = mime.Contains("jpeg", StringComparison.OrdinalIgnoreCase) ? ".jpg"
                    : mime.Contains("gif", StringComparison.OrdinalIgnoreCase) ? ".gif"
                    : mime.Contains("webp", StringComparison.OrdinalIgnoreCase) ? ".webp" : ".png";
                var path = $"submissions/{submissionId}/images/image-{index + 1}{ext}";
                await _storage.UploadAsync(path, new MemoryStream(Convert.FromBase64String(image.Base64Data)), mime, ct);
                imagePaths[index + 1] = path;
            }

            var answers = questions.ToDictionary(
                question => question.QuestionId,
                _ => (Text: string.Empty, Xml: (string?)null, ImageUrl: (string?)null));

            if (!string.IsNullOrWhiteSpace(extractedText))
            {
                var extractedAnswers = await _gemini.ExtractAnswersForQuestionsAsync(extractedText, questions, extractedImages, ct);
                foreach (var answer in extractedAnswers.Where(answer => answers.ContainsKey(answer.QuestionId)))
                {
                    var imageUrl = answer.ImageIndexes.FirstOrDefault(imagePaths.ContainsKey) is var imageIndex && imageIndex > 0
                        ? imagePaths[imageIndex] : null;
                    answers[answer.QuestionId] = (answer.ExtractedText ?? string.Empty, null, imageUrl);
                }
            }

            foreach (var diagram in content.DiagramSources)
            {
                var question = questions.FirstOrDefault(item => SubmissionArchive.GetQuestionKey(item.Title) == diagram.Key);
                if (question is null) continue;
                var current = answers[question.QuestionId];
                answers[question.QuestionId] = (current.Text, diagram.Value, current.ImageUrl);
            }

            foreach (var image in content.ImageSources)
            {
                var question = questions.FirstOrDefault(item => SubmissionArchive.GetQuestionKey(item.Title) == image.Key);
                if (question is null) continue;
                var externalPath = $"submissions/{submissionId}/images/{Normalize(image.Key)}.png";
                await _storage.UploadAsync(externalPath, new MemoryStream(image.Value), "image/png", ct);
                var current = answers[question.QuestionId];
                answers[question.QuestionId] = (current.Text, current.Xml, externalPath);
            }

            var now = DateTime.UtcNow;
            var baseTitle = Path.GetFileNameWithoutExtension(Path.GetFileName(package.DisplayFileName));
            var storagePath = $"submissions/{submissionId}/{Guid.NewGuid():N}_{Normalize(baseTitle)}{package.StorageExtension}";
            using (var packageStream = new MemoryStream(package.OriginalBytes, writable: false))
            {
                await _storage.UploadAsync(storagePath, packageStream, package.StorageContentType, ct);
            }

            StudentSubmission submission;
            if (previous is null)
            {
                submission = new StudentSubmission
                {
                    SubmissionId = submissionId,
                    FileSubmissions = storagePath,
                    StudentId = student.Id,
                    Status = SubmissionStatus.Submitted,
                    CreatedDate = now,
                    UpdatedDate = now,
                    UploadedById = staffId,
                    ExaminationSessionId = sessionId
                };
                _db.StudentSubmissions.Add(submission);
            }
            else
            {
                submission = previous;
                submission.FileSubmissions = storagePath;
                submission.Status = SubmissionStatus.Submitted;
                submission.CreatedDate = now;
                submission.UpdatedDate = now;
                submission.UploadedById = staffId;

                // Old answers and old (draft) AI/review results belong to the old file: remove them.
                _db.SubmissionParsedAnswers.RemoveRange(
                    await _db.SubmissionParsedAnswers.Where(p => p.SubmissionId == previous.SubmissionId).ToListAsync(ct));
                _db.SubmissionGradingHistories.RemoveRange(
                    await _db.SubmissionGradingHistories.Where(h => h.SubmissionId == previous.SubmissionId).ToListAsync(ct));
                // A replaced submission has to be graded again, so its assignments go back to in-progress.
                var previousAssignments = await _db.Assignments
                    .Where(a => a.SubmissionId == previous.SubmissionId)
                    .ToListAsync(ct);
                foreach (var assignment in previousAssignments)
                {
                    assignment.Status = AssignmentStatus.IN_PROGRESS;
                    assignment.UpdatedDate = now;
                }

                // Any extra duplicates already in the database are removed too.
                if (existing.Count > 1)
                {
                    _db.StudentSubmissions.RemoveRange(existing.Skip(1));
                }

                summary.IsReplaced = true;
            }

            foreach (var question in questions)
            {
                var answer = answers[question.QuestionId];
                _db.SubmissionParsedAnswers.Add(new SubmissionParsedAnswer
                {
                    ParsedAnswerId = Guid.NewGuid(),
                    SubmissionId = submissionId,
                    QuestionId = question.QuestionId,
                    ElementId = ResolveDiagramElement(question, answer.Text, answer.Xml, answer.ImageUrl),
                    ExtractedText = string.IsNullOrWhiteSpace(answer.Text) ? null : answer.Text,
                    Extracted_Xml = answer.Xml,
                    ExtractedImageUrl = answer.ImageUrl,
                    CreatedAt = now
                });
            }

            await _db.SaveChangesAsync(ct);
            summary.SubmissionId = submissionId;
            summary.FileSubmissions = storagePath;
            summary.StudentId = student.Id;
            summary.StudentExaminationId = Guid.Empty;
            summary.Status = submission.Status.ToString();
            summary.IsSuccess = true;
        }
        catch (Exception exception)
        {
            summary.IsSuccess = false;
            summary.ErrorMessage = exception.Message;
        }

        return summary;
    }

    public async Task<Result<PagedResult<SubmissionDetailDTO>>> GetPagedListAsync(
        PagedRequest request,
        Guid currentUserId,
        bool isElevatedRole,
        Guid? examinationSessionId = null,
        CancellationToken ct = default)
    {
        request ??= new PagedRequest();
        var query = _db.StudentSubmissions.AsNoTracking();

        if (!isElevatedRole)
            query = query.Where(s => s.StudentId == currentUserId);

        if (examinationSessionId.HasValue)
            query = query.Where(s => s.ExaminationSessionId == examinationSessionId.Value);

        var totalCount = await query.CountAsync(ct);

        var submissions = await query
            .Include(item => item.ParsedAnswers).ThenInclude(answer => answer.Question)
            .Include(item => item.SubmissionGradingHistories)
            .Include(item => item.Student)
            .OrderByDescending(item => item.CreatedDate)
            .Skip((request.Page - 1) * request.PageSize)
            .Take(request.PageSize)
            .ToListAsync(ct);

        var paged = new PagedResult<SubmissionDetailDTO>
        {
            Items = submissions.Select(ToDetail).ToList(),
            TotalCount = totalCount,
            Page = request.Page,
            PageSize = request.PageSize
        };

        return Result<PagedResult<SubmissionDetailDTO>>.Success(paged);
    }

    public async Task<Result<IReadOnlyList<SubmissionDetailDTO>>> GetListAsync(Guid currentUserId, bool isElevatedRole, CancellationToken ct = default)
    {
        var query = _db.StudentSubmissions.AsNoTracking();
        if (!isElevatedRole)
            query = query.Where(s => s.StudentId == currentUserId);

        var submissions = await query
            .Include(item => item.ParsedAnswers).ThenInclude(answer => answer.Question)
            .Include(item => item.SubmissionGradingHistories)
            .Include(item => item.Student)
            .OrderByDescending(item => item.CreatedDate)
            .ToListAsync(ct);
        return Result<IReadOnlyList<SubmissionDetailDTO>>.Success(submissions.Select(ToDetail).ToList());
    }

    public async Task<Result<IReadOnlyList<StudentSubmissionDTO>>> GetByStudentAsync(Guid studentId, CancellationToken ct = default)
    {
        var student = await _db.Students
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == studentId && !s.IsDeleted, ct);

        if (student is null)
            return Result<IReadOnlyList<StudentSubmissionDTO>>.Failure("Student not found.", "STUDENT_NOT_FOUND");

        var submissions = await _db.StudentSubmissions
            .AsNoTracking()
            .Where(s => s.StudentId == studentId)
            .OrderByDescending(s => s.CreatedDate)
            .Select(s => new StudentSubmissionDTO
            {
                SubmissionId = s.SubmissionId,
                FileSubmissions = s.FileSubmissions,
                StudentId = s.StudentId,
                StudentCode = s.Student.StudentCode,
                StudentName = s.Student.FullName,
                Status = s.Status,
                ExaminationSessionId = s.ExaminationSessionId,
                ExaminationCode = s.ExaminationSession == null ? null : s.ExaminationSession.ExaminationCode,
                Semester = s.ExaminationSession == null
                    ? null
                    : new StudentSubmissionSemesterDTO
                    {
                        SemesterId = s.ExaminationSession.Examination.Semester.SemesterId,
                        SemesterCode = s.ExaminationSession.Examination.Semester.SemesterCode,
                        Name = s.ExaminationSession.Examination.Semester.Name
                    },
                Examination = s.ExaminationSession == null
                    ? null
                    : new StudentSubmissionExaminationDTO
                    {
                        ExaminationId = s.ExaminationSession.Examination.ExaminationId,
                        Name = s.ExaminationSession.Examination.Name
                    },
                GradingHistories = s.SubmissionGradingHistories
                    .Where(h => h.Status == SubmissionGradingHistoryStatus.OFFICIAL)
                    .OrderByDescending(h => h.CreatedAt)
                    .Select(h => new StudentSubmissionGradingHistoryDTO
                    {
                        HistoryId = h.HistoryId,
                        Status = h.Status,
                        EvaluationType = h.EvaluationType,
                        GradingRound = h.GradingRound,
                        TotalScore = h.TotalScore,
                        GeneralFeedback = h.GeneralFeedback,
                        CreatedAt = h.CreatedAt,
                        Details = h.Details
                            .OrderBy(d => d.DetailId)
                            .Select(d => new StudentSubmissionItemDetailDTO
                            {
                                DetailId = d.DetailId,
                                Score = d.Score,
                                Comment = d.Comment,
                                ParsedAnswerId = d.ParsedAnswerId
                            })
                            .ToList()
                    })
                    .ToList(),
                CreatedDate = s.CreatedDate,
                UpdatedDate = s.UpdatedDate
            })
            .ToListAsync(ct);

        return Result<IReadOnlyList<StudentSubmissionDTO>>.Success(submissions);
    }

    public async Task<Result<SubmissionDetailDTO>> GetByIdAsync(Guid submissionId, Guid currentUserId, bool isElevatedRole, CancellationToken ct = default)
    {
        var submission = await _db.StudentSubmissions.AsNoTracking()
            .Include(item => item.ParsedAnswers).ThenInclude(answer => answer.Question)
            .Include(item => item.SubmissionGradingHistories)
            .Include(item => item.Student)
            .FirstOrDefaultAsync(item => item.SubmissionId == submissionId, ct);

        if (submission is null)
            return Result<SubmissionDetailDTO>.Failure("Submission not found.", "SUBMISSION_NOT_FOUND");

        if (!isElevatedRole && submission.StudentId != currentUserId)
            return Result<SubmissionDetailDTO>.Failure("Bạn không có quyền xem bài làm này.", "FORBIDDEN");

        return Result<SubmissionDetailDTO>.Success(ToDetail(submission));
    }

    public async Task<Result<SubmissionDetailDTO>> TriggerAiGradingAsync(Guid submissionId, Guid currentUserId, bool isElevatedRole, CancellationToken ct = default)
    {
        var submission = await _db.StudentSubmissions.AsNoTracking()
            .FirstOrDefaultAsync(s => s.SubmissionId == submissionId, ct);
        if (submission is null)
            return Result<SubmissionDetailDTO>.Failure("Submission not found.", "SUBMISSION_NOT_FOUND");

        if (!isElevatedRole && submission.StudentId != currentUserId)
            return Result<SubmissionDetailDTO>.Failure("Bạn không có quyền thực hiện chấm AI cho bài thi này.", "FORBIDDEN");

        if (_gradingService is not null)
        {
            var gradeResult = await _gradingService.GradeWithAiAsync(submissionId, currentUserId, ct);
            if (!gradeResult.IsSuccess)
                return Result<SubmissionDetailDTO>.Failure(gradeResult.Error!, gradeResult.ErrorCode!);
        }

        return await GetByIdAsync(submissionId, currentUserId, isElevatedRole, ct);
    }
    public Task<Result<SubmissionDetailDTO>> ReviewAsync(Guid submissionId, ReviewSubmissionRequest request, Guid currentUserId, bool isElevatedRole, CancellationToken ct = default)
        => GetByIdAsync(submissionId, currentUserId, isElevatedRole, ct);
    public Task<Result<SubmissionDetailDTO>> ReviewAsync(Guid submissionId, decimal lecturerScore, string? comment, Guid currentUserId, bool isElevatedRole, CancellationToken ct = default)
        => GetByIdAsync(submissionId, currentUserId, isElevatedRole, ct);
    public Task<Result<SubmissionDetailDTO>> DecideScoreAsync(Guid submissionId, decimal lecturerScore, Guid currentUserId, bool isElevatedRole, CancellationToken ct = default)
        => GetByIdAsync(submissionId, currentUserId, isElevatedRole, ct);
    public Task<Result<SubmissionDetailDTO>> FinalizeAsync(Guid submissionId, Guid currentUserId, bool isElevatedRole, CancellationToken ct = default)
        => GetByIdAsync(submissionId, currentUserId, isElevatedRole, ct);
    public Task<Result<SubmissionDetailDTO>> FinalizeScoreAsync(Guid submissionId, Guid currentUserId, bool isElevatedRole, CancellationToken ct = default)
        => GetByIdAsync(submissionId, currentUserId, isElevatedRole, ct);

    public async Task<Result<SubmissionHistoryDto>> GetHistoryAsync(Guid submissionId, Guid currentUserId, bool isElevatedRole, CancellationToken ct = default)
    {
        var submission = await _db.StudentSubmissions.AsNoTracking()
            .Include(item => item.SubmissionGradingHistories)
            .Include(item => item.Application)
            .FirstOrDefaultAsync(item => item.SubmissionId == submissionId, ct);
        if (submission is null)
            return Result<SubmissionHistoryDto>.Failure("Submission not found.", "SUBMISSION_NOT_FOUND");

        if (!isElevatedRole && submission.StudentId != currentUserId)
            return Result<SubmissionHistoryDto>.Failure("Bạn không có quyền xem lịch sử bài nộp này.", "FORBIDDEN");

        var timeline = new List<SubmissionHistoryTimelineEventDto>
        {
            new() { Stage = "Submitted", Title = "Bài thi đã được nộp / tải lên hệ thống", Timestamp = submission.CreatedDate, IsCompleted = true }
        };

        foreach (var history in submission.SubmissionGradingHistories.OrderBy(h => h.CreatedAt))
        {
            var isOfficial = history.Status == SubmissionGradingHistoryStatus.OFFICIAL;
            if (!isElevatedRole && !isOfficial)
                continue;

            var isAi = history.EvaluationType == EvaluationType.AI;
            var isRegrade = history.EvaluationType == EvaluationType.ReGrade;
            timeline.Add(new SubmissionHistoryTimelineEventDto
            {
                Stage = isAi ? "AIGrading" : (history.GradingRound == 1 && !isRegrade ? "LecturerGrading" : "Regrading"),
                Title = isAi
                    ? $"AI chấm điểm vòng {history.GradingRound} (Điểm: {history.TotalScore?.ToString("G29", CultureInfo.InvariantCulture)})"
                    : isRegrade
                        ? $"Chấm lại vòng {history.GradingRound} ({(isOfficial ? "Chính thức" : "Nháp")}, Điểm: {history.TotalScore?.ToString("G29", CultureInfo.InvariantCulture)})"
                        : $"Giảng viên chấm vòng {history.GradingRound} ({(isOfficial ? "Chính thức" : "Nháp")}, Điểm: {history.TotalScore?.ToString("G29", CultureInfo.InvariantCulture)})",
                Timestamp = history.CreatedAt,
                IsCompleted = true
            });
        }

        if (submission.Application is not null)
        {
            timeline.Add(new SubmissionHistoryTimelineEventDto
            {
                Stage = "Appeal",
                Title = $"Đơn phúc khảo: Trạng thái {submission.Application.Status} (Lý do: {submission.Application.reason})",
                Timestamp = submission.Application.CreatedDay,
                IsCompleted = submission.Application.Status == ApplicationStatus.COMPLETED
            });
        }

        return Result<SubmissionHistoryDto>.Success(new SubmissionHistoryDto
        {
            SubmissionId = submissionId,
            SubmissionFile = Path.GetFileName(submission.FileSubmissions),
            CurrentStatus = submission.Status,
            Timeline = timeline
        });
    }

    private async Task<ExaminationSession?> ResolveDefaultSessionAsync(CancellationToken ct)
    {
        return await _db.ExaminationSessions.AsNoTracking()
            .Include(item => item.Examination).ThenInclude(examination => examination.Semester)
            .Where(item => item.PaperSetId.HasValue)
            .OrderByDescending(item => item.StartDate)
            .ThenByDescending(item => item.StartTime)
            .FirstOrDefaultAsync(ct);
    }

    // Returns the code of an existing student named by the file who is not on the session roster,
    // so the upload is rejected with a clear reason instead of a generic "cannot determine student".
    private async Task<string?> FindStudentCodeOutsideSessionAsync(
        IReadOnlyList<string> hints,
        SubmissionArchive.Content content,
        IReadOnlyList<Student> sessionStudents,
        CancellationToken ct)
    {
        var texts = new List<string>(hints);
        var docxPlainText = SubmissionArchive.TryExtractDocxPlainText(content.WordDocument);
        if (!string.IsNullOrWhiteSpace(docxPlainText))
            texts.Add(docxPlainText);

        var candidateCodes = texts
            .Where(text => !string.IsNullOrWhiteSpace(text))
            .SelectMany(text => Regex.Matches(text, @"[A-Za-z]{2}\d{5,8}", RegexOptions.IgnoreCase)
                .Select(match => match.Value.ToUpperInvariant()))
            .Distinct()
            .ToList();

        if (candidateCodes.Count == 0)
            return null;

        var rosterCodes = sessionStudents
            .Select(student => student.StudentCode.ToUpperInvariant())
            .ToHashSet();

        var existingCodes = await _db.Students.AsNoTracking()
            .Where(student => !student.IsDeleted && candidateCodes.Contains(student.StudentCode.ToUpper()))
            .Select(student => student.StudentCode)
            .ToListAsync(ct);

        return existingCodes.FirstOrDefault(code => !rosterCodes.Contains(code.ToUpperInvariant()));
    }

    private static readonly Regex StudentNameLabel = new(
        @"(?:H[Oo]\.?\s*v[àa]\s*t[êe]n|H[Oo]\s*t[êe]n|H[Oo]\s*v[àa]\s*T[êe]n|Full\s*name|Student(?:'s)?\s*name|T[êe]n\s*sinh\s*vi[êe]n|Sinh\s*vi[êe]n|Name)\s*[:：\-–]\s*([^\r\n]+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // Returns the name in the document when it exists and does not match the student's full name.
    private static string? FindStudentNameMismatch(SubmissionArchive.Content content, Student student)
    {
        if (string.IsNullOrWhiteSpace(student.FullName))
            return null;

        var docxPlainText = SubmissionArchive.TryExtractDocxPlainText(content.WordDocument);
        if (string.IsNullOrWhiteSpace(docxPlainText))
            return null;

        var match = StudentNameLabel.Match(docxPlainText);
        if (!match.Success)
        {
            // No name label: accept when the student's name appears in the document.
            return null;
        }

        var rawName = match.Groups[1].Value;

        // Stop the name at a separator, a tab, or the student code.
        var cutIndex = rawName.Length;
        foreach (var separator in new[] { " -", " –", " |", "\t" })
        {
            var index = rawName.IndexOf(separator, StringComparison.Ordinal);
            if (index >= 0 && index < cutIndex)
                cutIndex = index;
        }

        var codeMatch = Regex.Match(rawName, @"[A-Za-z]{2}\d{5,8}");
        if (codeMatch.Success && codeMatch.Index < cutIndex)
            cutIndex = codeMatch.Index;

        var name = rawName[..cutIndex].Trim().Trim('-', '–', '|', ':', '.', ',', ';');
        if (string.IsNullOrWhiteSpace(name))
            return null;

        return NormalizeName(name) == NormalizeName(student.FullName) ? null : name;
    }

    private static string NormalizeName(string value)
    {
        var decomposed = value.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var character in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark)
                continue;
            var lower = char.ToLowerInvariant(character);
            builder.Append(lower is 'đ' or 'Đ' ? 'd' : lower);
        }

        var text = Regex.Replace(builder.ToString(), @"[^a-z0-9]+", " ");
        return text.Trim();
    }

    // Returns the code in the file name and the different code inside the document, or null when
    // they are the same (or when one of them is missing).
    private static (string NameCode, string DocumentCode)? FindStudentCodeMismatch(
        IReadOnlyList<string> hints,
        SubmissionArchive.Content content)
    {
        string? nameCode = null;
        foreach (var hint in hints)
        {
            if (StudentCodeParser.TryExtract(hint, out var code))
            {
                nameCode = StudentCodeParser.Normalize(code);
                break;
            }
        }

        if (nameCode is null)
            return null;

        var docxPlainText = SubmissionArchive.TryExtractDocxPlainText(content.WordDocument);
        if (string.IsNullOrWhiteSpace(docxPlainText))
            return null;

        var documentCodes = Regex.Matches(docxPlainText, @"[A-Za-z]{2}\d{5,8}", RegexOptions.IgnoreCase)
            .Select(match => match.Value.ToUpperInvariant())
            .Distinct()
            .ToList();

        if (documentCodes.Count == 0 || documentCodes.Contains(nameCode, StringComparer.OrdinalIgnoreCase))
            return null;

        return (nameCode, documentCodes[0]);
    }

    private static Student ResolveStudent(
        IReadOnlyList<string> hints,
        SubmissionArchive.Content content,
        IReadOnlyList<Student> students,
        string displayFileName)
    {
        if (students.Count == 0)
            throw new InvalidDataException("Không có danh sách sinh viên hợp lệ để gán bài nộp.");

        foreach (var hint in hints)
        {
            if (string.IsNullOrWhiteSpace(hint))
                continue;

            var matched = FindStudentByCodesInText(hint, students);
            if (matched is not null)
                return matched;
        }

        var docxPlainText = SubmissionArchive.TryExtractDocxPlainText(content.WordDocument);
        if (!string.IsNullOrWhiteSpace(docxPlainText))
        {
            var matched = FindStudentByCodesInText(docxPlainText, students);
            if (matched is not null)
                return matched;
        }

        throw new InvalidDataException(
            $"Không thể xác định sinh viên thuộc phòng thi cho file '{displayFileName}'. " +
            "Vui lòng đặt tên file/thư mục theo MSSV (ví dụ SE180001) hoặc ghi MSSV ở đầu bài làm.");
    }

    private static Student? FindStudentByCodesInText(string text, IReadOnlyList<Student> students)
    {
        foreach (Match match in Regex.Matches(text, @"[A-Za-z]{2}\d{5,8}", RegexOptions.IgnoreCase))
        {
            var student = students.FirstOrDefault(item =>
                item.StudentCode.Equals(match.Value, StringComparison.OrdinalIgnoreCase));
            if (student is not null)
                return student;
        }

        return null;
    }

    private SubmissionDetailDTO ToDetail(StudentSubmission submission)
    {
        var histories = submission.SubmissionGradingHistories.OrderByDescending(item => item.CreatedAt).ToList();
        var ai = histories.FirstOrDefault(item => item.EvaluationType == EvaluationType.AI);
        var lecturer = histories.FirstOrDefault(item => item.EvaluationType == EvaluationType.Lecturer);
        return new SubmissionDetailDTO
        {
            SubmissionId = submission.SubmissionId,
            FileSubmissions = submission.FileSubmissions,
            SubmissionFile = Path.GetFileName(submission.FileSubmissions),
            FilePath = submission.FileSubmissions,
            StudentId = submission.StudentId,
            StudentExaminationId = submission.ExaminationSessionId ?? Guid.Empty,
            StudentCode = submission.Student?.StudentCode ?? string.Empty,
            StudentName = submission.Student?.FullName ?? string.Empty,
            Status = submission.Status,
            StudentAnswers = submission.ParsedAnswers.OrderBy(answer => answer.CreatedAt).Select(answer => new StudentAnswerDto
            {
                ParsedAnswerId = answer.ParsedAnswerId,
                QuestionNumber = ExtractQuestionNumber(answer.Question?.Title),
                Question = answer.Question?.Title ?? string.Empty,
                ExtractedText = answer.ExtractedText,
                ExtractedImageUrl = _imageUrls.BuildParsedAnswerImageUrl(answer.ParsedAnswerId, answer.ExtractedImageUrl)
            }).ToList(),
            CreatedDate = submission.CreatedDate,
            UpdatedDate = submission.UpdatedDate
        };
    }

    /// <summary>
    /// Connects an extracted answer to the diagram element of its question's diagram: an element
    /// whose code or name appears in the answer wins, then the only element of a single-element
    /// diagram. A multi-element diagram without a textual match stays unlinked because an answer
    /// can reference one element only.
    /// </summary>
    private static Guid? ResolveDiagramElement(
        Question question, string? text, string? xml, string? imageUrl)
        => DiagramElementMatcher.Match(question.Diagram?.Elements, text, xml, imageUrl);

    private static int ExtractQuestionNumber(string? title)
    {
        var match = Regex.Match(title ?? string.Empty, @"\d+");
        return match.Success && int.TryParse(match.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : 0;
    }

    private static string Normalize(string value)
    {
        var normalized = Regex.Replace(value ?? string.Empty, @"[^A-Za-z0-9._-]", "_");
        return string.IsNullOrWhiteSpace(normalized) ? "file" : normalized.Trim('_');
    }

    
}
