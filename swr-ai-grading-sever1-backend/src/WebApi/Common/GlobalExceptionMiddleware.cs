using System.Text.Json;
using Application.Common;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace WebApi.Common;

public sealed class GlobalExceptionMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<GlobalExceptionMiddleware> _logger;
    private readonly IHostEnvironment _env;

    public GlobalExceptionMiddleware(
        RequestDelegate next,
        ILogger<GlobalExceptionMiddleware> logger,
        IHostEnvironment env)
    {
        _next = next;
        _logger = logger;
        _env = env;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (Exception ex)
        {
            await HandleExceptionAsync(context, ex);
        }
    }

    private async Task HandleExceptionAsync(HttpContext context, Exception ex)
    {
        var traceId = context.TraceIdentifier;
        if (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "[{TraceId}] Ngoại lệ chưa xử lý: {Message}", traceId, ex.Message);
        }
        else
        {
            _logger.LogInformation("[{TraceId}] Yêu cầu bị hủy bỏ bởi client.", traceId);
        }

        int statusCode;
        string errorCode;
        string message;
        object? errors = null;

        switch (ex)
        {
            case NotFoundException notFoundEx:
                statusCode = StatusCodes.Status404NotFound;
                errorCode = "NOT_FOUND";
                message = notFoundEx.Message;
                break;

            case KeyNotFoundException keyNotFoundEx:
                statusCode = StatusCodes.Status404NotFound;
                errorCode = "NOT_FOUND";
                message = keyNotFoundEx.Message;
                break;

            case FileNotFoundException fileNotFoundEx:
                statusCode = StatusCodes.Status404NotFound;
                errorCode = "FILE_NOT_FOUND";
                message = fileNotFoundEx.Message;
                break;

            case OperationCanceledException:
                statusCode = 499; // Client Closed Request
                errorCode = "REQUEST_CANCELLED";
                message = "Yêu cầu đã bị hủy bỏ bởi client.";
                break;

            case ValidationException valEx:
                statusCode = StatusCodes.Status400BadRequest;
                errorCode = "VALIDATION_FAILED";
                message = valEx.Message;
                break;

            case FluentValidation.ValidationException fvEx:
                statusCode = StatusCodes.Status400BadRequest;
                errorCode = "VALIDATION_FAILED";
                message = "Dữ liệu gửi lên không hợp lệ.";
                errors = fvEx.Errors
                    .GroupBy(e => e.PropertyName)
                    .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).ToArray());
                break;

            case ForbiddenException forbiddenEx:
                statusCode = StatusCodes.Status403Forbidden;
                errorCode = "FORBIDDEN";
                message = forbiddenEx.Message;
                break;

            case UnauthorizedAccessException unauthEx:
                statusCode = StatusCodes.Status401Unauthorized;
                errorCode = "UNAUTHORIZED";
                message = unauthEx.Message;
                break;

            case DbUpdateConcurrencyException:
                statusCode = StatusCodes.Status409Conflict;
                errorCode = "CONCURRENCY_CONFLICT";
                message = "Dữ liệu vừa được thay đổi bởi thao tác khác. Vui lòng tải lại và thử lại.";
                break;

            case DbUpdateException dbUpdateEx:
                if (dbUpdateEx.InnerException is PostgresException pgEx)
                {
                    switch (pgEx.SqlState)
                    {
                        case "22001": // string data right truncation (value too long)
                            statusCode = StatusCodes.Status400BadRequest;
                            errorCode = "DATA_TOO_LONG";
                            var colName = !string.IsNullOrWhiteSpace(pgEx.ColumnName) ? pgEx.ColumnName : pgEx.ConstraintName;
                            var tableName = !string.IsNullOrWhiteSpace(pgEx.TableName) ? $"bảng '{pgEx.TableName}'" : "cơ sở dữ liệu";
                            message = !string.IsNullOrWhiteSpace(colName)
                                ? $"Trường '{colName}' trong {tableName} vượt quá độ dài tối đa cho phép: {pgEx.MessageText}"
                                : $"Dữ liệu nhập vào vượt quá độ dài tối đa cho phép trong {tableName}: {pgEx.MessageText}";
                            break;

                        case "23505": // unique_violation
                            statusCode = StatusCodes.Status409Conflict;
                            errorCode = "DUPLICATE_ENTRY";
                            var uniqTbl = !string.IsNullOrWhiteSpace(pgEx.TableName) ? $" trong bảng '{pgEx.TableName}'" : "";
                            var uniqConstraint = !string.IsNullOrWhiteSpace(pgEx.ConstraintName) ? $" (ràng buộc: {pgEx.ConstraintName})" : "";
                            message = $"Dữ liệu đã tồn tại{uniqTbl}{uniqConstraint} (vi phạm ràng buộc trùng lặp dữ liệu duy nhất).";
                            break;

                        case "23503": // foreign_key_violation
                            statusCode = StatusCodes.Status400BadRequest;
                            errorCode = "FOREIGN_KEY_VIOLATION";
                            var fkTbl = !string.IsNullOrWhiteSpace(pgEx.TableName) ? $" trong bảng '{pgEx.TableName}'" : "";
                            message = $"Dữ liệu liên kết (khóa ngoại){fkTbl} không tồn tại trong hệ thống.";
                            break;

                        default:
                            statusCode = StatusCodes.Status400BadRequest;
                            errorCode = "DATABASE_ERROR";
                            var tblInfo = !string.IsNullOrWhiteSpace(pgEx.TableName) ? $" trên bảng '{pgEx.TableName}'" : "";
                            message = $"Lỗi thao tác cơ sở dữ liệu ({pgEx.SqlState}){tblInfo}: {pgEx.MessageText}";
                            break;
                    }
                }
                else
                {
                    statusCode = StatusCodes.Status400BadRequest;
                    errorCode = "DATABASE_UPDATE_ERROR";
                    message = "Không thể cập nhật cơ sở dữ liệu do vi phạm ràng buộc dữ liệu.";
                }
                break;

            case InvalidDataException dataEx:
                statusCode = StatusCodes.Status400BadRequest;
                errorCode = "INVALID_DATA";
                message = dataEx.Message;
                break;

            case ArgumentException argEx:
                statusCode = StatusCodes.Status400BadRequest;
                errorCode = "BAD_REQUEST";
                message = argEx.Message;
                break;

            default:
                statusCode = StatusCodes.Status500InternalServerError;
                errorCode = "INTERNAL_SERVER_ERROR";
                message = "Đã xảy ra lỗi máy chủ nội bộ. Vui lòng cung cấp mã TraceId cho quản trị viên.";
                if (_env.IsDevelopment())
                {
                    errors = new
                    {
                        exception = ex.GetType().Name,
                        details = ex.Message,
                        stackTrace = ex.StackTrace
                    };
                }
                break;
        }

        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.StatusCode = statusCode;

        var response = ApiResponse.Failure(statusCode, message, errorCode, errors, traceId);
        var jsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = false
        };

        await context.Response.WriteAsync(JsonSerializer.Serialize(response, jsonOptions));
    }
}
