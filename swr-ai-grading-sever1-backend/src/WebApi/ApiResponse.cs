using Application.Common;

namespace WebApi;

public sealed class ApiResponse<T>
{
    public string Status { get; init; } = string.Empty;
    public int Code { get; init; }
    public string? ErrorCode { get; init; }
    public string Message { get; init; } = string.Empty;
    public T? Data { get; init; }
    public object? Errors { get; init; }
    public string? TraceId { get; init; }
    public DateTime Timestamp { get; init; } = VietnamTime.Now;

    public static ApiResponse<T> Success(T? data, int code = 200, string message = "Thành công") => new()
    {
        Status = "success",
        Code = code,
        Message = message,
        Data = data
    };

    // A failure that still carries data, for a batch call that partly succeeded.
    public static ApiResponse<T> FailureWithData(
        T? data,
        int code,
        string message,
        string? errorCode = null,
        object? errors = null) => new()
    {
        Status = "fail",
        Code = code,
        ErrorCode = errorCode,
        Message = message,
        Errors = errors,
        Data = data
    };

    public static ApiResponse<T> Failure(
        int code,
        string message,
        string? errorCode = null,
        object? errors = null,
        string? traceId = null) => new()
    {
        Status = "fail",
        Code = code,
        ErrorCode = errorCode,
        Message = message,
        Errors = errors,
        TraceId = traceId,
        Data = default
    };
}

public static class ApiResponse
{
    public static ApiResponse<object?> Success(object? data, int code = 200, string message = "Thành công") =>
        ApiResponse<object?>.Success(data, code, message);

    public static ApiResponse<object?> FailureWithData(
        object? data,
        int code,
        string message,
        string? errorCode = null,
        object? errors = null) =>
        ApiResponse<object?>.FailureWithData(data, code, message, errorCode, errors);

    public static ApiResponse<object?> Failure(
        int code,
        string message,
        string? errorCode = null,
        object? errors = null,
        string? traceId = null) =>
        ApiResponse<object?>.Failure(code, message, errorCode, errors, traceId);
}
