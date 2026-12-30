using System.IO.Compression;
using System.Text.Encodings.Web;
using System.Text.Json;
using Application.Common;
using Application.Common.Interfaces;
using Application.DTOs.PaperSets;
using Application.DTOs.Questions;
using Application.Interfaces;
using Domain.Entities;
using Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace Application.Services;

public sealed class PaperSetService : IPaperSetService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    private readonly IPaperSetRepository _repository;
    private readonly IExaminationRepository _examinationRepository;
    private readonly ISupabaseStorage _storage;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IUserRepository _userRepository;
    private readonly IApplicationDbContext _dbContext;

    public PaperSetService(
        IPaperSetRepository repository,
        IExaminationRepository examinationRepository,
        ISupabaseStorage storage,
        IUnitOfWork unitOfWork,
        IUserRepository userRepository,
        IApplicationDbContext dbContext)
    {
        _repository = repository;
        _examinationRepository = examinationRepository;
        _storage = storage;
        _unitOfWork = unitOfWork;
        _userRepository = userRepository;
        _dbContext = dbContext;
    }

    public Task<PagedResult<PaperSetMetadataDTO>> GetPagedAsync(PagedRequest request, CancellationToken ct = default)
        => GetPagedInternalAsync(request, null, ct);

    public Task<PagedResult<PaperSetMetadataDTO>> GetLecturerByIdAsync(Guid lecturerId, PagedRequest request, CancellationToken ct = default)
        => GetPagedInternalAsync(request, lecturerId, ct);

    private async Task<PagedResult<PaperSetMetadataDTO>> GetPagedInternalAsync(PagedRequest request, Guid? lecturerId, CancellationToken ct)
    {
        var materials = (await _repository.GetAllAsync(ct))
            .Where(m => !m.IsDeleted && (!lecturerId.HasValue /*|| m.CreateById == lecturerId.Value*/))
            .OrderByDescending(m => m.CreatedDate)
            .ToList();
        var page = materials.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList();
        var items = await Task.WhenAll(page.Select(ToMetadataAsync));
        return new PagedResult<PaperSetMetadataDTO> { Items = items, TotalCount = materials.Count, Page = request.Page, PageSize = request.PageSize };
    }

    public async Task<Result<PaperSetMetadataDTO>> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        var material = await FindAsync(id, ct);
        return material is null
            ? Result<PaperSetMetadataDTO>.Failure("Paper set not found.", "PAPER_SET_NOT_FOUND")
            : Result<PaperSetMetadataDTO>.Success(await ToMetadataAsync(material));
    }

    public Task<Result<IReadOnlyList<CreateQuestionInput>>> PreviewQuestionsAsync(MaterialFileUpload file, CancellationToken ct = default)
    {
        var extension = Path.GetExtension(file.FileName);
        return Task.FromResult(string.Equals(extension, ".docx", StringComparison.OrdinalIgnoreCase)
            ? PaperSetQuestionDocumentParser.Parse(file)
            : PaperSetQuestionDocumentParser.ParseOcr(file));
    }

    public async Task<Result<PaperSetPreviewResultDTO>> PreviewPaperSetAsync(
        MaterialFileUpload questionFile,
        MaterialFileUpload? rubricFile,
        CancellationToken ct = default)
    {
        var extension = Path.GetExtension(questionFile.FileName);
        var questionResult = string.Equals(extension, ".docx", StringComparison.OrdinalIgnoreCase)
            ? PaperSetQuestionDocumentParser.Parse(questionFile)
            : PaperSetQuestionDocumentParser.ParseOcr(questionFile);

        if (!questionResult.IsSuccess)
        {
            return Result<PaperSetPreviewResultDTO>.Failure(questionResult.Error!, questionResult.ErrorCode);
        }

        var questions = questionResult.Data!;
        IReadOnlyList<ParsedRubricDto> rubrics = [];
        string? rubricReadError = null;

        if (rubricFile is not null && rubricFile.Length > 0)
        {
            var rubricResult = PaperSetRubricParser.Parse(rubricFile.Content);
            if (rubricResult.IsSuccess)
            {
                rubrics = rubricResult.Data!;
            }
            else
            {
                rubricReadError = rubricResult.Error;
            }
        }

        var diagrams = await _dbContext.Diagrams.ToListAsync(ct);
        var preview = BuildPreviewResult(questions, rubrics, diagrams);

        // The create path refuses a rubric it cannot read, so the preview reports that too.
        if (rubricReadError is not null)
        {
            preview.Errors.Add($"Không đọc được file rubric: {rubricReadError}");
            preview.IsValid = false;
        }

        return Result<PaperSetPreviewResultDTO>.Success(preview);
    }

    public Task<Result<PaperSetExtractedFileDTO>> ReadDocumentAsync(MaterialFileUpload file, CancellationToken ct = default)
    {
        var result = PaperSetDocumentReader.Read(file);
        return Task.FromResult(result.IsSuccess
            ? Result<PaperSetExtractedFileDTO>.Success(new PaperSetExtractedFileDTO
            {
                FileName = file.FileName,
                Text = result.Data!
            })
            : Result<PaperSetExtractedFileDTO>.Failure(result.Error!, result.ErrorCode));
    }

    public async Task<Result<PaperSetExtractedContentsDTO>> ReadFilesAsync(Guid id, CancellationToken ct = default)
    {
        var material = await FindAsync(id, ct);
        if (material is null)
            return Result<PaperSetExtractedContentsDTO>.Failure("Paper set not found.", "PAPER_SET_NOT_FOUND");

        var extractedFiles = new List<PaperSetExtractedFileDTO>();
        foreach (var (fileType, path) in GetPaths(material))
        {
            var metadata = await _storage.GetMetadataAsync(path, ct);
            var download = await _storage.DownloadAsync(path, metadata.FileName, ct);
            await using (download.Content)
            {
                var result = PaperSetDocumentReader.Read(new MaterialFileUpload
                {
                    FileType = fileType,
                    Content = download.Content,
                    FileName = download.FileName,
                    ContentType = download.ContentType,
                    Length = metadata.FileSize
                });

                if (!result.IsSuccess)
                    return Result<PaperSetExtractedContentsDTO>.Failure(
                        $"Could not read {fileType} file '{metadata.FileName}': {result.Error}", result.ErrorCode);

                extractedFiles.Add(new PaperSetExtractedFileDTO
                {
                    FileType = fileType,
                    FileName = metadata.FileName,
                    Text = result.Data!
                });
            }
        }

        return Result<PaperSetExtractedContentsDTO>.Success(new PaperSetExtractedContentsDTO
        {
            PaperSetId = id,
            Files = extractedFiles
        });
    }

    public async Task<Result<IReadOnlyList<PaperSetMetadataDTO>>> CreateAsync(string description, Guid? examinationId, IReadOnlyList<CreateQuestionInput> questions, IReadOnlyList<MaterialFileUpload> files, Guid createdById, CancellationToken ct = default)
    {
        if (files.Count == 0) return Result<IReadOnlyList<PaperSetMetadataDTO>>.Failure("At least one file is required.", "FILES_REQUIRED");
        var fileValidation = ValidateFiles(files);
        if (!fileValidation.IsSuccess) return Result<IReadOnlyList<PaperSetMetadataDTO>>.Failure(fileValidation.Error!, fileValidation.ErrorCode);
        var questionResult = ParseQuestionDocument(questions, files);
        if (!questionResult.IsSuccess) return Result<IReadOnlyList<PaperSetMetadataDTO>>.Failure(questionResult.Error!, questionResult.ErrorCode);
        var questionValidation = ValidateQuestions(questionResult.Data!.Questions);
        if (!questionValidation.IsSuccess) return Result<IReadOnlyList<PaperSetMetadataDTO>>.Failure(questionValidation.Error!, questionValidation.ErrorCode);
        var normalizedExaminationId = NormalizeOptionalId(examinationId);
        var examinationValidation = await ValidateExaminationAsync(normalizedExaminationId, ExaminationStatus.Draft, "EXAMINATION_NOT_DRAFT", ct);
        if (!examinationValidation.IsSuccess)
            return Result<IReadOnlyList<PaperSetMetadataDTO>>.Failure(examinationValidation.Error!, examinationValidation.ErrorCode);

        var materialResult = await CreateMaterialAsync(
            ResolveDescription(description, questionResult.Data.Context),
            normalizedExaminationId, questionResult.Data.Questions, files, createdById, ct);
        if (!materialResult.IsSuccess) return Result<IReadOnlyList<PaperSetMetadataDTO>>.Failure(materialResult.Error!, materialResult.ErrorCode);
        var (material, uploadedPaths) = materialResult.Data!;
        try
        {
            await _repository.AddAsync(material, ct);
            await _unitOfWork.SaveChangesAsync(ct);
        }
        catch
        {
            foreach (var path in uploadedPaths)
            {
                try { await _storage.DeleteAsync(path, CancellationToken.None); } catch { }
            }
            throw;
        }

        return Result<IReadOnlyList<PaperSetMetadataDTO>>.Success(new[] { await ToMetadataAsync(material) });
    }

    public async Task<Result<IReadOnlyList<PaperSetMetadataDTO>>> CreateManyAsync(
        IReadOnlyList<CreatePaperSetInput> materials,
        Guid createdById,
        CancellationToken ct = default)
    {
        if (materials.Count == 0) return Result<IReadOnlyList<PaperSetMetadataDTO>>.Failure("At least one paper set is required.", "MATERIALS_REQUIRED");
        if (materials.Any(material => material.Files.Count == 0)) return Result<IReadOnlyList<PaperSetMetadataDTO>>.Failure("Each paper set must contain at least one file.", "FILES_REQUIRED");
        var fileValidation = ValidateFiles(materials.SelectMany(material => material.Files));
        if (!fileValidation.IsSuccess) return Result<IReadOnlyList<PaperSetMetadataDTO>>.Failure(fileValidation.Error!, fileValidation.ErrorCode);

        var parsedMaterials = new List<(CreatePaperSetInput Input, ParsedQuestionDocument Parsed, Guid? NormalizedExamId)>();
        foreach (var material in materials)
        {
            var questionResult = ParseQuestionDocument(material.Questions, material.Files);
            if (!questionResult.IsSuccess) return Result<IReadOnlyList<PaperSetMetadataDTO>>.Failure(questionResult.Error!, questionResult.ErrorCode);
            var batchValidation = ValidateQuestions(questionResult.Data!.Questions);
            if (!batchValidation.IsSuccess) return Result<IReadOnlyList<PaperSetMetadataDTO>>.Failure(batchValidation.Error!, batchValidation.ErrorCode);

            var normalizedExaminationId = NormalizeOptionalId(material.ExaminationId);
            var examinationValidation = await ValidateExaminationAsync(normalizedExaminationId, ExaminationStatus.Draft, "EXAMINATION_NOT_DRAFT", ct);
            if (!examinationValidation.IsSuccess)
                return Result<IReadOnlyList<PaperSetMetadataDTO>>.Failure(examinationValidation.Error!, examinationValidation.ErrorCode);

            parsedMaterials.Add((material, questionResult.Data, normalizedExaminationId));
        }

        var created = new List<PaperSet>();
        var allUploadedPaths = new List<string>();

        async Task CleanupUploadedPathsAsync()
        {
            foreach (var path in allUploadedPaths)
            {
                try { await _storage.DeleteAsync(path, CancellationToken.None); } catch { }
            }
        }

        try
        {
            foreach (var (input, parsed, examId) in parsedMaterials)
            {
                var materialResult = await CreateMaterialAsync(
                    ResolveDescription(input.Description, parsed.Context),
                    examId, parsed.Questions, input.Files, createdById, ct);
                if (!materialResult.IsSuccess)
                {
                    await CleanupUploadedPathsAsync();
                    return Result<IReadOnlyList<PaperSetMetadataDTO>>.Failure(materialResult.Error!, materialResult.ErrorCode);
                }

                var (paperSet, uploadedPaths) = materialResult.Data!;
                allUploadedPaths.AddRange(uploadedPaths);
                created.Add(paperSet);
                await _repository.AddAsync(paperSet, ct);
            }

            await _unitOfWork.SaveChangesAsync(ct);
        }
        catch
        {
            await CleanupUploadedPathsAsync();
            throw;
        }

        return Result<IReadOnlyList<PaperSetMetadataDTO>>.Success(
            await Task.WhenAll(created.Select(ToMetadataAsync)));
    }

    private static Result<ParsedQuestionDocument> ParseQuestionDocument(
        IReadOnlyList<CreateQuestionInput> questions,
        IReadOnlyList<MaterialFileUpload> files)
    {
        var questionFile = files.FirstOrDefault(file => file.FileType == PaperSetFileType.Question);

        if (questions.Any(question =>
                !string.IsNullOrWhiteSpace(question.Title) ||
                !string.IsNullOrWhiteSpace(question.Content) ||
                question.Point != 0))
        {
            // The caller already sent the parsed questions. The uploaded paper is still read so the
            // scenario written before its first question can fill an empty description; a paper that
            // cannot be read must not fail a request whose questions are already known.
            return Result<ParsedQuestionDocument>.Success(new ParsedQuestionDocument
            {
                Questions = questions,
                Context = TryReadContext(questionFile)
            });
        }

        return questionFile is null
            ? Result<ParsedQuestionDocument>.Success(new ParsedQuestionDocument { Questions = questions })
            : string.Equals(Path.GetExtension(questionFile.FileName), ".docx", StringComparison.OrdinalIgnoreCase)
                ? PaperSetQuestionDocumentParser.ParseDocument(questionFile)
                : PaperSetQuestionDocumentParser.ParseOcrDocument(questionFile);
    }

    /// <summary>
    /// Best-effort read of the shared context written before the first question. Only a .docx paper
    /// is read here: OCR would be slow and the caller already has the questions in that case.
    /// </summary>
    private static string? TryReadContext(MaterialFileUpload? questionFile)
    {
        if (questionFile is null ||
            !string.Equals(Path.GetExtension(questionFile.FileName), ".docx", StringComparison.OrdinalIgnoreCase))
            return null;

        var parsed = PaperSetQuestionDocumentParser.ParseDocument(questionFile);
        return parsed.IsSuccess ? parsed.Data!.Context : null;
    }

    /// <summary>
    /// A paper set description holds the shared context of its questions. When the caller sends no
    /// description, the context written before the first question in the uploaded paper is used;
    /// when the paper has no such context either, the description stays empty.
    /// </summary>
    private static string ResolveDescription(string? description, string? extractedContext) =>
        !string.IsNullOrWhiteSpace(description)
            ? description.Trim()
            : (extractedContext ?? string.Empty).Trim();

    private async Task<Result<(PaperSet Material, List<string> UploadedPaths)>> CreateMaterialAsync(
        string description,
        Guid? examinationId,
        IReadOnlyList<CreateQuestionInput> questions,
        IReadOnlyList<MaterialFileUpload> files,
        Guid createdById,
        CancellationToken ct)
    {
        var material = new PaperSet
        {
            PaperSetCode = await GenerateCodeAsync(ct),
            Description = description.Trim(),
            TotalQuestions = questions.Count,
            CreatedDate = VietnamTime.Now,
            UpdatedDate = VietnamTime.Now,
            Status = PaperSetStatus.Ready,
            ExaminationId = examinationId,
            UploadedById = createdById
        };

        var now = VietnamTime.Now;

        // Parse Answer Rubric if present. A rubric that cannot be read fails the request: skipping
        // it would create a paper set whose criteria were never checked against the question points.
        var rubricFile = files.FirstOrDefault(f => f.FileType == PaperSetFileType.AnswerRubric);
        IReadOnlyList<ParsedRubricDto> parsedRubrics = [];
        if (rubricFile is not null && rubricFile.Length > 0)
        {
            var rubricResult = PaperSetRubricParser.Parse(rubricFile.Content);
            if (!rubricResult.IsSuccess)
                return Result<(PaperSet Material, List<string> UploadedPaths)>.Failure(
                    $"The answer rubric could not be read: {rubricResult.Error}", rubricResult.ErrorCode);

            parsedRubrics = rubricResult.Data!;
        }

        var diagrams = await _dbContext.Diagrams.ToListAsync(ct);
        var rubricMap = parsedRubrics.ToDictionary(
            r => NormalizeQuestionKey(r.QuestionNumber),
            r => r,
            StringComparer.OrdinalIgnoreCase);
        var usedRubricKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var questionEntities = new List<Question>();
        for (int i = 0; i < questions.Count; i++)
        {
            var qInput = questions[i];
            var qNum = qInput.QuestionNumber > 0 ? qInput.QuestionNumber : (i + 1);
            var qKey = qNum.ToString();

            var diagramId = MatchDiagramId(qInput.DetectedDiagramType, qInput.Title, qInput.Content, diagrams);

            var question = new Question
            {
                Title = qInput.Title.Trim(),
                Content = qInput.Content.Trim(),
                Point = qInput.Point,
                CreatedDay = now,
                UpdatedDay = now,
                PaperSet = material,
                DiagramId = diagramId
            };

            ParsedRubricDto? matchedRubric = null;
            if (rubricMap.TryGetValue(qKey, out var rDirect))
            {
                matchedRubric = rDirect;
                usedRubricKeys.Add(qKey);
            }
            else if (i < parsedRubrics.Count && !usedRubricKeys.Contains(NormalizeQuestionKey(parsedRubrics[i].QuestionNumber)))
            {
                matchedRubric = parsedRubrics[i];
                usedRubricKeys.Add(NormalizeQuestionKey(parsedRubrics[i].QuestionNumber));
            }

            if (matchedRubric is not null)
            {
                foreach (var (criteriaText, criteriaPoint) in BuildRubricCriteria(matchedRubric))
                {
                    question.Criteria.Add(new QuestionCriteria
                    {
                        Criteria = criteriaText,
                        Point = criteriaPoint,
                        Question = question
                    });
                }
            }

            questionEntities.Add(question);
        }

        material.Questions = questionEntities;

        // A rubric must agree with the paper: the criteria of a question add up to its point.
        if (parsedRubrics.Count > 0)
        {
            var rubricValidation = ValidateRubricScores(questionEntities.Select(question =>
                (question.Title, question.Point, question.Criteria.Sum(criteria => criteria.Point))));

            if (!rubricValidation.IsSuccess)
                return Result<(PaperSet Material, List<string> UploadedPaths)>.Failure(
                    rubricValidation.Error!, rubricValidation.ErrorCode);
        }

        var uploadResult = await UploadFilesAsync(material, files, ct);
        if (!uploadResult.IsSuccess) return Result<(PaperSet Material, List<string> UploadedPaths)>.Failure(uploadResult.Error!, uploadResult.ErrorCode);
        return Result<(PaperSet Material, List<string> UploadedPaths)>.Success((material, uploadResult.Data!));
    }

    /// <summary>
    /// The criteria a question gets from its rubric: every sub item becomes "subId - guideline",
    /// skipping sub items without text. The preview and the create path share it so the criteria
    /// shown are exactly the criteria stored.
    /// </summary>
    private static List<(string Criteria, decimal Point)> BuildRubricCriteria(ParsedRubricDto rubric) =>
        rubric.SubItems
            .Select(subItem => (
                Criteria: string.Join(" - ", new[] { subItem.SubId?.Trim(), subItem.Guideline?.Trim() }
                    .Where(value => !string.IsNullOrWhiteSpace(value))
                    .Distinct(StringComparer.OrdinalIgnoreCase)),
                subItem.Point))
            .Where(criteria => !string.IsNullOrWhiteSpace(criteria.Criteria))
            .ToList();

    private static PaperSetPreviewResultDTO BuildPreviewResult(
        IReadOnlyList<CreateQuestionInput> questions,
        IReadOnlyList<ParsedRubricDto> rubrics,
        IReadOnlyList<Diagram> diagrams)
    {
        var result = new PaperSetPreviewResultDTO();
        var questionPreviewList = new List<QuestionPreviewDto>();

        var rubricMap = rubrics.ToDictionary(
            r => NormalizeQuestionKey(r.QuestionNumber),
            r => r,
            StringComparer.OrdinalIgnoreCase);

        var usedRubricKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < questions.Count; i++)
        {
            var q = questions[i];
            var qNum = q.QuestionNumber > 0 ? q.QuestionNumber : (i + 1);
            var qKey = qNum.ToString();

            ParsedRubricDto? matchedRubric = null;
            if (rubricMap.TryGetValue(qKey, out var rDirect))
            {
                matchedRubric = rDirect;
                usedRubricKeys.Add(qKey);
            }
            else if (i < rubrics.Count && !usedRubricKeys.Contains(NormalizeQuestionKey(rubrics[i].QuestionNumber)))
            {
                matchedRubric = rubrics[i];
                usedRubricKeys.Add(NormalizeQuestionKey(rubrics[i].QuestionNumber));
            }

            var diagramId = MatchDiagramId(q.DetectedDiagramType, q.Title, q.Content, diagrams);

            var qPreview = new QuestionPreviewDto
            {
                QuestionNumber = qNum,
                Title = q.Title,
                Content = q.Content,
                Point = q.Point,
                DetectedDiagramType = q.DetectedDiagramType,
                DiagramId = diagramId,
                Rubric = matchedRubric
            };

            if (matchedRubric is not null)
            {
                // The criteria the question will store, so the caller can show them before creating.
                qPreview.Criteria = BuildRubricCriteria(matchedRubric)
                    .Select(criteria => new QuestionCriteriaDTO { Criteria = criteria.Criteria, Point = criteria.Point })
                    .ToList();
                qPreview.CriteriaTotalPoint = qPreview.Criteria.Sum(criteria => criteria.Point);
            }

            if (q.Title.Trim().Length > MaxQuestionTitleLength)
            {
                result.Errors.Add($"Tiêu đề câu {qNum} dài {q.Title.Trim().Length} ký tự, vượt quá {MaxQuestionTitleLength} ký tự cho phép.");
            }

            if (matchedRubric is null)
            {
                if (rubrics.Count > 0)
                {
                    qPreview.IsScoreMatched = false;
                    qPreview.ScoreDifferenceMessage = $"Câu này chưa có tiêu chí trong file rubric nhưng được {q.Point:0.##}đ.";
                    result.Warnings.Add($"Câu '{q.Title}' ({q.Point:0.##}đ) chưa có tiêu chí chi tiết trong file rubric.");
                }
            }
            else
            {
                // Same rule as the create path: the criteria must add up to the question point.
                if (Math.Abs(q.Point - qPreview.CriteriaTotalPoint) > 0.001m)
                {
                    qPreview.IsScoreMatched = false;
                    qPreview.ScoreDifferenceMessage = $"Điểm đề bài là {q.Point:0.##}đ nhưng tổng điểm tiêu chí rubric là {qPreview.CriteriaTotalPoint:0.##}đ.";
                    result.Warnings.Add($"Lệch điểm tại '{q.Title}': Đề bài là {q.Point:0.##}đ nhưng tổng tiêu chí rubric là {qPreview.CriteriaTotalPoint:0.##}đ.");
                }
            }

            questionPreviewList.Add(qPreview);
        }

        foreach (var r in rubrics)
        {
            var key = NormalizeQuestionKey(r.QuestionNumber);
            if (!usedRubricKeys.Contains(key))
            {
                result.Warnings.Add($"File rubric có mục 'Question {r.QuestionNumber}' ({r.TotalPoint:0.##}đ) nhưng không tìm thấy câu hỏi tương ứng trong đề thi.");
            }
        }

        result.Questions = questionPreviewList;
        result.TotalQuestionsScore = questions.Sum(q => q.Point);
        result.TotalRubricsScore = rubrics.Sum(r => r.TotalPoint);

        if (Math.Abs(result.TotalQuestionsScore - 10.0m) > 0.001m)
        {
            result.Warnings.Add($"Tổng điểm các câu hỏi trong đề thi là {result.TotalQuestionsScore:0.##}/10.0đ (Chưa đúng thang điểm 10 chuẩn).");
        }

        result.IsValid = result.Warnings.Count == 0 && result.Errors.Count == 0;
        return result;
    }

    /// <summary>
    /// A question is attached to a diagram when its title/content mentions the diagram's name —
    /// compared without the generic word "diagram", so "Use Case Diagram" is found through
    /// "use case" — or, failing that, through its detected diagram type.
    /// </summary>
    private static Guid? MatchDiagramId(
        string? detectedType, string? title, string? content, IReadOnlyList<Diagram> diagrams)
    {
        if (diagrams.Count == 0) return null;

        var named = DiagramNameMatcher.Match(title, content, diagrams);
        if (named.HasValue)
            return named;

        if (!string.IsNullOrWhiteSpace(detectedType))
        {
            var lower = detectedType.ToLowerInvariant();
            var match = diagrams.FirstOrDefault(d =>
                d.Name.Contains(detectedType, StringComparison.OrdinalIgnoreCase) ||
                (lower.Contains("context") && d.Name.Contains("context", StringComparison.OrdinalIgnoreCase)) ||
                (lower.Contains("use case") && d.Name.Contains("use case", StringComparison.OrdinalIgnoreCase)) ||
                (lower.Contains("erd") && d.Name.Contains("erd", StringComparison.OrdinalIgnoreCase)) ||
                (lower.Contains("swimlane") && d.Name.Contains("swimlane", StringComparison.OrdinalIgnoreCase)));
            if (match is not null)
                return match.DiagramId;
        }

        return null;
    }

    private static string NormalizeQuestionKey(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var digits = System.Text.RegularExpressions.Regex.Match(raw, @"\d+");
        return digits.Success ? digits.Value : raw.Trim();
    }

    public async Task<Result<PaperSetMetadataDTO>> AddFilesAsync(Guid id, IReadOnlyList<MaterialFileUpload> files, CancellationToken ct = default)
    {
        var material = await FindAsync(id, ct);
        if (material is null) return Result<PaperSetMetadataDTO>.Failure("Paper set not found.", "PAPER_SET_NOT_FOUND");
        if (files.Count == 0) return Result<PaperSetMetadataDTO>.Failure("At least one file is required.", "FILES_REQUIRED");

        // Files are added only while the linked examination is ongoing.
        var examinationValidation = await ValidateExaminationAsync(material.ExaminationId, ExaminationStatus.Ongoing, "EXAMINATION_NOT_ONGOING", ct);
        if (!examinationValidation.IsSuccess)
            return Result<PaperSetMetadataDTO>.Failure(examinationValidation.Error!, examinationValidation.ErrorCode);

        // A new rubric must agree with the questions it belongs to: the criteria of every
        // question have to add up to exactly that question's point, so validate before uploading.
        var rubricFile = files.FirstOrDefault(file => file.FileType == PaperSetFileType.AnswerRubric);
        if (rubricFile is not null && rubricFile.Length > 0)
        {
            var rubricResult = PaperSetRubricParser.Parse(rubricFile.Content);
            if (!rubricResult.IsSuccess)
                return Result<PaperSetMetadataDTO>.Failure(
                    $"The answer rubric could not be read: {rubricResult.Error}", rubricResult.ErrorCode);

            var questions = await _dbContext.Questions
                .AsNoTracking()
                .Where(question => question.PaperSetId == material.PaperSetId)
                .OrderBy(question => question.CreatedDay)
                .ThenBy(question => question.Title)
                .Select(question => new { question.Title, question.Point })
                .ToListAsync(ct);

            var rubrics = rubricResult.Data!;
            var rubricValidation = ValidateRubricScores(questions.Select((question, index) =>
                (question.Title, question.Point, index < rubrics.Count ? rubrics[index].TotalPoint : 0m)));

            if (!rubricValidation.IsSuccess)
                return Result<PaperSetMetadataDTO>.Failure(
                    rubricValidation.Error!, rubricValidation.ErrorCode);
        }

        var uploadResult = await UploadFilesAsync(material, files, ct);
        if (!uploadResult.IsSuccess) return Result<PaperSetMetadataDTO>.Failure(uploadResult.Error!, uploadResult.ErrorCode);
        try
        {
            material.UpdatedDate = VietnamTime.Now;
            _repository.Update(material);
            await _unitOfWork.SaveChangesAsync(ct);
        }
        catch
        {
            foreach (var path in uploadResult.Data!)
            {
                try { await _storage.DeleteAsync(path, CancellationToken.None); } catch { }
            }
            throw;
        }
        return Result<PaperSetMetadataDTO>.Success(await ToMetadataAsync(material));
    }

    public async Task<Result<PaperSetMetadataDTO>> UpdateAsync(Guid id, UpdatePaperSetRequest request, CancellationToken ct = default)
    {
        var material = await FindAsync(id, ct);
        if (material is null) return Result<PaperSetMetadataDTO>.Failure("Paper set not found.", "PAPER_SET_NOT_FOUND");
        if (request.Status.HasValue && !Enum.IsDefined(request.Status.Value)) return Result<PaperSetMetadataDTO>.Failure("Invalid paper set status.", "INVALID_STATUS");
        if (request.Status.HasValue && !StatusTransition.IsAllowed(material.Status, request.Status.Value)) return Result<PaperSetMetadataDTO>.Failure(StatusTransition.BuildErrorMessage("paper set", material.Status, request.Status.Value, StatusTransition.AllowedNext(material.Status)), "INVALID_STATUS_TRANSITION");
        if (request.TotalQuestions is < 0) return Result<PaperSetMetadataDTO>.Failure("Total questions cannot be negative.", "INVALID_TOTAL_QUESTIONS");

        var examinationId = request.ExaminationId ?? material.ExaminationId;
        if (examinationId.HasValue)
        {
            var examination = await _examinationRepository.GetByIdAsync(examinationId.Value, ct);
            if (examination is null)
                return Result<PaperSetMetadataDTO>.Failure("Examination not found.", "EXAMINATION_NOT_FOUND");
        }

        material.ExaminationId = examinationId;
        if (request.Description is not null) material.Description = request.Description.Trim();
        if (request.TotalQuestions.HasValue) material.TotalQuestions = request.TotalQuestions.Value;
        if (request.Status.HasValue) material.Status = request.Status.Value;
        material.UpdatedDate = VietnamTime.Now;
        _repository.Update(material);
        await _unitOfWork.SaveChangesAsync(ct);
        return Result<PaperSetMetadataDTO>.Success(await ToMetadataAsync(material));
    }

    public async Task<Result> DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var material = await FindAsync(id, ct);
        if (material is null) return Result.Failure("Paper set not found.", "PAPER_SET_NOT_FOUND");
        foreach (var path in GetPaths(material).Values) await _storage.DeleteAsync(path, ct);
        material.IsDeleted = true; material.Status = PaperSetStatus.Archived; material.UpdatedDate = VietnamTime.Now;
        _repository.Update(material); await _unitOfWork.SaveChangesAsync(ct); return Result.Success();
    }

    public async Task<Result<StoredFileDownload>> DownloadAsync(Guid id, CancellationToken ct = default)
    {
        var material = await FindAsync(id, ct);
        if (material is null) return Result<StoredFileDownload>.Failure("Paper set not found.", "PAPER_SET_NOT_FOUND");
        var paths = GetPaths(material);
        if (paths.Count == 0) return Result<StoredFileDownload>.Failure("No files are uploaded.", "FILE_NOT_FOUND");

        var downloads = await Task.WhenAll(paths.Select(async pair =>
        {
            var metadata = await _storage.GetMetadataAsync(pair.Value, ct);
            var download = await _storage.DownloadAsync(pair.Value, metadata.FileName, ct);
            return (Type: pair.Key, Download: download);
        }));

        var archive = new MemoryStream();
        var entryNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var zip = new ZipArchive(archive, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var item in downloads)
            {
                await using var content = item.Download.Content;
                var entryName = Path.GetFileName(item.Download.FileName);
                if (string.IsNullOrWhiteSpace(entryName))
                    entryName = GetTypeCode(item.Type);
                if (!entryNames.Add(entryName))
                    entryName = $"{GetTypeCode(item.Type)}_{entryName}";

                var entry = zip.CreateEntry(entryName, CompressionLevel.Fastest);
                await using var entryStream = entry.Open();
                await content.CopyToAsync(entryStream, ct);
            }
        }

        archive.Position = 0;
        return Result<StoredFileDownload>.Success(new StoredFileDownload
        {
            Content = archive,
            ContentType = "application/zip",
            FileName = $"{material.PaperSetCode}.zip"
        });
    }

    private async Task<Result<List<string>>> UploadFilesAsync(PaperSet material, IReadOnlyList<MaterialFileUpload> files, CancellationToken ct)
    {
        // Validate every file BEFORE uploading any of them. Doing this inline inside
        // the upload loop (as before) meant a later file failing validation would
        // leave earlier, already-uploaded files orphaned in storage with nothing
        // referencing them, since a `return` here skips the catch/cleanup block below.
        foreach (var file in files)
        {
            var validation = ValidateFile(file);
            if (!validation.IsSuccess) return Result<List<string>>.Failure(validation.Error!, validation.ErrorCode);
        }

        var uploaded = new List<string>();
        try
        {
            foreach (var file in files)
            {
                var path = $"paper-sets/{material.PaperSetCode}/{GetTypeCode(file.FileType)}/{Guid.NewGuid():N}_{Path.GetFileName(file.FileName)}";
                try
                {
                    await _storage.UploadAsync(path, file.Content, file.ContentType, ct);
                }
                finally
                {
                    await file.Content.DisposeAsync();
                }
                uploaded.Add(path);
                SetPath(material, file.FileType, path);
            }
            return Result<List<string>>.Success(uploaded);
        }
        catch { foreach (var path in uploaded) { try { await _storage.DeleteAsync(path, CancellationToken.None); } catch { } } throw; }
    }

    private async Task<PaperSet?> FindAsync(Guid id, CancellationToken ct) { var material = await _repository.GetByIdAsync(id, ct); return material is null || material.IsDeleted ? null : material; }
    // Matches the length of questions.title in the database.
    internal const int MaxQuestionTitleLength = 255;

    private static Result ValidateQuestions(IReadOnlyList<CreateQuestionInput> questions)
    {
        if (questions.Count == 0 || !questions.All(question =>
                !string.IsNullOrWhiteSpace(question.Title) &&
                !string.IsNullOrWhiteSpace(question.Content) &&
                question.Point >= 0))
            return Result.Failure("Each question must have a title, content, and non-negative point.", "INVALID_QUESTION");

        var tooLong = questions.FirstOrDefault(question => question.Title.Trim().Length > MaxQuestionTitleLength);
        if (tooLong is not null)
            return Result.Failure(
                $"Question title must not exceed {MaxQuestionTitleLength} characters: '{tooLong.Title.Trim()[..50]}...'.",
                "QUESTION_TITLE_TOO_LONG");

        // A paper is graded on a 10-point scale: the points of all its questions must add up to 10.
        var totalPoint = questions.Sum(question => question.Point);
        return Math.Abs(totalPoint - 10m) > 0.001m
            ? Result.Failure(
                $"The total score of all questions must be 10, but it is {totalPoint:0.##}.",
                "INVALID_TOTAL_QUESTION_SCORE")
            : Result.Success();
    }

    /// <summary>
    /// A rubric criterion is only usable when the criteria of a question add up to exactly the
    /// point of that question; anything else means the rubric and the paper disagree on the scale.
    /// </summary>
    private static Result ValidateRubricScores(
        IEnumerable<(string Title, decimal QuestionPoint, decimal CriteriaPoint)> criteriaTotals)
    {
        foreach (var (title, questionPoint, criteriaPoint) in criteriaTotals)
        {
            if (Math.Abs(criteriaPoint - questionPoint) <= 0.001m)
                continue;

            return Result.Failure(
                criteriaPoint == 0m
                    ? $"Question '{title}' has no criteria but is worth {questionPoint:0.##} points."
                    : $"The criteria of question '{title}' add up to {criteriaPoint:0.##} but the question is worth {questionPoint:0.##}. They must be equal.",
                "RUBRIC_SCORE_MISMATCH");
        }

        return Result.Success();
    }

    private static Result ValidateFiles(IEnumerable<MaterialFileUpload> files)
    {
        foreach (var file in files)
        {
            var validation = ValidateFile(file);
            if (!validation.IsSuccess) return validation;
        }

        return Result.Success();
    }

    private static Result ValidateFile(MaterialFileUpload file)
    {
        if (!Enum.IsDefined(file.FileType) || string.IsNullOrWhiteSpace(file.FileName) || file.Length <= 0)
            return Result.Failure("Each file must have a valid type, name, and non-empty content.", "INVALID_FILE");

        var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
        var validExtensions = file.FileType switch
        {
            PaperSetFileType.Question => new[] { ".doc", ".docx" },
            PaperSetFileType.AnswerRubric => new[] { ".xls", ".xlsx" },
            _ => Array.Empty<string>()
        };

        return validExtensions.Contains(extension)
            ? Result.Success()
            : Result.Failure($"The {file.FileType} file must be a Word document or Excel spreadsheet with a valid extension.", "INVALID_FILE_TYPE");
    }

    private async Task<Result> ValidateExaminationAsync(Guid? examinationId, ExaminationStatus requiredStatus, string errorCode, CancellationToken ct)
    {
        if (!examinationId.HasValue)
            return Result.Success();

        var examination = await _examinationRepository.GetByIdAsync(examinationId.Value, ct);
        if (examination is null)
            return Result.Failure("Examination not found.", "EXAMINATION_NOT_FOUND");

        // A new paper set is uploaded only while the examination is Draft. Files can be added only while it is Ongoing.
        return examination.Status != requiredStatus
            ? Result.Failure(
                $"Cannot upload a paper set for an examination that is {examination.Status}. The examination must be {requiredStatus}.",
                errorCode)
            : Result.Success();
    }

    private static Guid? NormalizeOptionalId(Guid? id) => id.HasValue && id.Value != Guid.Empty ? id : null;

    private async Task<string> GenerateCodeAsync(CancellationToken ct) { do { var code = $"PS{Random.Shared.Next(0, 1_000_000):D6}"; if (!await _repository.IsCodeExistsAsync(code, ct)) return code; } while (true); }
    private static string NormalizeStorageSegment(string value) => value.Trim().Replace('/', '-').Replace('\\', '-');

    private static string GetTypeCode(PaperSetFileType type) => type switch
    {
        PaperSetFileType.Question => "EQ",
        PaperSetFileType.AnswerRubric => "AR",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown paper set file type.")
    };

    private static void SetPath(PaperSet material, PaperSetFileType type, string path)
    {
        switch (type)
        {
            case PaperSetFileType.Question:
                material.FileQuestionDocs = path;
                break;
            case PaperSetFileType.AnswerRubric:
                material.FileAnswerRubric = path;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown paper set file type.");
        }
    }

    private static Dictionary<PaperSetFileType, string> GetPaths(PaperSet material) =>
        new[]
        {
            (PaperSetFileType.Question, material.FileQuestionDocs),
            (PaperSetFileType.AnswerRubric, material.FileAnswerRubric)
        }
        .Where(file => file.Item2 is not null)
        .ToDictionary(file => file.Item1, file => file.Item2!);

    public async Task<Result<IReadOnlyList<QuestionDTO>>> GetQuestionsByPaperSetIdAsync(Guid paperSetId, CancellationToken ct = default)
    {
        var paperSet = await _repository.GetByIdAsync(paperSetId, ct);
        if (paperSet is null || paperSet.IsDeleted)
            return Result<IReadOnlyList<QuestionDTO>>.Failure("Paper set not found.", "PAPER_SET_NOT_FOUND");

        var questions = await _dbContext.Questions
            .AsNoTracking()
            .Where(q => q.PaperSetId == paperSetId)
            .Include(q => q.Diagram)
            .Include(q => q.Criteria)
            .OrderBy(q => q.CreatedDay)
            .ThenBy(q => q.Title)
            .ToListAsync(ct);

        var dtos = questions.Select(MapToQuestionDTO).ToList();
        return Result<IReadOnlyList<QuestionDTO>>.Success(dtos);
    }

    public async Task<Result<QuestionDTO>> GetQuestionByIdAsync(Guid questionId, CancellationToken ct = default)
    {
        var question = await _dbContext.Questions
            .AsNoTracking()
            .Where(q => q.QuestionId == questionId)
            .Include(q => q.Diagram)
            .Include(q => q.Criteria)
            .FirstOrDefaultAsync(ct);

        if (question is null)
            return Result<QuestionDTO>.Failure("Question not found.", "QUESTION_NOT_FOUND");

        return Result<QuestionDTO>.Success(MapToQuestionDTO(question));
    }

    public async Task<Result<QuestionDTO>> AssignDiagramAsync(
        Guid questionId, Guid? diagramId, CancellationToken ct = default)
    {
        var question = await _dbContext.Questions
            .Include(q => q.Diagram)
            .Include(q => q.Criteria)
            .FirstOrDefaultAsync(q => q.QuestionId == questionId, ct);

        if (question is null)
            return Result<QuestionDTO>.Failure("Question not found.", "QUESTION_NOT_FOUND");

        Diagram? diagram = null;
        if (diagramId.HasValue)
        {
            diagram = await _dbContext.Diagrams
                .FirstOrDefaultAsync(d => d.DiagramId == diagramId.Value, ct);
            if (diagram is null)
                return Result<QuestionDTO>.Failure("Diagram not found.", "DIAGRAM_NOT_FOUND");
        }

        question.DiagramId = diagramId;
        question.Diagram = diagram;
        question.UpdatedDay = VietnamTime.Now;
        await _dbContext.SaveChangesAsync(ct);

        return Result<QuestionDTO>.Success(MapToQuestionDTO(question));
    }

    public async Task<Result<QuestionDTO>> UpdateQuestionAsync(
        Guid questionId, UpdateQuestionRequest request, CancellationToken ct = default)
    {
        var question = await _dbContext.Questions
            .Include(q => q.Diagram)
            .Include(q => q.Criteria)
            .FirstOrDefaultAsync(q => q.QuestionId == questionId, ct);

        if (question is null)
            return Result<QuestionDTO>.Failure("Question not found.", "QUESTION_NOT_FOUND");

        var title = request.Title?.Trim();
        if (title is not null && title.Length == 0)
            return Result<QuestionDTO>.Failure("Question title must not be empty.", "INVALID_QUESTION");

        if (title is not null && title.Length > MaxQuestionTitleLength)
            return Result<QuestionDTO>.Failure(
                $"Question title must not exceed {MaxQuestionTitleLength} characters.",
                "QUESTION_TITLE_TOO_LONG");

        if (request.Content is not null && string.IsNullOrWhiteSpace(request.Content))
            return Result<QuestionDTO>.Failure("Question content must not be empty.", "INVALID_QUESTION");

        if (request.Point is < 0)
            return Result<QuestionDTO>.Failure("Question point cannot be negative.", "INVALID_QUESTION");

        // The questions of a paper set share one 10-point scale: this question's new point
        // plus every other question of the same paper set must still add up to exactly 10.
        var otherQuestionsPoint = await _dbContext.Questions
            .Where(q => q.PaperSetId == question.PaperSetId && q.QuestionId != questionId)
            .SumAsync(q => q.Point, ct);

        var totalPoint = otherQuestionsPoint + (request.Point ?? question.Point);
        if (Math.Abs(totalPoint - 10m) > 0.001m)
        {
            return Result<QuestionDTO>.Failure(
                $"The total score of all questions in this paper set must be 10, but it would be {totalPoint:0.##}.",
                "INVALID_TOTAL_QUESTION_SCORE");
        }

        if (title is not null) question.Title = title;
        if (request.Content is not null) question.Content = request.Content.Trim();
        if (request.Point.HasValue) question.Point = request.Point.Value;
        question.UpdatedDay = VietnamTime.Now;

        await _dbContext.SaveChangesAsync(ct);

        return Result<QuestionDTO>.Success(MapToQuestionDTO(question));
    }

    public async Task<Result<QuestionDTO>> UpdateQuestionCriteriaAsync(
        Guid questionId, UpdateQuestionCriteriaRequest request, CancellationToken ct = default)
    {
        var question = await _dbContext.Questions
            .Include(q => q.Diagram)
            .Include(q => q.Criteria)
            .FirstOrDefaultAsync(q => q.QuestionId == questionId, ct);

        if (question is null)
            return Result<QuestionDTO>.Failure("Question not found.", "QUESTION_NOT_FOUND");

        var criteria = request.Criteria ?? [];

        if (criteria.Any(criterion => string.IsNullOrWhiteSpace(criterion.Criteria)))
            return Result<QuestionDTO>.Failure(
                "Every criterion must have a description.", "INVALID_QUESTION_CRITERIA");

        if (criteria.Any(criterion => criterion.Point < 0))
            return Result<QuestionDTO>.Failure(
                "A criterion point cannot be negative.", "INVALID_QUESTION_CRITERIA");

        // Same rule as an uploaded rubric: the criteria of a question add up to its point.
        var criteriaValidation = ValidateRubricScores(
            [(question.Title, question.Point, criteria.Sum(criterion => criterion.Point))]);

        if (!criteriaValidation.IsSuccess)
            return Result<QuestionDTO>.Failure(
                criteriaValidation.Error!, criteriaValidation.ErrorCode);

        // The sent list is the whole set of criteria for this question, so replace what is stored.
        _dbContext.QuestionCriteria.RemoveRange(question.Criteria);

        var newCriteria = criteria
            .Select(criterion => new QuestionCriteria
            {
                Criteria = criterion.Criteria.Trim(),
                Point = criterion.Point,
                QuestionId = question.QuestionId,
                Question = question
            })
            .ToList();

        _dbContext.QuestionCriteria.AddRange(newCriteria);
        question.Criteria = newCriteria;
        question.UpdatedDay = VietnamTime.Now;

        await _dbContext.SaveChangesAsync(ct);

        return Result<QuestionDTO>.Success(MapToQuestionDTO(question));
    }

    private static QuestionDTO MapToQuestionDTO(Question q) => new()
    {
        QuestionId = q.QuestionId,
        PaperSetId = q.PaperSetId,
        Title = q.Title,
        Content = q.Content,
        Point = q.Point,
        DiagramId = q.DiagramId,
        DiagramName = q.Diagram?.Name,
        Criteria = q.Criteria
            .Select(criteria => new QuestionCriteriaDTO
            {
                Criteria = criteria.Criteria,
                Point = criteria.Point
            })
            .ToList(),
        // RubricId = q.RubricId,
        // Rubric = q.Rubric is null ? null : new QuestionRubricSummaryDTO
        // {
        //     RubricId = q.Rubric.RubricId,
        //     Point = q.Rubric.Point,
        //     Content = q.Rubric.Content,
        //     SubItems = ParseSubItems(q.Rubric.Content)
        // },
        CreatedDay = q.CreatedDay,
        UpdatedDay = q.UpdatedDay
    };

    // private static RubricDTO MapToRubricDTO(QuestionRubric r) => new();

    private static IReadOnlyList<RubricSubItemDto> ParseSubItems(string? content)
    {
        if (string.IsNullOrWhiteSpace(content)) return [];
        try
        {
            var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            return JsonSerializer.Deserialize<List<RubricSubItemDto>>(content, options) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private async Task<PaperSetMetadataDTO> ToMetadataAsync(PaperSet material)
    {
        var files = await Task.WhenAll(GetPaths(material).Select(async pair => { var m = await _storage.GetMetadataAsync(pair.Value); return new PaperSetFileDTO { FileType = pair.Key, FileName = m.FileName, ContentType = m.ContentType, FileSize = m.FileSize }; }));
        return new PaperSetMetadataDTO
        {
            PaperSetId = material.PaperSetId,
            PaperSetCode = material.PaperSetCode,
            Description = material.Description,
            TotalQuestions = material.TotalQuestions,
            Questions = material.Questions.Select(question => new PaperSetQuestionDTO
            {
                QuestionId = question.QuestionId,
                Title = question.Title,
                Content = question.Content,
                Point = question.Point,
                DiagramId = question.DiagramId,
                DiagramName = question.Diagram?.Name,
                // RubricId = question.RubricId,
                CreatedDay = question.CreatedDay,
                UpdatedDay = question.UpdatedDay
            }).ToList(),
            Files = files,
            Status = material.Status,
            ExaminationId = material.ExaminationId,
            // CreateById = material.CreateById,
            // LecturerName = material.CreateBy?.FullName ?? string.Empty,
            // LecturerCode = material.CreateBy?.LecturerCode ?? string.Empty,
            // Subject = material.CreateBy?.Subject ?? string.Empty,
            CreatedDate = material.CreatedDate,
            UpdatedDate = material.UpdatedDate
        };
    }

    // private async Task<PaperSetDetailDTO> ToDetailAsync(PaperSet material)
    // {
    //     var metadata = await ToMetadataAsync(material);
    //     return new PaperSetDetailDTO
    //     {
    //         PaperSetId = metadata.PaperSetId,
    //         PaperSetCode = metadata.PaperSetCode,
    //         Description = metadata.Description,
    //         TotalQuestions = metadata.TotalQuestions,
    //         Questions = metadata.Questions,
    //         Files = metadata.Files,
    //         Status = metadata.Status,
    //         ExaminationId = metadata.ExaminationId,
    //         SemesterId = metadata.SemesterId,
    //         CreateById = metadata.CreateById,
    //         LecturerName = metadata.LecturerName,
    //         LecturerCode = metadata.LecturerCode,
    //         Subject = metadata.Subject,
    //         CreatedDate = metadata.CreatedDate,
    //         UpdatedDate = metadata.UpdatedDate,
    //         StoragePath = string.Join(',', GetPaths(material).Values),
    //         // Rubrics = material.Rubrics.Select(MapToRubricDTO).ToList()
    //     };
    // }
}