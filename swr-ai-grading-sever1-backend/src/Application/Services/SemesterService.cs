using System.Text.RegularExpressions;
using Application.Common;
using Application.Common.Interfaces;
using Application.DTOs.Semesters;
using Application.Interfaces;
using ClosedXML.Excel;
using Domain.Entities;
using Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace Application.Services;

public class SemesterService : ISemesterService
{
	private readonly ISemesterRepository _repository;
	private readonly IExaminationRepository _examinationRepository;
	private readonly IPaperSetRepository _paperSetRepository;
	private readonly IUserRepository _userRepository;
	private readonly IApplicationDbContext _dbContext;
	private readonly IUnitOfWork _unitOfWork;
	private readonly ISupabaseStorage _storage;

	public SemesterService(
		ISemesterRepository repository,
		IExaminationRepository examinationRepository,
		IPaperSetRepository paperSetRepository,
		IUserRepository userRepository,
		IApplicationDbContext dbContext,
		IUnitOfWork unitOfWork,
		ISupabaseStorage storage)
	{
		_repository = repository;
		_examinationRepository = examinationRepository;
		_paperSetRepository = paperSetRepository;
		_userRepository = userRepository;
		_dbContext = dbContext;
		_unitOfWork = unitOfWork;
		_storage = storage;
	}

	public async Task<PagedResult<SemesterDTO>> GetPagedAsync(
		PagedRequest request,
		string? sortBy = null,
		string? sortOrder = null,
		CancellationToken ct = default)
	{
		var semesters = await _repository.GetAllAsync(ct);
		var totalCount = semesters.Count;
		var isAscending = string.Equals(sortOrder, "asc", StringComparison.OrdinalIgnoreCase);

		IEnumerable<Semester> sorted = (sortBy?.Trim().ToLowerInvariant()) switch
		{
			"semestercode" or "code" => isAscending
				? semesters.OrderBy(s => s.SemesterCode, StringComparer.OrdinalIgnoreCase)
				: semesters.OrderByDescending(s => s.SemesterCode, StringComparer.OrdinalIgnoreCase),
			"name" => isAscending
				? semesters.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
				: semesters.OrderByDescending(s => s.Name, StringComparer.OrdinalIgnoreCase),
			"enddate" => isAscending
				? semesters.OrderBy(s => s.EndDate)
				: semesters.OrderByDescending(s => s.EndDate),
			"status" => isAscending
				? semesters.OrderBy(s => s.Status).ThenByDescending(s => s.StartDate)
				: semesters.OrderByDescending(s => s.Status).ThenByDescending(s => s.StartDate),
			"createdday" or "created" => isAscending
				? semesters.OrderBy(s => s.CreatedDay)
				: semesters.OrderByDescending(s => s.CreatedDay),
			_ => isAscending
				? semesters.OrderBy(s => s.StartDate)
				: semesters.OrderByDescending(s => s.StartDate)
		};

		var items = sorted
			.Skip((request.Page - 1) * request.PageSize)
			.Take(request.PageSize)
			.Select(ToDto)
			.ToList();

		return new PagedResult<SemesterDTO>
		{
			Items = items,
			TotalCount = totalCount,
			Page = request.Page,
			PageSize = request.PageSize
		};
	}

	// Every semester with its examinations and, under each examination, its sessions.
	public async Task<PagedResult<SemesterOverviewDTO>> GetWithExaminationsAsync(
		PagedRequest request,
		CancellationToken ct = default)
	{
		var semesters = _dbContext.Semesters
			.AsNoTracking()
			.OrderByDescending(s => s.StartDate)
			.ThenBy(s => s.SemesterCode);
		var totalCount = await semesters.CountAsync(ct);
		var items = await semesters
			.Skip((request.Page - 1) * request.PageSize)
			.Take(request.PageSize)
			.Select(s => new SemesterOverviewDTO
			{
				SemesterId = s.SemesterId,
				SemesterCode = s.SemesterCode,
				Name = s.Name,
				StartDate = s.StartDate,
				EndDate = s.EndDate,
				Examinations = s.Examinations
					.OrderBy(e => e.StartDate)
					.ThenBy(e => e.Name)
					.Select(e => new SemesterOverviewExaminationDTO
					{
						ExaminationId = e.ExaminationId,
						Name = e.Name,
						StartDate = e.StartDate,
						EndDate = e.EndDate,
						Sessions = e.StudentExaminations
							.OrderBy(es => es.StartDate)
							.ThenBy(es => es.StartTime)
							.Select(es => new SemesterOverviewSessionDTO
							{
								ExaminationSessionId = es.ExaminationSessionId,
								ExaminationCode = es.ExaminationCode,
								StartDate = es.StartDate,
								StartTime = es.StartTime
							})
							.ToList()
					})
					.ToList()
			})
			.ToListAsync(ct);

		return new PagedResult<SemesterOverviewDTO>
		{
			Items = items,
			TotalCount = totalCount,
			Page = request.Page,
			PageSize = request.PageSize
		};
	}

	public async Task<Result<SemesterDetailDTO>> GetByIdAsync(Guid id, CancellationToken ct = default)
	{
		var semester = await _repository.GetByIdAsync(id, ct);
		return semester is null
			? Result<SemesterDetailDTO>.Failure("Semester not found.", "SEMESTER_NOT_FOUND")
			: Result<SemesterDetailDTO>.Success(await ToDetailDtoAsync(semester, ct));
	}

	// Students enrolled in the semester (added by hand or imported from Excel) with their monitor.
	public async Task<Result<PagedResult<StudentSemesterDTO>>> GetStudentsAsync(
		Guid semesterId,
		PagedRequest request,
		string? search = null,
		CancellationToken ct = default)
	{
		if (!await _dbContext.Semesters.AnyAsync(s => s.SemesterId == semesterId, ct))
			return Result<PagedResult<StudentSemesterDTO>>.Failure("Semester not found.", "SEMESTER_NOT_FOUND");

		request ??= new PagedRequest();
		var query = _dbContext.StudentSemesters.AsNoTracking()
			.Where(x => x.SemesterId == semesterId && !x.Student.IsDeleted);

		if (!string.IsNullOrWhiteSpace(search))
		{
			var term = search.Trim().ToLower();
			query = query.Where(x =>
				x.Student.StudentCode.ToLower().Contains(term)
				|| x.Student.FullName.ToLower().Contains(term)
				|| x.Staff.StaffCode.ToLower().Contains(term)
				|| x.Staff.FullName.ToLower().Contains(term));
		}

		var totalCount = await query.CountAsync(ct);
		var items = await query
			.OrderBy(x => x.Student.StudentCode)
			.Skip((request.Page - 1) * request.PageSize)
			.Take(request.PageSize)
			.Select(x => new StudentSemesterDTO
			{
				StudentId = x.StudentId,
				SemesterId = x.SemesterId,
				StudentCode = x.Student.StudentCode,
				FullName = x.Student.FullName,
				LecturerName = x.Staff.FullName,
				LecturerCode = x.Staff.StaffCode
			})
			.ToListAsync(ct);

		return Result<PagedResult<StudentSemesterDTO>>.Success(new PagedResult<StudentSemesterDTO>
		{
			Items = items,
			TotalCount = totalCount,
			Page = request.Page,
			PageSize = request.PageSize
		});
	}

	public async Task<Result<SemesterDTO>> CreateAsync(CreateSemesterRequest request, CancellationToken ct = default)
	{
		var validation = Validate(request.SemesterCode, request.Name, request.StartDate, request.EndDate);
		if (validation is not null)
			return Result<SemesterDTO>.Failure(validation, "INVALID_SEMESTER");

		if (request.StartDate < VietnamTime.Today)
			return Result<SemesterDTO>.Failure("Cannot create a semester with a start date in the past.", "SEMESTER_START_DATE_IN_PAST");

		if (await _repository.IsDateRangeOverlappingAsync(request.StartDate, request.EndDate, ct: ct))
			return Result<SemesterDTO>.Failure("Semester dates must not overlap another semester.", "SEMESTER_DATE_RANGE_OVERLAP");

		var code = request.SemesterCode.Trim();
		if (await _repository.IsCodeExistsAsync(code, ct))
			return Result<SemesterDTO>.Failure("Semester code already exists.", "SEMESTER_CODE_EXISTS");

        if (request.Status == SemesterStatus.Closed)
			return Result<SemesterDTO>.Failure("Cannot create a semester with status 'Closed'.", "INVALID_SEMESTER_STATUS");

            var now = VietnamTime.Now;
		var semester = new Semester
		{
			SemesterCode = code,
			Name = request.Name.Trim(),
			StartDate = request.StartDate,
			EndDate = request.EndDate,
			CreatedDay = now,
			UpdatedDay = now,
			Status = request.Status
		};

		await _repository.AddAsync(semester, ct);
		await _unitOfWork.SaveChangesAsync(ct);
		return Result<SemesterDTO>.Success(ToDto(semester));
	}

	public async Task<Result<SemesterDTO>> UpdateAsync(Guid id, UpdateSemesterRequest request, CancellationToken ct = default)
	{
		var semester = await _repository.GetByIdAsync(id, ct);
		if (semester is null)
			return Result<SemesterDTO>.Failure("Semester not found.", "SEMESTER_NOT_FOUND");

		var code = request.SemesterCode?.Trim() ?? semester.SemesterCode;
		var name = request.Name?.Trim() ?? semester.Name;
		var startDate = request.StartDate ?? semester.StartDate;
		var endDate = request.EndDate ?? semester.EndDate;
		var validation = Validate(code, name, startDate, endDate);
		if (validation is not null)
			return Result<SemesterDTO>.Failure(validation, "INVALID_SEMESTER");

		if (await _repository.IsDateRangeOverlappingAsync(startDate, endDate, id, ct))
			return Result<SemesterDTO>.Failure("Semester dates must not overlap another semester.", "SEMESTER_DATE_RANGE_OVERLAP");

		if (!string.Equals(code, semester.SemesterCode, StringComparison.OrdinalIgnoreCase)
			&& await _repository.IsCodeExistsAsync(code, ct))
			return Result<SemesterDTO>.Failure("Semester code already exists.", "SEMESTER_CODE_EXISTS");

		semester.SemesterCode = code;
		semester.Name = name;
		semester.StartDate = startDate;
		semester.EndDate = endDate;
		semester.UpdatedDay = VietnamTime.Now;
		if (request.Status.HasValue)
		{
			if (!StatusTransition.IsForward(semester.Status, request.Status.Value))
				return Result<SemesterDTO>.Failure(
					StatusTransition.BuildErrorMessage("semester", semester.Status, request.Status.Value),
					"INVALID_STATUS_TRANSITION");

			semester.Status = request.Status.Value;
		}

		_repository.Update(semester);
		await _unitOfWork.SaveChangesAsync(ct);
		return Result<SemesterDTO>.Success(ToDto(semester));
	}

	public async Task<Result<SemesterDTO>> UpdateStatusAsync(Guid id, UpdateSemesterStatusRequest request, CancellationToken ct = default)
	{
		if (!Enum.IsDefined(request.Status))
			return Result<SemesterDTO>.Failure("Invalid semester status.", "INVALID_SEMESTER_STATUS");

		var semester = await _repository.GetByIdAsync(id, ct);
		if (semester is null)
			return Result<SemesterDTO>.Failure("Semester not found.", "SEMESTER_NOT_FOUND");

		if (!StatusTransition.IsForward(semester.Status, request.Status))
			return Result<SemesterDTO>.Failure(
				StatusTransition.BuildErrorMessage("semester", semester.Status, request.Status),
				"INVALID_STATUS_TRANSITION");

		semester.Status = request.Status;
		semester.UpdatedDay = VietnamTime.Now;
		_repository.Update(semester);
		await _unitOfWork.SaveChangesAsync(ct);
		return Result<SemesterDTO>.Success(ToDto(semester));
	}

	public async Task<Result> DeleteAsync(Guid id, CancellationToken ct = default)
	{
		var semester = await _repository.GetByIdAsync(id, ct);
		if (semester is null)
			return Result.Failure("Semester not found.", "SEMESTER_NOT_FOUND");

		if (await _repository.HasExaminationsAsync(id, ct))
			return Result.Failure("Cannot delete a semester that has examinations.", "SEMESTER_HAS_EXAMINATIONS");

		_repository.Remove(semester);
		await _unitOfWork.SaveChangesAsync(ct);
		return Result.Success();
	}

	/// <summary>
	/// Removes everything created under the semester: the paper sets connected to its examinations
	/// or examination sessions (with their questions, rubrics and diagrams), examinations,
	/// examination sessions and rosters, grading sessions linked to those sessions or paper sets
	/// and assignments, submissions with their parsed answers and grading results (including
	/// uploads that were never attached to an examination session), regrade applications, student
	/// enrolments, and finally the semester itself. The stored files of the removed paper sets and
	/// submissions are deleted from storage afterwards.
	/// </summary>
	public async Task<Result<SemesterPurgeResultDto>> PurgeAsync(Guid id, CancellationToken ct = default)
	{
		var semester = await _repository.GetByIdAsync(id, ct);
		if (semester is null)
			return Result<SemesterPurgeResultDto>.Failure("Semester not found.", "SEMESTER_NOT_FOUND");

		var sessionIds = await _dbContext.ExaminationSessions
			.Where(s => s.SemesterId == id)
			.Select(s => s.ExaminationSessionId)
			.ToListAsync(ct);

		var examinationIds = await _dbContext.Examinations
			.Where(e => e.SemesterId == id)
			.Select(e => e.ExaminationId)
			.ToListAsync(ct);

		// A session may point at a paper set that is not linked to its examination, so both
		// relations are collected. Every such paper set belongs to the semester being purged, so it
		// is removed together with its questions, rubrics and diagrams.
		var sessionPaperSetIds = await _dbContext.ExaminationSessions
			.Where(s => s.SemesterId == id && s.PaperSetId != null)
			.Select(s => s.PaperSetId!.Value)
			.ToListAsync(ct);

		var paperSets = await _dbContext.PaperSets
			.Include(p => p.GradingSessions)
			.Where(p => sessionPaperSetIds.Contains(p.PaperSetId)
				|| (p.ExaminationId != null && examinationIds.Contains(p.ExaminationId.Value)))
			.ToListAsync(ct);
		var paperSetIds = paperSets.Select(p => p.PaperSetId).ToList();

		var questions = await _dbContext.Questions
			.Where(q => paperSetIds.Contains(q.PaperSetId))
			.ToListAsync(ct);
		var questionIds = questions.Select(q => q.QuestionId).ToList();

		var criteria = await _dbContext.QuestionCriteria
			.Where(c => questionIds.Contains(c.QuestionId))
			.ToListAsync(ct);

		var diagramIds = questions
			.Where(q => q.DiagramId.HasValue)
			.Select(q => q.DiagramId!.Value)
			.Distinct()
			.ToList();
		var diagrams = await _dbContext.Diagrams
			.Where(d => diagramIds.Contains(d.DiagramId))
			.ToListAsync(ct);
		var diagramElements = await _dbContext.DiagramElements
			.Where(e => diagramIds.Contains(e.DiagramId))
			.ToListAsync(ct);
		var elementIds = diagramElements.Select(e => e.ElementId).ToList();

		// Elements of paper sets that are not purged can reuse one of these as their template,
		// so the self-reference has to be cleared before the referenced elements are removed.
		var referringElements = await _dbContext.DiagramElements
			.Where(e => e.ElementReferenceId != null && elementIds.Contains(e.ElementReferenceId.Value))
			.ToListAsync(ct);

		// A diagram can be shared with a paper set outside the semester (the diagram library is
		// reused when paper sets are copied), so those questions lose the link instead of the row.
		var referringQuestions = await _dbContext.Questions
			.Where(q => q.DiagramId != null && diagramIds.Contains(q.DiagramId.Value))
			.ToListAsync(ct);

		var paperSetGradingSessionIds = paperSets
			.SelectMany(p => p.GradingSessions)
			.Select(g => g.GradingSessionId)
			.Distinct()
			.ToList();
		var gradingSessionIds = await _dbContext.GradingSessions
			.Where(g => sessionIds.Contains(g.ExaminationSessionId)
				|| paperSetGradingSessionIds.Contains(g.GradingSessionId))
			.Select(g => g.GradingSessionId)
			.ToListAsync(ct);

		// A submission belongs to the semester when it was uploaded into one of its sessions, when
		// it was assigned inside one of its grading sessions, or when its answers belong to one of
		// its paper sets (uploads made without an examination session). Every such submission is
		// removed whole - with its parsed answers, grading histories, item details and assignments -
		// instead of being left behind.
		var submissionIds = await _dbContext.StudentSubmissions
			.Where(s => (s.ExaminationSessionId != null && sessionIds.Contains(s.ExaminationSessionId.Value))
				|| s.ParsedAnswers.Any(answer => questionIds.Contains(answer.QuestionId))
				|| s.Assignments.Any(assignment => gradingSessionIds.Contains(assignment.GradingSessionId)))
			.Select(s => s.SubmissionId)
			.ToListAsync(ct);

		var histories = await _dbContext.SubmissionGradingHistories
			.Where(h => submissionIds.Contains(h.SubmissionId))
			.ToListAsync(ct);
		// An answer of a submission outside the semester can still point at a diagram element that
		// belongs to it, so parsed answers are also collected by element: those rows are kept, but
		// their link is cleared before the element is deleted.
		var parsedAnswers = await _dbContext.SubmissionParsedAnswers
			.Where(p => submissionIds.Contains(p.SubmissionId)
				|| questionIds.Contains(p.QuestionId)
				|| (p.ElementId != null && elementIds.Contains(p.ElementId.Value)))
			.ToListAsync(ct);

		// Only the answers created under the semester are removed; the others are kept and their
		// element link is cleared instead.
		var parsedAnswersToDelete = parsedAnswers
			.Where(p => submissionIds.Contains(p.SubmissionId) || questionIds.Contains(p.QuestionId))
			.ToList();

		var historyIds = histories.Select(h => h.HistoryId).ToList();
		var parsedAnswerIds = parsedAnswersToDelete.Select(p => p.ParsedAnswerId).ToList();
		var details = await _dbContext.SubmissionItemDetails
			.Where(d => historyIds.Contains(d.EvaluationId) || parsedAnswerIds.Contains(d.ParsedAnswerId))
			.ToListAsync(ct);

		var applications = await _dbContext.Applications
			.Where(a => submissionIds.Contains(a.SubmissionId))
			.ToListAsync(ct);

		var assignments = await _dbContext.Assignments
			.Where(a => submissionIds.Contains(a.SubmissionId) || gradingSessionIds.Contains(a.GradingSessionId))
			.ToListAsync(ct);

		var submissions = await _dbContext.StudentSubmissions
			.Where(s => submissionIds.Contains(s.SubmissionId))
			.ToListAsync(ct);

		var gradingSessions = await _dbContext.GradingSessions
			.Where(g => gradingSessionIds.Contains(g.GradingSessionId))
			.ToListAsync(ct);

		var roster = await _dbContext.StudentExaminationSessions
			.Where(x => sessionIds.Contains(x.ExaminationSessionId))
			.ToListAsync(ct);

		var sessions = await _dbContext.ExaminationSessions
			.Where(s => sessionIds.Contains(s.ExaminationSessionId))
			.ToListAsync(ct);

		var examinations = await _dbContext.Examinations
			.Where(e => examinationIds.Contains(e.ExaminationId))
			.ToListAsync(ct);

		var enrolments = await _dbContext.StudentSemesters
			.Where(x => x.SemesterId == id)
			.ToListAsync(ct);

		// Collect the files before the rows are removed; http(s) values are external links.
		var storagePaths = paperSets
			.SelectMany(p => new[] { p.FileQuestionDocs, p.FileAnswerRubric })
			.Concat(submissions.Select(s => s.FileSubmissions))
			.Concat(parsedAnswersToDelete.Select(p => p.ExtractedImageUrl))
			.Where(path => !string.IsNullOrWhiteSpace(path)
				&& !path!.StartsWith("http", StringComparison.OrdinalIgnoreCase))
			.Select(path => path!)
			.Distinct(StringComparer.Ordinal)
			.ToList();

		var result = new SemesterPurgeResultDto
		{
			SemesterId = semester.SemesterId,
			SemesterCode = semester.SemesterCode,
			Examinations = examinations.Count,
			ExaminationSessions = sessions.Count,
			PaperSetsDeleted = paperSets.Count,
			GradingSessions = gradingSessions.Count,
			Assignments = assignments.Count,
			Submissions = submissions.Count,
			ParsedAnswers = parsedAnswersToDelete.Count,
			GradingHistories = histories.Count,
			Applications = applications.Count,
			StudentSemesters = enrolments.Count
		};

		await using var transaction = await _dbContext.BeginTransactionAsync(ct);

		// Clear the many-to-many links before deleting the paper sets and their grading sessions.
		foreach (var paperSet in paperSets)
			foreach (var gradingSession in paperSet.GradingSessions.ToList())
				paperSet.GradingSessions.Remove(gradingSession);
		foreach (var parsedAnswer in parsedAnswers)
			if (parsedAnswer.ElementId.HasValue && elementIds.Contains(parsedAnswer.ElementId.Value))
				parsedAnswer.ElementId = null;
		foreach (var element in diagramElements)
			if (element.ElementReferenceId.HasValue && elementIds.Contains(element.ElementReferenceId.Value))
				element.ElementReferenceId = null;
		foreach (var element in referringElements)
			element.ElementReferenceId = null;
		foreach (var question in referringQuestions)
			question.DiagramId = null;

		await _unitOfWork.SaveChangesAsync(ct);

		// Children first, saved one level at a time: the delete order is explicit instead of
		// depending on how the provider sorts a single batch, so nothing can block on a key.
		_dbContext.SubmissionItemDetails.RemoveRange(details);
		_dbContext.SubmissionGradingHistories.RemoveRange(histories);
		_dbContext.SubmissionParsedAnswers.RemoveRange(parsedAnswersToDelete);
		_dbContext.Applications.RemoveRange(applications);
		_dbContext.Assignments.RemoveRange(assignments);
		await _unitOfWork.SaveChangesAsync(ct);

		_dbContext.StudentSubmissions.RemoveRange(submissions);
		_dbContext.GradingSessions.RemoveRange(gradingSessions);
		_dbContext.StudentExaminationSessions.RemoveRange(roster);
		_dbContext.ExaminationSessions.RemoveRange(sessions);
		_dbContext.QuestionCriteria.RemoveRange(criteria);
		_dbContext.DiagramElements.RemoveRange(diagramElements);
		_dbContext.Diagrams.RemoveRange(diagrams);
		await _unitOfWork.SaveChangesAsync(ct);

		_dbContext.Questions.RemoveRange(questions);
		_dbContext.PaperSets.RemoveRange(paperSets);
		_dbContext.Examinations.RemoveRange(examinations);
		_dbContext.StudentSemesters.RemoveRange(enrolments);
		_dbContext.Semesters.Remove(semester);
		await _unitOfWork.SaveChangesAsync(ct);
		if (transaction is not null)
			await transaction.CommitAsync(ct);

		// The rows are already gone; a storage failure must not undo the purge.
		foreach (var path in storagePaths)
		{
			try
			{
				await _storage.DeleteAsync(path, CancellationToken.None);
				result.StoredFilesDeleted++;
			}
			catch (Exception ex)
			{
				result.StoredFilesFailed++;
				result.StorageErrors.Add($"{path}: {ex.Message}");
			}
		}

		return Result<SemesterPurgeResultDto>.Success(result);
	}

	public async Task<Result<StudentSemesterImportResultDto>> AddStudentsAsync(Guid semesterId, IReadOnlyList<AddStudentToSemesterRequest> requests, CancellationToken ct = default, PagedRequest? paging = null)
	{
		var rows = (requests ?? [])
			.Select((request, index) => (Row: index + 1, Request: request))
			.ToList();

		return await EnrollAsync(semesterId, rows, ct, paging: paging);
	}

	public async Task<Result<StudentSemesterImportResultDto>> ImportStudentsFromExcelAsync(Guid semesterId, Stream fileStream, CancellationToken ct = default, PagedRequest? paging = null)
	{
		if (await _repository.GetByIdAsync(semesterId, ct) is null)
			return Result<StudentSemesterImportResultDto>.Failure("Semester not found.", "SEMESTER_NOT_FOUND");

		var parsed = ParseStudentWorkbook(fileStream);
		if (!parsed.IsSuccess)
			return Result<StudentSemesterImportResultDto>.Failure(parsed.Error!, parsed.ErrorCode);

		var result = new StudentSemesterImportResultDto { TotalRows = parsed.Data!.TotalRows };
		var importResult = await EnrollAsync(semesterId, parsed.Data.Rows, ct, result, paging: paging);
		if (!importResult.IsSuccess) return importResult;

		return Result<StudentSemesterImportResultDto>.Success(importResult.Data!);
	}

	// Dry run: the same parsing and row validation as the import, but nothing is written.
	public async Task<Result<StudentSemesterImportResultDto>> PreviewStudentsFromExcelAsync(Guid semesterId, Stream fileStream, CancellationToken ct = default, PagedRequest? paging = null)
	{
		if (await _repository.GetByIdAsync(semesterId, ct) is null)
			return Result<StudentSemesterImportResultDto>.Failure("Semester not found.", "SEMESTER_NOT_FOUND");

		var parsed = ParseStudentWorkbook(fileStream);
		if (!parsed.IsSuccess)
			return Result<StudentSemesterImportResultDto>.Failure(parsed.Error!, parsed.ErrorCode);

		var result = new StudentSemesterImportResultDto { TotalRows = parsed.Data!.TotalRows, IsPreview = true };
		var previewResult = await EnrollAsync(semesterId, parsed.Data.Rows, ct, result, preview: true, paging: paging);
		if (!previewResult.IsSuccess) return previewResult;

		return Result<StudentSemesterImportResultDto>.Success(previewResult.Data!);
	}

	// Reads and shapes the workbook; shared by the import and its preview.
	private static Result<(int TotalRows, List<(int Row, AddStudentToSemesterRequest Request)> Rows)> ParseStudentWorkbook(Stream fileStream)
	{
		try
		{
			using var workbook = new XLWorkbook(fileStream);
			var worksheet = workbook.Worksheets.FirstOrDefault();
			if (worksheet is null)
				return Result<(int TotalRows, List<(int Row, AddStudentToSemesterRequest Request)> Rows)>.Failure("Excel file has no worksheet.", "EXCEL_EMPTY");

			var headers = GetHeaderMap(worksheet);
			if (!headers.ContainsKey("studentCode") || !headers.ContainsKey("staffCode"))
				return Result<(int TotalRows, List<(int Row, AddStudentToSemesterRequest Request)> Rows)>.Failure(
					"Invalid Excel template. Download and use the semester import template with Student Code and Staff Code columns.",
					"INVALID_EXCEL_TEMPLATE");

			var lastRow = worksheet.LastRowUsed()?.RowNumber() ?? 1;
			var rows = new List<(int Row, AddStudentToSemesterRequest Request)>();
			for (var row = 2; row <= lastRow; row++)
			{
				var studentCode = worksheet.Cell(row, headers["studentCode"]).GetString().Trim();
				var staffCode = worksheet.Cell(row, headers["staffCode"]).GetString().Trim();

				if (string.IsNullOrWhiteSpace(studentCode) && string.IsNullOrWhiteSpace(staffCode)) continue;

				rows.Add((row, new AddStudentToSemesterRequest
				{
					StudentCode = studentCode,
					MonitorCode = staffCode
				}));
			}

			return Result<(int TotalRows, List<(int Row, AddStudentToSemesterRequest Request)> Rows)>.Success((Math.Max(0, lastRow - 1), rows));
		}
		catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
		{
			return Result<(int TotalRows, List<(int Row, AddStudentToSemesterRequest Request)> Rows)>.Failure("The uploaded file is not a valid Excel workbook.", "INVALID_EXCEL_FILE");
		}
	}

	private async Task<Result<StudentSemesterImportResultDto>> EnrollAsync(
		Guid semesterId,
		IReadOnlyList<(int Row, AddStudentToSemesterRequest Request)> rows,
		CancellationToken ct,
		StudentSemesterImportResultDto? result = null,
		bool preview = false,
		PagedRequest? paging = null)
	{
		if (await _repository.GetByIdAsync(semesterId, ct) is null)
			return Result<StudentSemesterImportResultDto>.Failure("Semester not found.", "SEMESTER_NOT_FOUND");
		if (rows is null || rows.Count == 0)
			return Result<StudentSemesterImportResultDto>.Failure("At least one student is required.", "INVALID_STUDENT_SEMESTER");

		result ??= new StudentSemesterImportResultDto { TotalRows = rows.Count };

		var errors = new List<StudentSemesterImportErrorDto>();
		var imported = new List<StudentSemesterDTO>();
		var seenStudentCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var (row, request) in rows)
		{
			var studentCode = request.StudentCode?.Trim() ?? string.Empty;
			var staffCode = request.MonitorCode?.Trim() ?? string.Empty;

			if (string.IsNullOrWhiteSpace(studentCode))
			{
				AddImportError(result, errors, row, studentCode, staffCode, "Student code is required.");
				continue;
			}

			if (string.IsNullOrWhiteSpace(staffCode))
			{
				AddImportError(result, errors, row, studentCode, staffCode, "Staff code (monitor) is required.");
				continue;
			}

			if (!seenStudentCodes.Add(studentCode))
			{
				AddImportError(result, errors, row, studentCode, staffCode, $"Student code '{studentCode}' appears more than once in the file.");
				continue;
			}

			await ResolveAndEnrollAsync(semesterId, studentCode, staffCode, row, result, errors, imported, ct, preview);
		}

		if (!preview)
			await _unitOfWork.SaveChangesAsync(ct);
		result.Errors = ToPage(errors, paging);
		result.ImportedStudents = ToPage(imported, paging);
		return Result<StudentSemesterImportResultDto>.Success(result);
	}

	// Existing records only: this links a student to the semester with a monitor, nothing is created.
	private async Task ResolveAndEnrollAsync(
		Guid semesterId, string studentCode, string staffCode, int row,
		StudentSemesterImportResultDto result, List<StudentSemesterImportErrorDto> errors,
		List<StudentSemesterDTO> imported, CancellationToken ct, bool preview)
	{
		var student = await _dbContext.Students.FirstOrDefaultAsync(s => s.StudentCode == studentCode && !s.IsDeleted, ct);
		if (student is null)
		{
			AddImportError(result, errors, row, studentCode, staffCode, $"Student code '{studentCode}' was not found.");
			return;
		}

		var monitor = await _dbContext.Staff.FirstOrDefaultAsync(s =>
			s.StaffCode == staffCode && s.Role == UserRole.Monitor && !s.IsDeleted, ct);
		if (monitor is null)
		{
			AddImportError(result, errors, row, studentCode, staffCode, $"Staff code '{staffCode}' was not found as a monitor.");
			return;
		}

		if (await _dbContext.StudentSemesters.AnyAsync(x => x.StudentId == student.Id && x.SemesterId == semesterId, ct))
		{
			AddImportError(result, errors, row, studentCode, staffCode, $"Student code '{studentCode}' is already assigned to this semester.");
			return;
		}

		// A preview reports the row as importable without touching the database.
		if (!preview)
			_dbContext.StudentSemesters.Add(new StudentSemester { StudentId = student.Id, SemesterId = semesterId, StaffId = monitor.Id });
		result.SuccessCount++;
		imported.Add(new StudentSemesterDTO
		{
			StudentId = student.Id,
			SemesterId = semesterId,
			StudentCode = student.StudentCode,
			FullName = student.FullName,
			LecturerName = monitor.FullName,
			LecturerCode = monitor.StaffCode
		});
	}

	private static PagedResult<T> ToPage<T>(IReadOnlyList<T> items, PagedRequest? paging)
	{
		var request = paging ?? new PagedRequest();
		return new PagedResult<T>
		{
			Items = items.Skip((request.Page - 1) * request.PageSize).Take(request.PageSize).ToList(),
			TotalCount = items.Count,
			Page = request.Page,
			PageSize = request.PageSize
		};
	}

	public byte[] GenerateStudentImportTemplate()
	{
		using var workbook = new XLWorkbook();
		var worksheet = workbook.Worksheets.Add("Students");

		var headers = new[] { "Student Code (*)", "Staff Code (*)" };
		for (var column = 0; column < headers.Length; column++) worksheet.Cell(1, column + 1).Value = headers[column];

		var headerRange = worksheet.Range(1, 1, 1, headers.Length);
		headerRange.Style.Font.Bold = true;
		headerRange.Style.Fill.BackgroundColor = XLColor.FromArgb(220, 230, 241);
		headerRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

		worksheet.Cell(2, 1).Value = "SE160001";
		worksheet.Cell(2, 2).Value = "MON001";

		worksheet.Columns().AdjustToContents();

		using var memoryStream = new MemoryStream();
		workbook.SaveAs(memoryStream);
		return memoryStream.ToArray();
	}

	private static Dictionary<string, int> GetHeaderMap(IXLWorksheet worksheet)
	{
		var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
		var lastColumn = worksheet.LastColumnUsed()?.ColumnNumber() ?? 0;
		for (var column = 1; column <= lastColumn; column++)
		{
			var header = worksheet.Cell(1, column).GetString().Trim().ToLowerInvariant();
			var normalized = header.Replace(" ", "_").Replace("(*)", "").Trim('_');
			if (normalized.Contains("student_code") || normalized.Contains("studentcode") || normalized.Contains("ma_sv") || normalized.Contains("mã_sv")) map.TryAdd("studentCode", column);
			else if (normalized.Contains("staff_code") || normalized.Contains("staffcode")
				|| normalized.Contains("monitor_code") || normalized.Contains("monitorcode")) map.TryAdd("staffCode", column);
		}
		return map;
	}

	private static void AddImportError(
		StudentSemesterImportResultDto result, List<StudentSemesterImportErrorDto> errors,
		int row, string? studentCode, string? staffCode, string reason)
	{
		result.FailureCount++;
		errors.Add(new StudentSemesterImportErrorDto { RowIndex = row, StudentCode = studentCode, StaffCode = staffCode, Reason = reason });
	}

	private Task<SemesterDetailDTO> ToDetailDtoAsync(Semester semester, CancellationToken ct)
	{
		return Task.FromResult(new SemesterDetailDTO
		{
			SemesterId = semester.SemesterId,
			SemesterCode = semester.SemesterCode,
			Name = semester.Name,
			StartDate = semester.StartDate,
			EndDate = semester.EndDate,
			CreatedDay = semester.CreatedDay,
			UpdatedDay = semester.UpdatedDay,
			Status = semester.Status,
			Examinations = [],
			PaperSets = []
		});
	}

	private static string? Validate(string code, string name, DateOnly startDate, DateOnly endDate)
	{
		if (string.IsNullOrWhiteSpace(code))
			return "Semester code is required.";
		if (!Regex.IsMatch(code.Trim(), "^(SP|SU|FA)\\d{2}$", RegexOptions.CultureInvariant))
			return "Semester code must use the format SP##, SU##, or FA##.";
		if (!int.TryParse(code[^2..], out var codeYear) || codeYear != startDate.Year % 100)
			return "Semester code year must match the semester start date year.";
		if (string.IsNullOrWhiteSpace(name))
			return "Semester name is required.";
		if (endDate < startDate)
			return "End date must be on or after start date.";
		return null;
	}

	private static SemesterDTO ToDto(Semester semester) => new()
	{
		SemesterId = semester.SemesterId,
		SemesterCode = semester.SemesterCode,
		Name = semester.Name,
		StartDate = semester.StartDate,
		EndDate = semester.EndDate,
		CreatedDay = semester.CreatedDay,
		UpdatedDay = semester.UpdatedDay,
		Status = semester.Status
	};
}
