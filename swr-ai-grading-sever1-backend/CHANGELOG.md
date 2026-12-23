# Changelog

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
