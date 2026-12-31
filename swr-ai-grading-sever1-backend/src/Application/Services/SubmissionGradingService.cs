using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Application.Common;
using Application.Common.Interfaces;
using Application.DTOs.Grading;
using Application.DTOs.GradingDiaries;
using Application.Interfaces;
using Domain.Entities;
using Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace Application.Services;

public sealed class SubmissionGradingService : ISubmissionGradingService
{
    private const decimal MaxTotalScore = 10m;

    // A draft is not a grading round yet: AI grading, reviews and manual lecturer entry all record
    // round 0, and only making a result OFFICIAL opens (and numbers) the next grading round.
    private const int DraftGradingRound = 0;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, SemaphoreSlim> _submissionLocks = new();
    private static readonly Regex GivenFileSectionHeadingRegex = new(
        @"^[ \t]*(?:Question|Q)[ \t]*\d+\b[^\r\n:：]*[:：][ \t]*\r?$",
        RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Compiled);
    private static readonly Regex WholeExamZeroRegex = new(
        @"\b0\s*(?:point|points|điểm|diem)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled);

    private readonly IApplicationDbContext _db;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IGeminiAIService _gemini;
    private readonly ISupabaseStorage _storage;
    private readonly IImageUrlProvider _imageUrls;

    public SubmissionGradingService(
        IApplicationDbContext db,
        IUnitOfWork unitOfWork,
        IGeminiAIService gemini,
        ISupabaseStorage storage,
        IImageUrlProvider imageUrls)
    {
        _db = db;
        _unitOfWork = unitOfWork;
        _gemini = gemini;
        _storage = storage;
        _imageUrls = imageUrls;
    }

    // ---------------------------------------------------------------- list
    public async Task<Result<SubmissionGradingOverviewDTO>> GetHistoriesAsync(
        Guid submissionId, Guid currentUserId, bool viewAllHistories, CancellationToken ct = default)
    {
        if (!await SubmissionExistsAsync(submissionId, ct))
            return Result<SubmissionGradingOverviewDTO>.Failure("Submission not found.", "SUBMISSION_NOT_FOUND");

        var histories = await HistoriesWithDetails().AsNoTracking()
            .Where(h => h.SubmissionId == submissionId)
            .OrderBy(h => h.GradingRound)
            .ThenBy(h => h.CreatedAt)
            .ToListAsync(ct);

        var assignments = await LoadAssignmentsAsync(submissionId, ct);

        // A manager sees every grading history of the submission. A monitor sees only the histories
        // of their own assignment: the assignment that was active when each history was created.
        if (!viewAllHistories)
            histories = histories
                .Where(h => ResolveGraderAssignment(assignments, h.CreatedAt)?.StaffId == currentUserId)
                .ToList();

        return Result<SubmissionGradingOverviewDTO>.Success(new SubmissionGradingOverviewDTO
        {
            SubmissionId = submissionId,
            Histories = histories.Select(h => Map(h, ResolveGraderName(assignments, h.CreatedAt))).ToList(),
            ParsedAnswers = await LoadParsedAnswersAsync(submissionId, ct)
        });
    }

    // ---------------------------------------------------------------- official gradings only
    public async Task<Result<SubmissionGradingOverviewDTO>> GetOfficialHistoriesAsync(
        Guid submissionId, Guid currentUserId, CancellationToken ct = default)
    {
        if (!await SubmissionExistsAsync(submissionId, ct))
            return Result<SubmissionGradingOverviewDTO>.Failure("Submission not found.", "SUBMISSION_NOT_FOUND");

        var officialHistories = await HistoriesWithDetails().AsNoTracking()
            .Where(h => h.SubmissionId == submissionId
                        && h.Status == SubmissionGradingHistoryStatus.OFFICIAL)
            .OrderBy(h => h.GradingRound)
            .ThenBy(h => h.CreatedAt)
            .ToListAsync(ct);

        var assignments = await LoadAssignmentsAsync(submissionId, ct);

        return Result<SubmissionGradingOverviewDTO>.Success(new SubmissionGradingOverviewDTO
        {
            SubmissionId = submissionId,
            Histories = officialHistories.Select(h => Map(h, ResolveGraderName(assignments, h.CreatedAt))).ToList(),
            ParsedAnswers = await LoadParsedAnswersAsync(submissionId, ct)
        });
    }

    // ---------------------------------------------------------------- AI grading
    public async Task<Result<GradingHistoryDTO>> GradeWithAiAsync(
        Guid submissionId, Guid currentUserId, CancellationToken ct = default)
    {
        var access = await GetAssignmentAsync(submissionId, currentUserId, ct);
        if (!access.IsSuccess) return Fail(access.Error, access.ErrorCode);

        var allHistories = await _db.SubmissionGradingHistories.AsNoTracking()
            .Where(h => h.SubmissionId == submissionId)
            .OrderBy(h => h.GradingRound)
            .ThenBy(h => h.CreatedAt)
            .ToListAsync(ct);

        var cycle = await ResolveCycleContextAsync(submissionId, access.Data!, allHistories, ct);
        if (HasOfficialForCycle(allHistories, cycle))
            return Fail("This submission already has an official grade.", "ALREADY_FINALIZED");

        // The question's reference diagram (with its elements and their images) and the element each
        // answer is connected to are part of the grading evidence, not just the student's text.
        var parsedAnswers = await _db.SubmissionParsedAnswers.AsNoTracking()
            .Include(p => p.Question)
                .ThenInclude(q => q.Diagram)
                    .ThenInclude(d => d!.Elements)
            .Include(p => p.Element)
            .Where(p => p.SubmissionId == submissionId)
            .ToListAsync(ct);
        if (parsedAnswers.Count == 0)
            return Fail("The submission has no parsed answers to grade.", "NO_PARSED_ANSWERS");

        var questionIds = parsedAnswers.Select(p => p.QuestionId).Distinct().ToList();
        var criteria = await _db.QuestionCriteria.AsNoTracking()
            .Where(c => questionIds.Contains(c.QuestionId))
            .ToListAsync(ct);
        var rubric = BuildRubric(parsedAnswers, criteria);
        var paperSetRule = await LoadPaperSetRuleAsync(submissionId, ct);
        // Only the criteria of the current failing rubric apply to new AI gradings.
        var failingCriteria = await _db.FailingCriteria.AsNoTracking()
            .Where(criterion => criterion.FailingRubric.IsCurrent)
            .OrderBy(criterion => criterion.Code)
            .ToListAsync(ct);
        // The Given File can be compared only when it is still the current version.
        var givenFile = await LoadCurrentGivenFileAsync(submissionId, ct);

        GradingResultDto aiResult;
        try
        {
            var images = await LoadImagesAsync(parsedAnswers, ct);
            var pairs = parsedAnswers
                .OrderBy(p => p.Question.Title)
                .Select(p => (Question: p.Question, ParsedAnswer: p))
                .ToList();
            aiResult = await _gemini.GradeSubmissionAnswersAsync(pairs, rubric, images, failingCriteria, givenFile, ct);
            aiResult = await EnsureFailingCriteriaCheckedAsync(
                aiResult, pairs, rubric, images, failingCriteria, givenFile, ct);
            EnforceGivenFileTemplateCompliance(aiResult, parsedAnswers, failingCriteria, givenFile);
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException)
        {
            var isQuota = ex.Message.Contains("Quota", StringComparison.OrdinalIgnoreCase) ||
                          ex.Message.Contains("hạn mức", StringComparison.OrdinalIgnoreCase) ||
                          ex.Message.Contains("429");
            var isTokenLimit = ex.Message.Contains("MAX_TOKENS", StringComparison.OrdinalIgnoreCase) ||
                               ex.Message.Contains("giới hạn token", StringComparison.OrdinalIgnoreCase);

            var errorCode = isQuota ? "AI_QUOTA_EXCEEDED" :
                            isTokenLimit ? "AI_TOKEN_LIMIT" : "AI_GRADING_FAILED";

            return Fail($"AI grading failed: {ex.Message}", errorCode);
        }

        // ASSUMPTION: GradingResultDto exposes CriteriaScores (QuestionId, ActualScore, Comment) and OverallComment.
        var details = new List<SubmissionItemDetail>();
        var graded = new HashSet<Guid>();
        foreach (var answer in parsedAnswers)
        {
            var criterion = aiResult.CriteriaScores.FirstOrDefault(c =>
                string.Equals(c.QuestionId.ToString(), answer.QuestionId.ToString(), StringComparison.OrdinalIgnoreCase));

            decimal score = 0m;
            string? comment;
            if (criterion is null)
                comment = "AI did not return a score for this question.";
            else if (!graded.Add(answer.QuestionId))
                comment = "Duplicate answer for this question; scored on the first one.";
            else
            {
                score = Math.Clamp(Convert.ToDecimal(criterion.ActualScore), 0m, answer.Question.Point);
                comment = string.IsNullOrWhiteSpace(criterion.NotRecognized)
                    ? criterion.Comment
                    : BuildManualGradingComment(criterion.NotRecognized);
            }

            details.Add(new SubmissionItemDetail { ParsedAnswerId = answer.ParsedAnswerId, Score = score, Comment = comment });
        }

        ApplyFailingCriteria(aiResult, details, parsedAnswers, failingCriteria);
        ApplyQuestionCountRules(
            aiResult, details, parsedAnswers, failingCriteria,
            paperSetRule.TotalQuestions, paperSetRule.QuestionIds);

        var total = details.Sum(d => d.Score);
        if (total > MaxTotalScore)
            return Fail($"Total score {total} exceeds the maximum of {MaxTotalScore}.", "TOTAL_SCORE_EXCEEDS_MAX");

        var history = new SubmissionGradingHistory
        {
            SubmissionId = submissionId,
            EvaluationType = EvaluationType.AI,
            GradingRound = DraftGradingRound,
            TotalScore = total,
            GeneralFeedback = aiResult.OverallComment,
            Status = SubmissionGradingHistoryStatus.DRAFT,   // AI results are always DRAFT
            CreatedAt = DateTime.UtcNow,
            Details = details
        };

        _db.SubmissionGradingHistories.Add(history);
        await AdvanceSubmissionStatusAsync(submissionId, SubmissionStatus.AI_Graded, ct);
        await _unitOfWork.SaveChangesAsync(ct);
        return await ReloadAsync(history.HistoryId, ct);
    }

    // ---------------------------------------------------------------- bulk AI grading
    public async Task<Result<BulkGradeResultDto>> GradeAllAssignedAsync(
        Guid monitorId, CancellationToken ct = default)
    {
        if (!await _db.Staff.AsNoTracking().AnyAsync(s => s.Id == monitorId, ct))
            return Result<BulkGradeResultDto>.Failure("Monitor not found.", "MONITOR_NOT_FOUND");

        // Only the monitor's unfinished work: a completed assignment is already graded.
        var assignments = await _db.Assignments.AsNoTracking()
            .Where(a => a.StaffId == monitorId)
            .Where(a => a.Status != AssignmentStatus.COMPLETED)
            .OrderBy(a => a.AssignedDate)
            .ToListAsync(ct);

        // A hand-over gives the same submission more than one assignment: grade it once, newest first.
        var targets = assignments
            .GroupBy(a => a.SubmissionId)
            .Select(g => g.OrderByDescending(a => a.AssignedDate).First())
            .ToList();

        var result = new BulkGradeResultDto { MonitorId = monitorId, Total = targets.Count };

        foreach (var assignment in targets)
        {
            ct.ThrowIfCancellationRequested();

            var grade = await GradeWithAiAsync(assignment.SubmissionId, monitorId, ct);

            result.Items.Add(new BulkGradeItemDto
            {
                AssignmentId = assignment.AssignmentId,
                SubmissionId = assignment.SubmissionId,
                Success = grade.IsSuccess,
                HistoryId = grade.Data?.HistoryId,
                TotalScore = grade.Data?.TotalScore,
                Error = grade.Error,
                ErrorCode = grade.ErrorCode
            });

            if (grade.IsSuccess)
            {
                result.Graded++;
                continue;
            }

            result.Failed++;

            // Out of AI quota or tokens: every later submission would fail the same way, so stop.
            if (grade.ErrorCode is "AI_QUOTA_EXCEEDED" or "AI_TOKEN_LIMIT")
            {
                result.StoppedEarly = true;
                result.StoppedReason = grade.Error;
                break;
            }
        }

        return Result<BulkGradeResultDto>.Success(result);
    }

    // ---------------------------------------------------------------- monitor review
    public async Task<Result<GradingHistoryDTO>> ReviewAsync(
        Guid submissionId, ReviewGradingRequest request, Guid currentUserId, CancellationToken ct = default)
    {
        var access = await GetAssignmentAsync(submissionId, currentUserId, ct);
        if (!access.IsSuccess) return Fail(access.Error, access.ErrorCode);

        if (request.Items.Count == 0)
            return Fail("At least one updated item is required.", "NO_CHANGES");
        if (request.Items.GroupBy(i => i.ParsedAnswerId).Any(g => g.Count() > 1))
            return Fail("Each answer can only be updated once per review.", "DUPLICATE_ITEMS");

        var allHistories = await HistoriesWithDetails().AsNoTracking()
            .Where(h => h.SubmissionId == submissionId)
            .OrderBy(h => h.GradingRound)
            .ThenBy(h => h.CreatedAt)
            .ToListAsync(ct);

        var cycle = await ResolveCycleContextAsync(submissionId, access.Data!, allHistories, ct);
        if (HasOfficialForCycle(allHistories, cycle))
            return Fail("This submission already has an official grade.", "ALREADY_FINALIZED");

        var currentCycleHistories = cycle.IsBlindRegrade
            ? FilterHistoriesForCurrentCycle(allHistories, cycle)
            : allHistories;

        SubmissionGradingHistory? baseHistory = null;
        if (request.BaseHistoryId.HasValue)
        {
            baseHistory = currentCycleHistories.FirstOrDefault(h => h.HistoryId == request.BaseHistoryId.Value);
            if (baseHistory is null)
            {
                if (cycle.IsBlindRegrade && allHistories.Any(h => h.HistoryId == request.BaseHistoryId.Value))
                    return Fail("Blind grading does not allow referencing grading results from a prior round.", "FORBIDDEN");

                return Fail("No grading result to review. Run AI grading first.", "BASE_HISTORY_NOT_FOUND");
            }
        }
        else
        {
            baseHistory = currentCycleHistories
                .OrderByDescending(h => h.GradingRound)
                .ThenByDescending(h => h.CreatedAt)
                .FirstOrDefault();
            if (baseHistory is null && !cycle.IsBlindRegrade)
                return Fail("No grading result to review. Run AI grading first.", "BASE_HISTORY_NOT_FOUND");
        }

        var parsedAnswers = await _db.SubmissionParsedAnswers.AsNoTracking()
            .Include(p => p.Question)
            .Where(p => p.SubmissionId == submissionId)
            .ToListAsync(ct);
        var answersById = parsedAnswers.ToDictionary(p => p.ParsedAnswerId);

        foreach (var item in request.Items)
        {
            if (!answersById.TryGetValue(item.ParsedAnswerId, out var answer))
                return Fail($"Answer {item.ParsedAnswerId} does not belong to this submission.", "INVALID_PARSED_ANSWER");
            if (item.Score < 0 || item.Score > answer.Question.Point)
                return Fail($"Score for '{answer.Question.Title}' must be between 0 and {answer.Question.Point}.", "INVALID_SCORE");
        }

        var overrides = request.Items.ToDictionary(i => i.ParsedAnswerId);
        var previousByAnswer = baseHistory?.Details.ToDictionary(d => d.ParsedAnswerId)
            ?? new Dictionary<Guid, SubmissionItemDetail>();

        // New list = every answer: updated items replace old ones, the rest are carried over (or 0 in blind regrade).
        var details = new List<SubmissionItemDetail>();
        foreach (var answer in parsedAnswers)
        {
            previousByAnswer.TryGetValue(answer.ParsedAnswerId, out var previous);
            if (overrides.TryGetValue(answer.ParsedAnswerId, out var item))
                details.Add(new SubmissionItemDetail
                {
                    ParsedAnswerId = answer.ParsedAnswerId,
                    Score = item.Score,
                    Comment = item.Comment ?? previous?.Comment
                });
            else
                details.Add(new SubmissionItemDetail
                {
                    ParsedAnswerId = answer.ParsedAnswerId,
                    Score = previous?.Score ?? 0m,
                    Comment = previous?.Comment
                });
        }

        var total = details.Sum(d => d.Score);
        if (total > MaxTotalScore)
            return Fail($"Total score {total} exceeds the maximum of {MaxTotalScore}.", "TOTAL_SCORE_EXCEEDS_MAX");

        var history = new SubmissionGradingHistory
        {
            SubmissionId = submissionId,
            EvaluationType = EvaluationType.Lecturer,
            GradingRound = DraftGradingRound,
            TotalScore = total,
            GeneralFeedback = request.GeneralFeedback ?? baseHistory?.GeneralFeedback,
            Status = SubmissionGradingHistoryStatus.DRAFT,
            CreatedAt = DateTime.UtcNow,
            Details = details
        };

        _db.SubmissionGradingHistories.Add(history);
        await _unitOfWork.SaveChangesAsync(ct);
        return await ReloadAsync(history.HistoryId, ct);
    }

    // ---------------------------------------------------------------- update one graded item
    public async Task<Result<GradingHistoryDTO>> UpdateItemDetailAsync(
        Guid detailId, UpdateGradingItemRequest request,
        Guid currentUserId, CancellationToken ct = default)
    {
        // Only the detail id is needed: its grading history, submission and question come from it.
        var detail = await _db.SubmissionItemDetails
            .Include(d => d.ParsedAnswer)
                .ThenInclude(p => p.Question)
            .Include(d => d.SubmissionGradingHistory)
                .ThenInclude(h => h.Details)
                    .ThenInclude(item => item.ParsedAnswer)
                        .ThenInclude(p => p.Question)
            .FirstOrDefaultAsync(d => d.DetailId == detailId, ct);

        if (detail is null)
            return Fail("Graded item not found.", "GRADING_DETAIL_NOT_FOUND");

        var history = detail.SubmissionGradingHistory;
        var submissionId = history.SubmissionId;

        var access = await GetAssignmentAsync(submissionId, currentUserId, ct);
        if (!access.IsSuccess) return Fail(access.Error, access.ErrorCode);

        // Same membership rule as ReviewAsync / FinalizeAsync: during a blind regrade a detail of an
        // earlier round must not be edited (nor returned) through its detail id.
        var allHistories = await _db.SubmissionGradingHistories.AsNoTracking()
            .Where(h => h.SubmissionId == submissionId)
            .OrderBy(h => h.GradingRound)
            .ThenBy(h => h.CreatedAt)
            .ToListAsync(ct);
        var cycle = await ResolveCycleContextAsync(submissionId, access.Data!, allHistories, ct);
        if (cycle.IsBlindRegrade && !IsInCurrentCycle(history, cycle))
            return Fail("Blind grading does not allow editing a grading result from a prior round.", "FORBIDDEN");

        if (history.Status == SubmissionGradingHistoryStatus.OFFICIAL)
            return Fail("An official grading result cannot be edited.", "GRADING_HISTORY_FINALIZED");

        var question = detail.ParsedAnswer.Question;
        if (request.Score < 0 || request.Score > question.Point)
            return Fail(
                $"Score for '{question.Title}' must be between 0 and {question.Point}.",
                "INVALID_SCORE");

        var newTotal = history.Details.Sum(d => d.DetailId == detailId ? request.Score : d.Score);
        if (newTotal > MaxTotalScore)
            return Fail($"Total score {newTotal} exceeds the maximum of {MaxTotalScore}.", "TOTAL_SCORE_EXCEEDS_MAX");

        detail.Score = request.Score;
        detail.Comment = request.Comment;
        history.TotalScore = newTotal;

        await _unitOfWork.SaveChangesAsync(ct);
        return await ReloadAsync(history.HistoryId, ct);
    }

    // ---------------------------------------------------------------- lecturer grading (manual entry)
    public async Task<Result<GradingHistoryDTO>> CreateLecturerGradingAsync(
        Guid submissionId, CreateLecturerGradingRequest request, Guid currentUserId, CancellationToken ct = default)
    {
        var access = await GetAssignmentAsync(submissionId, currentUserId, ct);
        if (!access.IsSuccess) return Fail(access.Error, access.ErrorCode);

        if (request.Items.Count == 0)
            return Fail("At least one graded question is required.", "NO_GRADING_ITEMS");

        if (request.Items.Any(i => i.QuestionNumber <= 0))
            return Fail("Question numbers start at 1.", "INVALID_QUESTION_NUMBER");

        if (request.Items.GroupBy(i => i.QuestionNumber).Any(g => g.Count() > 1))
            return Fail("Each question can only be graded once.", "DUPLICATE_QUESTION");

        var parsedAnswers = await _db.SubmissionParsedAnswers.AsNoTracking()
            .Include(p => p.Question)
            .Where(p => p.SubmissionId == submissionId)
            .OrderBy(p => p.CreatedAt)
            .ToListAsync(ct);

        if (parsedAnswers.Count == 0)
            return Fail("The submission has no parsed answers to grade.", "NO_PARSED_ANSWERS");

        // Question number is the number in the question title, e.g. "Question 1" -> 1.
        var answersByNumber = new Dictionary<int, Domain.Entities.SubmissionParsedAnswer>();
        foreach (var answer in parsedAnswers)
        {
            var number = ExtractQuestionNumber(answer.Question.Title);
            if (number <= 0)
                return Fail(
                    $"Question '{answer.Question.Title}' has no number in its title, so it cannot be graded by question number.",
                    "INVALID_QUESTION_TITLE");

            if (!answersByNumber.TryAdd(number, answer))
                return Fail(
                    $"More than one question is numbered {number}; grading by question number is ambiguous.",
                    "DUPLICATE_QUESTION_NUMBER");
        }

        var submittedNumbers = request.Items
            .Select(i => i.QuestionNumber)
            .ToList();

        var unknownNumbers = submittedNumbers
            .Where(number => !answersByNumber.ContainsKey(number))
            .OrderBy(number => number)
            .ToList();
        if (unknownNumbers.Count > 0)
            return Fail(
                $"These question numbers do not belong to the submission: {string.Join(", ", unknownNumbers)}.",
                "QUESTION_NOT_FOUND");

        // Every question of the paper must be scored so the total covers question 1..n.
        var missingNumbers = answersByNumber.Keys
            .Where(number => !submittedNumbers.Contains(number))
            .OrderBy(number => number)
            .ToList();
        if (missingNumbers.Count > 0)
            return Fail(
                $"Missing scores for question number(s): {string.Join(", ", missingNumbers)}.",
                "MISSING_QUESTION_SCORES");

        var details = new List<SubmissionItemDetail>();
        foreach (var item in request.Items)
        {
            var answer = answersByNumber[item.QuestionNumber];
            if (item.Score < 0 || item.Score > answer.Question.Point)
                return Fail(
                    $"Score for question {item.QuestionNumber} must be between 0 and {answer.Question.Point}.",
                    "INVALID_SCORE");

            details.Add(new SubmissionItemDetail
            {
                ParsedAnswerId = answer.ParsedAnswerId,
                Score = item.Score,
                Comment = item.Comment
            });
        }

        var total = details.Sum(d => d.Score);
        if (total > MaxTotalScore)
            return Fail($"Total score {total} exceeds the maximum of {MaxTotalScore}.", "TOTAL_SCORE_EXCEEDS_MAX");

        var history = new SubmissionGradingHistory
        {
            SubmissionId = submissionId,
            EvaluationType = EvaluationType.Lecturer,
            GradingRound = DraftGradingRound,
            TotalScore = total,
            GeneralFeedback = request.GeneralFeedback,
            Status = SubmissionGradingHistoryStatus.DRAFT,
            CreatedAt = DateTime.UtcNow,
            Details = details
        };

        _db.SubmissionGradingHistories.Add(history);
        await AdvanceSubmissionStatusAsync(submissionId, SubmissionStatus.Lecturer_Reviewed, ct);
        await _unitOfWork.SaveChangesAsync(ct);
        return await ReloadAsync(history.HistoryId, ct);
    }

    // ---------------------------------------------------------------- finalize (DRAFT -> OFFICIAL)
    public async Task<Result<GradingHistoryDTO>> FinalizeAsync(
        Guid submissionId, Guid historyId, Guid currentUserId, CancellationToken ct = default)
    {
        var submissionLock = _submissionLocks.GetOrAdd(submissionId, _ => new SemaphoreSlim(1, 1));
        await submissionLock.WaitAsync(ct);
        try
        {
            var access = await GetAssignmentAsync(submissionId, currentUserId, ct);
            if (!access.IsSuccess) return Fail(access.Error, access.ErrorCode);

            var history = await _db.SubmissionGradingHistories
                .FirstOrDefaultAsync(h => h.HistoryId == historyId && h.SubmissionId == submissionId, ct);
            if (history is null)
                return Fail("Grading result not found.", "GRADING_HISTORY_NOT_FOUND");

            var allHistories = await _db.SubmissionGradingHistories.AsNoTracking()
                .Where(h => h.SubmissionId == submissionId)
                .OrderBy(h => h.GradingRound)
                .ThenBy(h => h.CreatedAt)
                .ToListAsync(ct);

            var cycle = await ResolveCycleContextAsync(submissionId, access.Data!, allHistories, ct);
            if (cycle.IsBlindRegrade && !IsInCurrentCycle(history, cycle))
                return Fail("Blind grading does not allow finalizing a grading result from a prior round.", "FORBIDDEN");

            if (history.Status == SubmissionGradingHistoryStatus.OFFICIAL)
                return Fail("This grading result is already official.", "ALREADY_FINALIZED");
            if (HasOfficialForCycle(allHistories, cycle))
                return Fail("Another grading result is already official for this grading assignment.", "ALREADY_FINALIZED");
            if (history.TotalScore is null or > MaxTotalScore)
                return Fail($"Total score must be set and at most {MaxTotalScore}.", "INVALID_TOTAL_SCORE");

            // Publishing an official result opens the next grading round. Older OFFICIAL histories
            // keep their OFFICIAL status; only the new history is made official.
            var gradingRound = await ResolveNextOfficialRoundAsync(submissionId, historyId, ct);

            await using var tx = await _db.BeginTransactionAsync(ct);
            try
            {
                history.GradingRound = gradingRound;
                history.Status = SubmissionGradingHistoryStatus.OFFICIAL;

                var assignment = access.Data!;
                assignment.Status = AssignmentStatus.COMPLETED;
                assignment.UpdatedDate = VietnamTime.Now;

                // The official grade closes the grading of this submission.
                await AdvanceSubmissionStatusAsync(submissionId, SubmissionStatus.Final, ct);

                // If there is an active application for this submission, complete it
                var application = await _db.Applications
                    .FirstOrDefaultAsync(a => a.SubmissionId == submissionId &&
                        (a.Status == ApplicationStatus.APPROVED || a.Status == ApplicationStatus.IN_PROGRESS), ct);
                if (application is not null)
                {
                    application.Status = ApplicationStatus.COMPLETED;
                    application.UpdatedDay = DateTime.UtcNow;
                }

                await _unitOfWork.SaveChangesAsync(ct);
                if (tx is not null)
                    await tx.CommitAsync(ct);
            }
            catch
            {
                if (tx is not null)
                    await tx.RollbackAsync(ct);
                throw;
            }

            return await ReloadAsync(history.HistoryId, ct);
        }
        finally
        {
            submissionLock.Release();
        }
    }

    // ---------------------------------------------------------------- update status (OFFICIAL / DRAFT)
    public async Task<Result<GradingHistoryDTO>> UpdateStatusAsync(
        Guid historyId, UpdateGradingStatusRequest request,
        Guid currentUserId, CancellationToken ct = default)
    {
        if (!Enum.IsDefined(request.Status))
            return Fail("Invalid grading status.", "INVALID_GRADING_STATUS");

        // Only the history id is needed: the submission it belongs to comes from it.
        var history = await _db.SubmissionGradingHistories
            .FirstOrDefaultAsync(h => h.HistoryId == historyId, ct);

        if (history is null)
            return Fail("Grading result not found.", "GRADING_HISTORY_NOT_FOUND");

        if (request.Status == SubmissionGradingHistoryStatus.OFFICIAL)
        {
            // A submission has a single official grade: asking to set another one is rejected.
            if (history.Status == SubmissionGradingHistoryStatus.OFFICIAL)
                return Fail("This grading result is already official.", "ALREADY_FINALIZED");

            var hasOfficial = await _db.SubmissionGradingHistories.AsNoTracking()
                .AnyAsync(h => h.SubmissionId == history.SubmissionId
                               && h.HistoryId != historyId
                               && h.Status == SubmissionGradingHistoryStatus.OFFICIAL, ct);
            if (hasOfficial)
                return Fail("This submission already has an official grading result.", "ALREADY_FINALIZED");

            return await FinalizeAsync(history.SubmissionId, historyId, currentUserId, ct);
        }

        // DRAFT removes the official grade of this result.
        return await DemoteAsync(history, currentUserId, ct);
    }

    // ---------------------------------------------------------------- official -> DRAFT
    private async Task<Result<GradingHistoryDTO>> DemoteAsync(
        SubmissionGradingHistory history, Guid currentUserId, CancellationToken ct)
    {
        var access = await GetAssignmentAsync(history.SubmissionId, currentUserId, ct);
        if (!access.IsSuccess) return Fail(access.Error, access.ErrorCode);

        // Already a draft: nothing to remove.
        if (history.Status != SubmissionGradingHistoryStatus.OFFICIAL)
            return await ReloadAsync(history.HistoryId, ct);

        history.Status = SubmissionGradingHistoryStatus.DRAFT;

        var stillOfficial = await _db.SubmissionGradingHistories
            .AnyAsync(h => h.SubmissionId == history.SubmissionId
                           && h.HistoryId != history.HistoryId
                           && h.Status == SubmissionGradingHistoryStatus.OFFICIAL, ct);

        // The submission only leaves the final state when no official result is left.
        if (!stillOfficial)
        {
            var assignment = access.Data!;
            if (assignment.Status == AssignmentStatus.COMPLETED)
            {
                assignment.Status = AssignmentStatus.IN_PROGRESS;
                assignment.UpdatedDate = VietnamTime.Now;
            }

            await SyncSubmissionStatusAsync(history.SubmissionId, ct);
        }

        await _unitOfWork.SaveChangesAsync(ct);
        return await ReloadAsync(history.HistoryId, ct);
    }

    // ---------------------------------------------------------------- helpers
    private async Task<List<ParsedAnswerDTO>> LoadParsedAnswersAsync(Guid submissionId, CancellationToken ct)
    {
        var parsedAnswers = await _db.SubmissionParsedAnswers.AsNoTracking()
            .Include(p => p.Question)
            .Where(p => p.SubmissionId == submissionId)
            .OrderBy(p => p.Question.Title)
            .ThenBy(p => p.CreatedAt)
            .ToListAsync(ct);

        var questionIds = parsedAnswers.Select(p => p.QuestionId).Distinct().ToList();
        var criteria = await _db.QuestionCriteria.AsNoTracking()
            .Where(c => questionIds.Contains(c.QuestionId))
            .ToListAsync(ct);
        var criteriaByQuestion = criteria
            .GroupBy(c => c.QuestionId)
            .ToDictionary(g => g.Key, g => g.Select(c => new ParsedAnswerCriteriaDTO
            {
                Criteria = c.Criteria,
                Point = c.Point
            }).ToList());

        return parsedAnswers.Select(p => new ParsedAnswerDTO
        {
            ParsedAnswerId = p.ParsedAnswerId,
            QuestionId = p.QuestionId,
            QuestionTitle = p.Question.Title,
            MaxScore = p.Question.Point,
            Criteria = criteriaByQuestion.TryGetValue(p.QuestionId, out var list) ? list : [],
            ElementId = p.ElementId,
            ExtractedText = p.ExtractedText,
            ExtractedXml = p.Extracted_Xml,
            ExtractedImageUrl = _imageUrls.BuildParsedAnswerImageUrl(p.ParsedAnswerId, p.ExtractedImageUrl),
            CreatedAt = p.CreatedAt
        }).ToList();
    }

    // The submission status only moves forward, so a later grading step cannot undo an earlier one.
    private async Task AdvanceSubmissionStatusAsync(Guid submissionId, SubmissionStatus status, CancellationToken ct)
    {
        var submission = await _db.StudentSubmissions
            .FirstOrDefaultAsync(s => s.SubmissionId == submissionId, ct);

        // A submission reopened by an approved appeal sits on ReGrade (the last enum value) but is
        // still on its way to AI_Graded / Lecturer_Reviewed / Final, so it may keep moving forward.
        if (submission is null
            || (!StatusTransition.IsForward(submission.Status, status) && submission.Status != SubmissionStatus.ReGrade))
            return;

        submission.Status = status;
        submission.UpdatedDate = VietnamTime.Now;
    }

    // Recomputes the submission status from its grading results: a lecturer result marks the
    // submission as lecturer reviewed, an AI result as AI graded (same progression for AI and lecturer).
    private async Task SyncSubmissionStatusAsync(Guid submissionId, CancellationToken ct)
    {
        var submission = await _db.StudentSubmissions
            .FirstOrDefaultAsync(s => s.SubmissionId == submissionId, ct);
        if (submission is null)
            return;

        var histories = await _db.SubmissionGradingHistories.AsNoTracking()
            .Where(h => h.SubmissionId == submissionId)
            .ToListAsync(ct);

        // Re-grade histories alone keep the submission in the reopened state; a real AI or lecturer
        // result moves it on to the matching grading stage.
        var status = histories.Count > 0 ? SubmissionStatus.ReGrade : SubmissionStatus.Submitted;
        if (histories.Any(h => h.EvaluationType == EvaluationType.AI))
            status = SubmissionStatus.AI_Graded;
        if (histories.Any(h => h.EvaluationType == EvaluationType.Lecturer))
            status = SubmissionStatus.Lecturer_Reviewed;

        if (submission.Status == status)
            return;

        submission.Status = status;
        submission.UpdatedDate = VietnamTime.Now;
    }

    private Task<bool> SubmissionExistsAsync(Guid submissionId, CancellationToken ct)
        => _db.StudentSubmissions.AsNoTracking().AnyAsync(s => s.SubmissionId == submissionId, ct);

    private Task<Assignment?> FindAssignmentAsync(Guid submissionId, Guid staffId, CancellationToken ct)
        => _db.Assignments
            .Include(a => a.GradingSession)
            .Where(a => a.SubmissionId == submissionId && a.StaffId == staffId)
            .OrderByDescending(a => a.AssignedDate)
            .FirstOrDefaultAsync(ct);

    // Grading actions still require the caller to be the monitor assigned to this submission.
    private async Task<Result<Assignment>> GetAssignmentAsync(Guid submissionId, Guid staffId, CancellationToken ct)
    {
        var assignment = await FindAssignmentAsync(submissionId, staffId, ct);

        return assignment is null
            ? Result<Assignment>.Failure("You are not assigned to grade this submission.", "FORBIDDEN")
            : Result<Assignment>.Success(assignment);
    }

    private sealed record GradingCycleContext(
        Assignment Assignment,
        bool IsBlindRegrade,
        int? BaselineRound,
        DateTime? AppealCutoff = null);

    private async Task<GradingCycleContext> ResolveCycleContextAsync(
        Guid submissionId,
        Assignment currentAssignment,
        IReadOnlyList<SubmissionGradingHistory> allHistories,
        CancellationToken ct)
    {
        // Blind grading belongs to a regrade round only. A monitor who is handed the same
        // submission again inside the same grading session (reassignment / hand-over) must still
        // see that session's histories, otherwise the grading screen shows an empty list.
        var currentGradingSession = currentAssignment.GradingSession;
        var isRegradeSession = currentGradingSession?.Type == GradingSessionType.ReGrade
            || IsRegradeSessionTitle(currentGradingSession?.Title);

        var activeAppeal = await _db.Applications.AsNoTracking()
            .FirstOrDefaultAsync(a => a.SubmissionId == submissionId &&
                           (a.Status == ApplicationStatus.APPROVED || a.Status == ApplicationStatus.IN_PROGRESS), ct);
        var hasActiveAppeal = activeAppeal is not null;

        if (!isRegradeSession && !hasActiveAppeal)
            return new GradingCycleContext(currentAssignment, IsBlindRegrade: false, BaselineRound: null);

        // Assignments from the same session are hand-overs, not a previous grading round.
        var otherAssignments = await _db.Assignments.AsNoTracking()
            .Include(a => a.GradingSession)
            .Where(a => a.SubmissionId == submissionId
                        && a.AssignmentId != currentAssignment.AssignmentId
                        && a.GradingSessionId != currentAssignment.GradingSessionId)
            .ToListAsync(ct);

        var isRegradeByTitle = isRegradeSession;
        var currentSessionCreated = currentAssignment.GradingSession?.CreatedDate;
        var hasPriorAssignment = otherAssignments.Any(a =>
            a.AssignedDate < currentAssignment.AssignedDate
            || (a.AssignedDate == currentAssignment.AssignedDate
                && (a.Status == AssignmentStatus.COMPLETED
                    || (currentSessionCreated.HasValue
                        && a.GradingSession is not null
                        && a.GradingSession.CreatedDate < currentSessionCreated.Value))));

        var isBlindRegrade = isRegradeByTitle || hasPriorAssignment || hasActiveAppeal;
        if (!isBlindRegrade)
            return new GradingCycleContext(currentAssignment, IsBlindRegrade: false, BaselineRound: null);

        if (hasActiveAppeal && activeAppeal is not null)
        {
            // ApprovedAt is fixed at approval time; UpdatedDay moves on every later status change
            // (e.g. APPROVED -> IN_PROGRESS) and would push regrade drafts out of the cycle.
            var cutoff = activeAppeal.ApprovedAt ?? activeAppeal.UpdatedDay;
            var priorHistories = allHistories
                .Where(h => h.CreatedAt <= cutoff)
                .ToList();
            var maxPriorRound = priorHistories.Count > 0 ? priorHistories.Max(h => h.GradingRound) : (int?)null;
            return new GradingCycleContext(currentAssignment, IsBlindRegrade: true, BaselineRound: maxPriorRound, AppealCutoff: cutoff);
        }

        var officials = allHistories
            .Where(h => h.Status == SubmissionGradingHistoryStatus.OFFICIAL)
            .OrderBy(h => h.GradingRound)
            .ThenBy(h => h.CreatedAt)
            .ToList();

        int? baselineRound = null;
        var isCurrentFinalized = currentAssignment.Status == AssignmentStatus.COMPLETED;

        if (isCurrentFinalized && officials.Count >= 2)
        {
            baselineRound = officials[^2].GradingRound;
        }
        else if (!isCurrentFinalized && officials.Count > 0)
        {
            baselineRound = officials[^1].GradingRound;
        }
        else
        {
            var priorHistories = allHistories
                .Where(h => h.CreatedAt < currentAssignment.AssignedDate)
                .ToList();
            if (priorHistories.Count > 0)
                baselineRound = priorHistories.Max(h => h.GradingRound);
        }

        return new GradingCycleContext(currentAssignment, IsBlindRegrade: true, BaselineRound: baselineRound);
    }

    private static int ExtractQuestionNumber(string? title)
    {
        var match = Regex.Match(title ?? string.Empty, @"\d+");
        return match.Success && int.TryParse(match.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            ? value
            : 0;
    }

    private static bool IsRegradeSessionTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return false;

        return title.Contains("phúc khảo", StringComparison.OrdinalIgnoreCase)
            || title.Contains("phuc khao", StringComparison.OrdinalIgnoreCase)
            || title.Contains("regrade", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsInCurrentCycle(SubmissionGradingHistory history, GradingCycleContext cycle)
    {
        if (!cycle.IsBlindRegrade)
            return true;

        if (cycle.AppealCutoff.HasValue)
            return history.CreatedAt > cycle.AppealCutoff.Value;

        if (!cycle.BaselineRound.HasValue)
            return history.CreatedAt >= cycle.Assignment.AssignedDate;

        if (history.GradingRound > cycle.BaselineRound.Value)
            return true;

        // Drafts carry round 0, so a draft belongs to the current cycle when it was created after
        // the monitor received the submission (an earlier draft stays in its own cycle).
        return history.GradingRound == DraftGradingRound
            && history.CreatedAt >= cycle.Assignment.AssignedDate;
    }

    private static List<SubmissionGradingHistory> FilterHistoriesForCurrentCycle(
        IReadOnlyList<SubmissionGradingHistory> allHistories,
        GradingCycleContext cycle)
        => allHistories.Where(h => IsInCurrentCycle(h, cycle)).ToList();

    private static bool HasOfficialForCycle(
        IReadOnlyList<SubmissionGradingHistory> allHistories,
        GradingCycleContext cycle)
    {
        if (cycle.Assignment.Status == AssignmentStatus.COMPLETED)
            return true;

        return allHistories.Any(h =>
            h.Status == SubmissionGradingHistoryStatus.OFFICIAL && IsInCurrentCycle(h, cycle));
    }

    // Rounds are created by official results only: the first official grade of a submission is round
    // 1, the next one round 2, and so on. Drafts never consume a round number.
    private async Task<int> ResolveNextOfficialRoundAsync(Guid submissionId, Guid historyId, CancellationToken ct)
    {
        var officialRounds = await _db.SubmissionGradingHistories.AsNoTracking()
            .Where(h => h.SubmissionId == submissionId
                        && h.HistoryId != historyId
                        && h.Status == SubmissionGradingHistoryStatus.OFFICIAL)
            .Select(h => h.GradingRound)
            .ToListAsync(ct);

        return officialRounds.Count == 0 ? 1 : officialRounds.Max() + 1;
    }

    private IQueryable<SubmissionGradingHistory> HistoriesWithDetails()
        => _db.SubmissionGradingHistories
            .Include(h => h.Details).ThenInclude(d => d.ParsedAnswer).ThenInclude(p => p.Question);

    private async Task<Result<GradingHistoryDTO>> ReloadAsync(Guid historyId, CancellationToken ct)
    {
        var saved = await HistoriesWithDetails().AsNoTracking().FirstAsync(h => h.HistoryId == historyId, ct);
        var assignments = await LoadAssignmentsAsync(saved.SubmissionId, ct);
        return Result<GradingHistoryDTO>.Success(Map(saved, ResolveGraderName(assignments, saved.CreatedAt)));
    }

    // A grading history does not store who created it, so the monitor comes from the submission's
    // assignment list: the latest assignment that existed when the history was created.
    private async Task<List<Assignment>> LoadAssignmentsAsync(Guid submissionId, CancellationToken ct)
        => await _db.Assignments.AsNoTracking()
            .Include(a => a.Staff)
            .Where(a => a.SubmissionId == submissionId)
            .OrderBy(a => a.AssignedDate)
            .ToListAsync(ct);

    private static Assignment? ResolveGraderAssignment(IReadOnlyList<Assignment> assignments, DateTime createdAt)
    {
        if (assignments.Count == 0)
            return null;

        var active = assignments.LastOrDefault(a => a.AssignedDate <= createdAt);
        return active ?? assignments[0];
    }

    private static string? ResolveGraderName(IReadOnlyList<Assignment> assignments, DateTime createdAt)
        => ResolveGraderAssignment(assignments, createdAt)?.Staff?.FullName;

    private static string BuildRubric(IEnumerable<SubmissionParsedAnswer> answers, IReadOnlyList<QuestionCriteria> criteria)
    {
        var sb = new StringBuilder();
        foreach (var question in answers.Select(a => a.Question).DistinctBy(q => q.QuestionId).OrderBy(q => q.Title))
        {
            sb.AppendLine($"{question.Title} (question_id: {question.QuestionId}, max {question.Point} points)");
            foreach (var c in criteria.Where(c => c.QuestionId == question.QuestionId))
                sb.AppendLine($"  - {c.Criteria} ({c.Point} points)");
            sb.AppendLine();
        }
        return sb.ToString();
    }

    /// <summary>
    /// Attaches the images the AI grades against, each preceded by a label naming its question and
    /// its role: the student's answer image, and the reference image of the diagram element the
    /// answer is connected to.
    /// </summary>
    private async Task<List<DocxImageDto>> LoadImagesAsync(IEnumerable<SubmissionParsedAnswer> answers, CancellationToken ct)
    {
        var images = new List<DocxImageDto>();
        var loadedPaths = new HashSet<string>(StringComparer.Ordinal);

        foreach (var answer in answers
                     .OrderBy(a => a.Question.Title)
                     .ThenBy(a => a.CreatedAt))
        {
            var questionLabel = $"{answer.Question.Title} (question_id: {answer.Question.QuestionId})";

            if (!string.IsNullOrWhiteSpace(answer.ExtractedImageUrl) &&
                loadedPaths.Add(answer.ExtractedImageUrl))
            {
                var answerImage = await TryLoadImageAsync(
                    answer.ExtractedImageUrl,
                    $"[HÌNH ẢNH BÀI LÀM] Câu {questionLabel}",
                    ct);
                if (answerImage is not null)
                    images.Add(answerImage);
            }

            var element = answer.Element;
            var storedPath = element?.FileTemplateUrl;
            if (element is null ||
                !DiagramElementImagePath.Matches(element.ElementId, storedPath) ||
                !loadedPaths.Add(storedPath!) )
                continue;

            var diagramName = answer.Question.Diagram?.Name ?? "reference";
            var elementImage = await TryLoadImageAsync(
                storedPath!,
                $"[HÌNH ẢNH MẪU - SƠ ĐỒ {diagramName} > Phần tử {element.ElementCode} {element.Name}] Câu {questionLabel}",
                ct);
            if (elementImage is not null)
                images.Add(elementImage);
        }

        return images;
    }

    /// <summary>
    /// Loads the Given File attached to the submission's examination only when it is the current
    /// version. A missing file or a failed read is not an error: the AI grades without it.
    /// </summary>
    private async Task<GivenFileGradingContextDto?> LoadCurrentGivenFileAsync(Guid submissionId, CancellationToken ct)
    {
        var submission = await _db.StudentSubmissions.AsNoTracking()
            .Where(item => item.SubmissionId == submissionId)
            .Select(item => new { item.ExaminationSessionId, item.StudentId })
            .FirstOrDefaultAsync(ct);
        if (submission?.ExaminationSessionId is null)
            return null;

        var session = await _db.ExaminationSessions.AsNoTracking()
            .Where(item => item.ExaminationSessionId == submission.ExaminationSessionId.Value)
            .Select(item => new { item.ExaminationId, item.StartDate })
            .FirstOrDefaultAsync(ct);
        if (session is null)
            return null;

        var givenFileId = await _db.Examinations.AsNoTracking()
            .Where(examination => examination.ExaminationId == session.ExaminationId)
            .Select(examination => examination.GivenFileId)
            .FirstOrDefaultAsync(ct);
        if (givenFileId is null)
            return null;

        var givenFile = await _db.GivenFiles.AsNoTracking()
            .FirstOrDefaultAsync(file => file.GivenFileId == givenFileId.Value && file.IsCurrent, ct);
        if (givenFile is null)
            return null;

        var student = await _db.Students.AsNoTracking()
            .Where(item => item.Id == submission.StudentId)
            .Select(item => new { item.FullName, item.StudentCode })
            .FirstOrDefaultAsync(ct);

        try
        {
            var file = await _storage.DownloadAsync(givenFile.StoragePath, givenFile.DisplayName, ct);
            await using var stream = file.Content;
            var content = await _gemini.ExtractTextFromDocxAsync(stream, ct);
            return new GivenFileGradingContextDto
            {
                DisplayName = givenFile.DisplayName,
                Version = givenFile.Version,
                Content = content ?? string.Empty,
                StudentFullName = student?.FullName ?? string.Empty,
                StudentCode = student?.StudentCode ?? string.Empty,
                ExamDate = session.StartDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            };
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }
    }

    // A missing reference image must not fail the grading run; the text/XML evidence still counts.
    private async Task<DocxImageDto?> TryLoadImageAsync(string path, string label, CancellationToken ct)
    {
        try
        {
            var file = await _storage.DownloadAsync(path, Path.GetFileName(path), ct);
            await using var stream = file.Content;

            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms, ct);

            return new DocxImageDto
            {
                MimeType = GetMimeType(path),
                Base64Data = Convert.ToBase64String(ms.ToArray()),
                Label = label
            };
        }
        catch
        {
            return null;
        }
    }

    private static string GetMimeType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        _ => "image/png"
    };

    /// <summary>
    /// Every criterion of the current failing rubric must be checked on each AI grading.
    /// When the AI leaves criteria out, ask it once more for only the missing criteria and merge.
    /// </summary>
    private async Task<GradingResultDto> EnsureFailingCriteriaCheckedAsync(
        GradingResultDto aiResult,
        IReadOnlyList<(Question Question, SubmissionParsedAnswer ParsedAnswer)> pairs,
        string rubric,
        List<DocxImageDto>? images,
        IReadOnlyList<FailingCriteria> failingCriteria,
        GivenFileGradingContextDto? givenFile,
        CancellationToken ct)
    {
        if (failingCriteria.Count == 0)
            return aiResult;

        var existing = aiResult.FailingCriteriaResults;
        var checkedCodes = existing
            .Select(result => result.Code?.Trim())
            .Where(code => !string.IsNullOrWhiteSpace(code))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var missing = failingCriteria
            .Where(criterion => !checkedCodes.Contains(criterion.Code.Trim()))
            .ToList();
        if (missing.Count == 0)
            return aiResult;

        var missingCodes = missing
            .Select(criterion => criterion.Code.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var retry = await _gemini.GradeSubmissionAnswersAsync(pairs, rubric, images, missing, givenFile, ct);

        var merged = existing.ToList();
        foreach (var result in retry.FailingCriteriaResults)
        {
            var code = result.Code?.Trim();
            if (string.IsNullOrWhiteSpace(code) || !missingCodes.Contains(code))
                continue;
            if (merged.Any(item => string.Equals(item.Code?.Trim(), code, StringComparison.OrdinalIgnoreCase)))
                continue;
            merged.Add(result);
        }
        aiResult.FailingCriteriaResults = merged;
        return aiResult;
    }

    /// <summary>
    /// Adds every triggered failing criterion to the affected answer and to the overall feedback,
    /// always with its code, so the consequence is visible on the grading result.
    /// </summary>
    private static void ApplyFailingCriteria(
        GradingResultDto aiResult,
        List<SubmissionItemDetail> details,
        IReadOnlyList<SubmissionParsedAnswer> parsedAnswers,
        IReadOnlyList<FailingCriteria> failingCriteria)
    {
        if (failingCriteria.Count == 0 || aiResult.FailingCriteriaResults.Count == 0)
            return;

        var criteriaByCode = failingCriteria
            .GroupBy(criterion => criterion.Code.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

        var feedbackLines = new List<string>();
        var zeroWholeExam = false;
        foreach (var match in aiResult.FailingCriteriaResults)
        {
            if (!match.Matched)
                continue;

            var code = match.Code?.Trim() ?? string.Empty;
            if (code.Length == 0 || !criteriaByCode.TryGetValue(code, out var criterion))
                continue;

            if (IsWholeExamZeroConsequence(criterion.Consequence))
                zeroWholeExam = true;

            var line = $"{criterion.Code} ({criterion.Area}): {criterion.Consequence.Trim()}";
            var evidence = match.Comment?.Trim();
            if (!string.IsNullOrWhiteSpace(evidence))
            {
                if (evidence.StartsWith(criterion.Code, StringComparison.OrdinalIgnoreCase))
                    evidence = evidence[criterion.Code.Length..].TrimStart(':', '-', ' ');
                if (evidence.Length > 0)
                    line += $" {evidence}";
            }

            feedbackLines.Add(line);

            var area = string.IsNullOrWhiteSpace(criterion.Area) ? match.Area : criterion.Area;
            var targetQuestionIds = ResolveQuestionIdsForArea(area, parsedAnswers);
            foreach (var detail in details)
            {
                var questionId = parsedAnswers
                    .First(answer => answer.ParsedAnswerId == detail.ParsedAnswerId).QuestionId;
                if (!targetQuestionIds.Contains(questionId))
                    continue;

                detail.Comment = string.IsNullOrWhiteSpace(detail.Comment)
                    ? line
                    : $"{detail.Comment.Trim()}\n{line}";
            }
        }

        // A matched criterion whose consequence is a whole-examination zero overrides every score.
        if (zeroWholeExam)
        {
            foreach (var detail in details)
                detail.Score = 0m;
        }

        if (feedbackLines.Count == 0)
            return;

        var existing = aiResult.OverallComment?.Trim();
        aiResult.OverallComment = string.IsNullOrWhiteSpace(existing)
            ? string.Join("\n", feedbackLines)
            : $"{existing}\n{string.Join("\n", feedbackLines)}";
    }

    // The submission must not have a question more than once, nor more questions than the paper set
    // states. A question that breaks this rule receives 0 points (only that question). When the current
    // failing rubric has a rule about this, its criterion takes priority: it is marked matched and its
    // code is written under the question that breaks the rule.
    private static void ApplyQuestionCountRules(
        GradingResultDto aiResult,
        List<SubmissionItemDetail> details,
        IReadOnlyList<SubmissionParsedAnswer> parsedAnswers,
        IReadOnlyList<FailingCriteria> failingCriteria,
        int? totalQuestions,
        HashSet<Guid> paperSetQuestionIds)
    {
        var questionById = parsedAnswers
            .GroupBy(a => a.QuestionId)
            .ToDictionary(g => g.Key, g => g.First().Question);

        var duplicateQuestions = parsedAnswers
            .GroupBy(a => a.QuestionId)
            .Where(g => g.Count() > 1)
            .ToDictionary(g => g.Key, g => g.Count());

        var distinctIds = questionById.Keys.ToList();
        var extraQuestionIds = new List<Guid>();
        if (totalQuestions.HasValue && totalQuestions.Value > 0 && distinctIds.Count > totalQuestions.Value)
        {
            var inPaper = distinctIds.Where(paperSetQuestionIds.Contains)
                .OrderBy(id => questionById[id].Title, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var notInPaper = distinctIds.Where(id => !paperSetQuestionIds.Contains(id))
                .OrderBy(id => questionById[id].Title, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var keepInPaper = Math.Max(0, totalQuestions.Value - notInPaper.Count);
            extraQuestionIds = inPaper.Skip(keepInPaper).Concat(notInPaper).ToList();
        }

        if (duplicateQuestions.Count == 0 && extraQuestionIds.Count == 0)
            return;

        var results = aiResult.FailingCriteriaResults.ToList();
        var overallLines = new List<string>();

        foreach (var (questionId, count) in duplicateQuestions)
        {
            var criterion = FindQuestionCountCriterion(failingCriteria, duplicate: true);
            var line = BuildQuestionCountLine(criterion,
                $"Duplicate question: submitted {count} times. This question receives 0 points.");
            ZeroQuestionDetails(details, parsedAnswers, questionId, line, replaceDuplicateComment: true);
            MarkCriterionMatched(results, criterion, line);
            overallLines.Add(line);
        }

        foreach (var questionId in extraQuestionIds)
        {
            var criterion = FindQuestionCountCriterion(failingCriteria, duplicate: false);
            var line = BuildQuestionCountLine(criterion,
                $"More questions than the paper set total questions ({totalQuestions}). This extra question receives 0 points.");
            ZeroQuestionDetails(details, parsedAnswers, questionId, line, replaceDuplicateComment: false);
            MarkCriterionMatched(results, criterion, line);
            overallLines.Add(line);
        }

        aiResult.FailingCriteriaResults = results;
        if (overallLines.Count > 0)
        {
            var extraFeedback = string.Join("\n", overallLines.Distinct());
            var existing = aiResult.OverallComment?.Trim();
            aiResult.OverallComment = string.IsNullOrWhiteSpace(existing)
                ? extraFeedback
                : $"{existing}\n{extraFeedback}";
        }
    }

    private static FailingCriteria? FindQuestionCountCriterion(
        IReadOnlyList<FailingCriteria> criteria, bool duplicate)
    {
        string[] duplicateKeywords =
        [
            "duplicate", "repeated", "twice", "trùng", "lặp", "2 lần", "hai lần"
        ];
        string[] extraKeywords =
        [
            "extra question", "more question", "additional question", "total question",
            "question count", "exceed", "thừa", "nhiều câu", "số câu", "vượt quá số câu"
        ];
        var keywords = duplicate ? duplicateKeywords : extraKeywords;

        return criteria.FirstOrDefault(criterion =>
        {
            var text = $"{criterion.Area} {criterion.FailingDescription} {criterion.Consequence}".ToLowerInvariant();
            return keywords.Any(keyword => text.Contains(keyword, StringComparison.Ordinal));
        });
    }

    private static string BuildQuestionCountLine(FailingCriteria? criterion, string fallback)
    {
        if (criterion is null)
            return fallback;

        var code = string.IsNullOrWhiteSpace(criterion.Code) ? "RULE" : criterion.Code.Trim();
        var line = $"{code} ({criterion.Area}): {fallback}";
        if (!string.IsNullOrWhiteSpace(criterion.Consequence))
            line += $" {criterion.Consequence.Trim()}";
        return line;
    }

    private static void ZeroQuestionDetails(
        List<SubmissionItemDetail> details,
        IReadOnlyList<SubmissionParsedAnswer> parsedAnswers,
        Guid questionId,
        string line,
        bool replaceDuplicateComment)
    {
        var parsedAnswerIds = parsedAnswers
            .Where(answer => answer.QuestionId == questionId)
            .Select(answer => answer.ParsedAnswerId)
            .ToHashSet();

        foreach (var detail in details.Where(d => parsedAnswerIds.Contains(d.ParsedAnswerId)))
        {
            detail.Score = 0m;
            var existing = detail.Comment?.Trim();
            if (string.IsNullOrWhiteSpace(existing) ||
                (replaceDuplicateComment &&
                 existing.StartsWith("Duplicate answer for this question", StringComparison.OrdinalIgnoreCase)))
            {
                detail.Comment = line;
            }
            else if (!existing.Contains(line, StringComparison.Ordinal))
            {
                detail.Comment = $"{existing}\n{line}";
            }
        }
    }

    private static void MarkCriterionMatched(
        List<FailingCriteriaResultDto> results,
        FailingCriteria? criterion,
        string line)
    {
        if (criterion is null || string.IsNullOrWhiteSpace(criterion.Code))
            return;

        var code = criterion.Code.Trim();
        var existing = results.FirstOrDefault(result =>
            string.Equals(result.Code?.Trim(), code, StringComparison.OrdinalIgnoreCase));
        if (existing is null)
        {
            results.Add(new FailingCriteriaResultDto
            {
                Code = code,
                Area = criterion.Area ?? string.Empty,
                Matched = true,
                Comment = line
            });
            return;
        }

        existing.Matched = true;
        if (string.IsNullOrWhiteSpace(existing.Comment))
            existing.Comment = line;
    }

    private async Task<(int? TotalQuestions, HashSet<Guid> QuestionIds)> LoadPaperSetRuleAsync(
        Guid submissionId, CancellationToken ct)
    {
        var sessionId = await _db.StudentSubmissions.AsNoTracking()
            .Where(submission => submission.SubmissionId == submissionId)
            .Select(submission => submission.ExaminationSessionId)
            .FirstOrDefaultAsync(ct);
        if (sessionId is null)
            return (null, []);

        var paperSetId = await _db.ExaminationSessions.AsNoTracking()
            .Where(session => session.ExaminationSessionId == sessionId.Value)
            .Select(session => session.PaperSetId)
            .FirstOrDefaultAsync(ct);
        if (paperSetId is null)
            return (null, []);

        var paperSet = await _db.PaperSets.AsNoTracking()
            .Where(item => item.PaperSetId == paperSetId.Value)
            .Select(item => new
            {
                item.TotalQuestions,
                QuestionIds = item.Questions.Select(question => question.QuestionId).ToList()
            })
            .FirstOrDefaultAsync(ct);
        if (paperSet is null)
            return (null, []);

        return (paperSet.TotalQuestions, paperSet.QuestionIds.ToHashSet());
    }

    private static bool IsWholeExamZeroConsequence(string? consequence)
    {
        var text = NormalizeTemplateText(consequence);
        if (text.Length == 0)
            return false;
        var mentionsWholeExam =
            text.Contains("entire examination") || text.Contains("entire exam") ||
            text.Contains("whole examination") || text.Contains("whole exam") ||
            text.Contains("toàn bộ bài thi") || text.Contains("toan bo bai thi");
        return mentionsWholeExam && WholeExamZeroRegex.IsMatch(text);
    }

    /// <summary>
    /// The Given File must be used directly. When the submission does not contain the Given File
    /// sections, force the template-compliance criterion to matched so its consequence applies.
    /// </summary>
    private static void EnforceGivenFileTemplateCompliance(
        GradingResultDto aiResult,
        IReadOnlyList<SubmissionParsedAnswer> parsedAnswers,
        IReadOnlyList<FailingCriteria> failingCriteria,
        GivenFileGradingContextDto? givenFile)
    {
        if (givenFile is null || string.IsNullOrWhiteSpace(givenFile.Content))
            return;

        var templateCriteria = failingCriteria
            .Where(criterion =>
            {
                var text = $"{criterion.Area} {criterion.FailingDescription}";
                return text.Contains("template compliance", StringComparison.OrdinalIgnoreCase)
                       || text.Contains("given file", StringComparison.OrdinalIgnoreCase);
            })
            .ToList();
        if (templateCriteria.Count == 0)
            return;
        if (UsesGivenFileTemplate(parsedAnswers, givenFile.Content, out var evidence))
            return;

        var results = aiResult.FailingCriteriaResults.ToList();
        foreach (var criterion in templateCriteria)
        {
            var code = criterion.Code?.Trim() ?? string.Empty;
            if (code.Length == 0)
                continue;

            var comment = $"{criterion.Code}: Submission does not follow the Given File template ({evidence}).";
            var existing = results.FirstOrDefault(result =>
                string.Equals(result.Code?.Trim(), code, StringComparison.OrdinalIgnoreCase));
            if (existing is null)
            {
                results.Add(new FailingCriteriaResultDto
                {
                    Code = criterion.Code ?? string.Empty,
                    Area = criterion.Area ?? string.Empty,
                    Matched = true,
                    Comment = comment
                });
            }
            else if (!existing.Matched)
            {
                existing.Matched = true;
                existing.Comment = comment;
            }
        }
        aiResult.FailingCriteriaResults = results;
    }

    private static bool UsesGivenFileTemplate(
        IReadOnlyList<SubmissionParsedAnswer> parsedAnswers,
        string givenFileContent,
        out string evidence)
    {
        evidence = string.Empty;
        var submissionText = NormalizeTemplateText(string.Join("\n",
            parsedAnswers.Select(answer => answer.ExtractedText)));
        // No text to compare: leave the decision to the AI.
        if (submissionText.Length == 0)
            return true;

        var headings = ExtractTemplateHeadings(givenFileContent);
        if (headings.Any(heading => submissionText.Contains(NormalizeTemplateText(heading))))
            return true;

        var markers = ExtractTemplateMarkers(givenFileContent, headings);
        if (headings.Count == 0 && markers.Count == 0)
            return true; // The Given File has no structure to compare.

        var matchedMarkers = markers.Count(marker =>
            submissionText.Contains(NormalizeTemplateText(marker)));
        if (markers.Count > 0 && matchedMarkers >= Math.Min(2, markers.Count))
            return true;

        evidence = headings.Count > 0
            ? $"missing Given File sections: {string.Join(", ", headings.Take(4))}"
            : "Given File text is not present in the submission";
        return false;
    }

    private static List<string> ExtractTemplateHeadings(string content)
    {
        var headings = new List<string>();
        foreach (Match match in GivenFileSectionHeadingRegex.Matches(content ?? string.Empty))
        {
            var heading = match.Value.Trim().TrimEnd(':', '：').Trim();
            if (heading.Length > 0 && !headings.Contains(heading, StringComparer.OrdinalIgnoreCase))
                headings.Add(heading);
        }
        return headings;
    }

    private static List<string> ExtractTemplateMarkers(string content, IReadOnlyList<string> headings)
    {
        var markers = new List<string>();
        foreach (var rawLine in (content ?? string.Empty).Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length < 10 || line.Length > 120)
                continue;
            if (line.Contains("must replace", StringComparison.OrdinalIgnoreCase))
                continue;
            if (line.Contains('<') || line.Contains('>'))
                continue;
            if (GivenFileSectionHeadingRegex.IsMatch(line))
                continue;
            var withoutColon = line.TrimEnd(':', '：').Trim();
            if (headings.Any(heading => string.Equals(heading, withoutColon, StringComparison.OrdinalIgnoreCase)))
                continue;
            if (line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length < 2)
                continue;
            if (!markers.Contains(line, StringComparer.OrdinalIgnoreCase))
                markers.Add(line);
        }
        return markers;
    }

    private static string NormalizeTemplateText(string? value)
        => WhitespaceRegex.Replace(value ?? string.Empty, " ").Trim().ToLowerInvariant();

    private static HashSet<Guid> ResolveQuestionIdsForArea(
        string? area, IReadOnlyList<SubmissionParsedAnswer> parsedAnswers)
    {
        var number = ExtractQuestionNumber(area);
        if (number <= 0)
            return [];

        return parsedAnswers
            .Select(answer => answer.Question)
            .Where(question => ExtractQuestionNumber(question.Title) == number)
            .Select(question => question.QuestionId)
            .ToHashSet();
    }

    // An unclear/unreadable image cannot be graded by AI, so the question is handed to the monitor.
    private static string BuildManualGradingComment(string notRecognized)
    {
        var reason = notRecognized.Contains("clear", StringComparison.OrdinalIgnoreCase)
                     || notRecognized.Contains("blur", StringComparison.OrdinalIgnoreCase)
                     || notRecognized.Contains("mờ", StringComparison.OrdinalIgnoreCase)
                     || notRecognized.Contains("nhòe", StringComparison.OrdinalIgnoreCase)
                     || notRecognized.Contains("không rõ", StringComparison.OrdinalIgnoreCase)
            ? "picture not clear"
            : "unreadable";

        return $"Monitor must grade this question manually because '{reason}'!";
    }

    private static Result<GradingHistoryDTO> Fail(string? error, string? code)
        => Result<GradingHistoryDTO>.Failure(error ?? "Request failed.", code);

    private static GradingHistoryDTO Map(SubmissionGradingHistory h, string? graderName = null) => new()
    {
        HistoryId = h.HistoryId,
        SubmissionId = h.SubmissionId,
        EvaluationType = h.EvaluationType,
        GradingRound = h.GradingRound,
        TotalScore = h.TotalScore,
        GeneralFeedback = h.GeneralFeedback,
        Status = h.Status,
        CreatedAt = h.CreatedAt,
        GraderName = graderName,
        Details = h.Details
            .OrderBy(d => d.ParsedAnswer.Question.Title)
            .Select(d => new GradingItemDetailDTO
            {
                DetailId = d.DetailId,
                ParsedAnswerId = d.ParsedAnswerId,
                QuestionId = d.ParsedAnswer.QuestionId,
                QuestionTitle = d.ParsedAnswer.Question.Title,
                MaxScore = d.ParsedAnswer.Question.Point,
                Score = d.Score,
                Comment = d.Comment
            }).ToList()
    };
}