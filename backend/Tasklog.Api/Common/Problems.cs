namespace Tasklog.Api.Common;

public static class Problems
{
    /// <summary>409 with a message the web shows as it is; <paramref name="reason"/> is for code.</summary>
    public static IResult Conflict(string message, string? reason = null) => Results.Problem(
        title: message,
        statusCode: StatusCodes.Status409Conflict,
        extensions: reason is null ? null : new Dictionary<string, object?> { ["reason"] = reason });
}
