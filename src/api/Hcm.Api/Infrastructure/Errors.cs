using Hcm.Application;
using Microsoft.AspNetCore.Diagnostics;

namespace Hcm.Api;

/// <summary>Turns every failure into { error, fields? } with the right status, and never leaks internals.</summary>
public sealed class ErrorHandler(ILogger<ErrorHandler> log) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken ct)
    {
        object body;
        (context.Response.StatusCode, body) = exception switch
        {
            RuleException { Fields: { } fields } r => (Status(r.Kind), new { error = r.Message, fields }),
            RuleException r => (Status(r.Kind), new { error = r.Message }),
            DuplicateException d => (StatusCodes.Status409Conflict, (object)new { error = d.Message }),
            BadHttpRequestException { StatusCode: StatusCodes.Status413PayloadTooLarge } => (413, new { error = "This file is too large." }),
            BadHttpRequestException b => (b.StatusCode, new { error = "Some of what was sent couldn’t be read. Check dates, numbers and required fields." }),
            _ => (StatusCodes.Status500InternalServerError, new { error = "Something went wrong on our side. Try again in a minute.", traceId = context.TraceIdentifier }),
        };
        if (context.Response.StatusCode == StatusCodes.Status500InternalServerError)
            log.LogError(exception, "Unhandled error in {Method} {Route} ({TraceId})", context.Request.Method,
                (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText, context.TraceIdentifier);
        await context.Response.WriteAsJsonAsync(body, ct);
        return true;
    }

    private static int Status(RuleKind kind) => kind switch
    {
        RuleKind.Invalid => StatusCodes.Status400BadRequest,
        RuleKind.Forbidden => StatusCodes.Status403Forbidden,
        RuleKind.NotFound => StatusCodes.Status404NotFound,
        _ => StatusCodes.Status409Conflict,
    };
}

public static class Reply
{
    public static IResult Error(int status, string message) => Results.Json(new { error = message }, statusCode: status);
    public static IResult CsvFile(string content, string name) =>
        // The byte order mark makes Excel read rupee signs and Indian names correctly.
        Results.File([.. System.Text.Encoding.UTF8.GetPreamble(), .. System.Text.Encoding.UTF8.GetBytes(content)], "text/csv", name);
    public static (int Page, int Size) Paging(int? page, int? pageSize) => (Math.Max(1, page ?? 1), Math.Clamp(pageSize ?? 50, 1, 200));
}
