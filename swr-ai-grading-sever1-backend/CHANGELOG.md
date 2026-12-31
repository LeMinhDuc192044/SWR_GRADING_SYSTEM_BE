# Changelog

## 2026-12-31
- Submissions: `POST /api/submissions/upload` từ chối file khi mã sinh viên trong tên file/thư mục khác mã sinh viên trong nội dung bài làm (mã lỗi `STUDENT_CODE_MISMATCH`), ví dụ tên file `SE192044` nhưng trong bài ghi `SE191144`
- Submissions: `POST /api/submissions/upload` khi trích xuất câu trả lời chấp nhận thêm cách ghi `Q1`, `Q.1`, `Q 1`, `Question 1`, `Câu hỏi 1`, `C1` (trước đây chỉ nhận `Câu 1`, `Question 1`, `Q1`)

## 2026-12-30
- AI grading: kiểm tra bài nộp có câu hỏi trùng lặp hoặc nhiều câu hơn `total_questions` của paper set; câu vi phạm chỉ nhận 0 điểm (không phạt cả bài). Nếu failing rubric hiện hành có tiêu chí về lỗi này thì tiêu chí đó được ưu tiên, được đánh dấu `matched` và mã tiêu chí được ghi vào comment của câu vi phạm
- Reports: `GET /api/manager/reports/official-submissions` thêm `histories` vào mỗi dòng, liệt kê toàn bộ lịch sử chấm của bài nộp (mọi trạng thái) kèm `statusName`, `createdBy`, `createdById` và `details` (chi tiết điểm từng câu: `detailId`, `parsedAnswerId`, `questionId`, `questionTitle`, `maxScore`, `score`, `comment`); API vẫn chỉ trả bài nộp có ít nhất một lịch sử chấm `OFFICIAL`
- ExaminationSessions: `POST /api/examinations/{examinationId}/sessions/import` từ chối khi paper set đã có examination session (mã lỗi `PAPER_SET_HAS_SESSION`)
- PaperSets: `POST /api/paper-sets` và `POST /api/paper-sets/batch` chỉ cho phép upload khi kỳ thi có trạng thái `Draft` (mã lỗi `EXAMINATION_NOT_DRAFT`); `POST /api/paper-sets/{id}/files` vẫn yêu cầu kỳ thi `Ongoing` (mã lỗi `EXAMINATION_NOT_ONGOING`)

## 2026-12-28
- Grading: `POST /api/submissions/{submissionId}/grading/{historyId}/finalize` không còn đổi các lịch sử `OFFICIAL` cũ sang `DRAFT`; chỉ lịch sử được chốt chuyển sang `OFFICIAL`
- Reports: `GET /api/manager/reports/official-submissions` trả về tất cả lịch sử chấm có trạng thái `OFFICIAL`, không phân biệt `EvaluationType` (AI, Lecturer, ReGrade); mỗi dòng là một lịch sử OFFICIAL
- Applications: `PUT /api/applications/{id}/status` khi duyệt đơn (`APPROVED`) không còn đổi toàn bộ lịch sử chấm của bài nộp sang `DRAFT`; lịch sử giữ nguyên trạng thái, chỉ bài chấm chính thức được đổi loại sang `ReGrade`
- GradingSessions: `POST /api/sessions/{examinationSessionId}/grading-sessions` với `GradingSessionType = ReGrade` chỉ lấy các bài nộp có đơn phúc khảo ở trạng thái `APPROVED`

## 2026-12-24
- Submissions: `POST /api/submissions/upload` chỉ cho phép upload khi examination session có trạng thái `ENDED` (mã lỗi `EXAMINATION_SESSION_NOT_ENDED`)
- Submissions: `GET /api/submissions/{submissionId}/grading` chỉ trả về lịch sử chấm của monitor đang đăng nhập; Manager/Admin/Examiner xem được toàn bộ lịch sử chấm của bài nộp
- Examinations: `POST /api/examinations/{examinationId}/sessions/import` và `POST /api/examinations/{examinationId}/sessions/import/preview` trả về danh sách sinh viên thành công (`students`) và danh sách lỗi có `studentCode` (`errors`), hỗ trợ phân trang bằng query `page`, `pageSize`
- Examinations: `POST /api/examinations/{examinationId}/sessions/import` chỉ nhận sinh viên chưa có examination session trong cùng kỳ thi; sinh viên đã có sẽ bị bỏ qua và báo lỗi từng dòng
- Examinations: khi chọn paper set cho examination session thì PaperSetStatus được đổi thành `Used`; paper set đã dùng vẫn có thể được chọn lại cho session hoặc kỳ thi khác
- ExaminationSessions: `examinationCode` phải là duy nhất trên tất cả examination session khi tạo và cập nhật, so sánh không phân biệt hoa thường và bỏ khoảng trắng hai đầu (mã lỗi `EXAMINATION_CODE_DUPLICATE`)
- PaperSets: `POST /api/paper-sets` và `POST /api/paper-sets/{id}/files` chỉ cho phép upload khi kỳ thi của paper set có trạng thái `Ongoing` (mã lỗi `EXAMINATION_NOT_ONGOING`)
- Examinations: `POST /api/examinations` từ chối tạo kỳ thi có ngày bắt đầu hoặc ngày kết thúc ngoài khoảng ngày của học kỳ (mã lỗi `EXAMINATION_DATE_OUT_OF_SEMESTER`)
- Examinations: `PUT /api/examinations/{id}` từ chối cập nhật khi ngày bắt đầu không nhỏ hơn ngày kết thúc (mã lỗi `INVALID_EXAMINATION`)
- Examinations: `PUT /api/examinations/{id}` từ chối cập nhật khi ngày bắt đầu hoặc ngày kết thúc ngoài khoảng ngày của học kỳ (mã lỗi `EXAMINATION_DATE_OUT_OF_SEMESTER`)
- Semesters: `POST /api/semesters` từ chối tạo học kỳ có ngày bắt đầu trong quá khứ (mã lỗi `SEMESTER_START_DATE_IN_PAST`)
- Semesters: thêm API `GET /api/semesters/{id}/students` lấy danh sách sinh viên và monitor của học kỳ, có phân trang (`page`, `pageSize`) và tìm kiếm (`search`)
- Semesters: `POST /api/semesters/{id}/students/import-excel`, `POST /api/semesters/{id}/students/import-excel/preview` và `POST /api/semesters/{id}/students` trả về `importedStudents` và `errors` dạng phân trang (`page`, `pageSize`)
- Semesters: `POST /api/semesters/{id}/students/import-excel` và `.../import-excel/preview` trả về HTTP 400 (mã lỗi `IMPORT_COMPLETED_WITH_ERRORS`) kèm danh sách sinh viên thành công và danh sách lỗi có `studentCode`, `staffCode`, `reason` khi có ít nhất một dòng lỗi
- Examinations: `POST /api/examinations/{examinationId}/sessions/import` và `.../import/preview` trả về HTTP 400 (mã lỗi `IMPORT_COMPLETED_WITH_ERRORS`) kèm danh sách sinh viên thành công và danh sách lỗi có `studentCode`, `message` khi có ít nhất một dòng lỗi

## 2026-12-23
- FailingRubrics: thêm trường ExaminationId (entity + DTO), API `PUT /api/failing-rubrics/{id}/examination` để cập nhật examinationId
- FailingRubrics: thêm API `POST /api/failing-rubrics/preview` xem trước file upload, không ghi DB
- FailingRubrics: thêm API `GET /api/failing-rubrics/template` tải file Excel mẫu
- FailingRubrics: thêm API `PUT /api/failing-rubrics/criteria/{criteriaId}` cập nhật từng failing criteria (Code, Area, FailingDescription, Consequence)
- FailingRubrics: `GET /api/failing-rubrics` trả về đầy đủ danh sách `Criteria` của từng rubric và hỗ trợ phân trang bằng query `page`, `pageSize` (trả về `PagedResult`)

## Next
- Mã hóa CCCD trong DB (AES-256)
- Refresh token
- Test login với 3 seed accounts (chờ Supabase online)

## 2026-09-09
- Clean Architecture refactor: xóa cấu trúc cũ (1.Domain/2.Application/3.Infrastructure/4.WebAPI), xây mới Domain/Application/Infrastructure/WebApi (@ai)
- Thêm JWT Authentication: BCrypt password hashing, Bearer token, JwtTokenService (@ai)
- Thêm AuthSeeder: 3 seed accounts (Admin/Lecturer/Student) auto-create khi DB trống, cấu hình trong appsettings.json (@ai)
- Bind AuthOptions từ appsettings.json section "Auth" (@ai)
- Sync tất cả entities (User/Examination/Submission/Grading/Semester/ExamMaterial) với Supabase schema (@ai)
- Thêm FluentValidation, Swagger Bearer auth, CORS (@ai)
