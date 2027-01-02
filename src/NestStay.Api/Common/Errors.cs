using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using NestStay.Infrastructure;

namespace NestStay.Api.Common;

// Services throw this for an expected refusal. The message is shown to the user.
public sealed class ApiException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
    public static ApiException Invalid(string message) => new(StatusCodes.Status400BadRequest, message);
    public static ApiException Forbidden(string message = "You do not have access to this.") => new(StatusCodes.Status403Forbidden, message);
    public static ApiException NotFound(string message = "Not found.") => new(StatusCodes.Status404NotFound, message);
    public static ApiException Conflict(string message) => new(StatusCodes.Status409Conflict, message);
    public static ApiException TooMany(string message) => new(StatusCodes.Status429TooManyRequests, message);
    public static ApiException Unavailable(string message) => new(StatusCodes.Status503ServiceUnavailable, message);
}

public static class DatabaseErrors
{
    public const string ConflictMessage = "Duplicate record or concurrent update. Refresh and retry.";

    // Unique violations, serialization failures and deadlocks: another request got there first.
    public static bool IsConflict(Exception error) => error is DbUpdateConcurrencyException
        || error.GetBaseException() is SqlException { Number: 2601 or 2627 or 1205 or 3960 } or Npgsql.PostgresException { SqlState: "23505" or "40001" or "40P01" };

    // The wait for a lock was given up. Trying again at once would only lengthen the queue.
    public static bool IsBusy(Exception error) => error is WorkspaceBusyException || error.GetBaseException() is SqlException { Number: 1222 or 51000 } or Npgsql.PostgresException { SqlState: "55P03" };
}

// Every error response is a problem document that also carries "message" and "correlationId".
public sealed class ErrorHandler(IProblemDetailsService problems, RecentErrors recent, ILogger<ErrorHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception error, CancellationToken cancellationToken)
    {
        var (status, detail) = error switch
        {
            ApiException known => (known.Status, known.Message),
            BadHttpRequestException bad => (bad.StatusCode, "The request could not be read."),
            _ when DatabaseErrors.IsConflict(error) => (StatusCodes.Status409Conflict, DatabaseErrors.ConflictMessage),
            _ when DatabaseErrors.IsBusy(error) => (StatusCodes.Status503ServiceUnavailable, new WorkspaceBusyException().Message),
            _ => (StatusCodes.Status500InternalServerError, "Unable to process request")
        };
        if (status >= 500 && error is not ApiException)
        {
            // The message can hold personal data or an address, so the log gets the route's pattern and the code's location instead.
            var cause = error.GetBaseException();
            var place = string.Join(" < ", new System.Diagnostics.StackTrace(cause).GetFrames().Take(8).Select(f => f.GetMethod()).Select(m => $"{m?.DeclaringType?.Name}.{m?.Name}"));
            var route = (context.Features.Get<IExceptionHandlerFeature>()?.Endpoint as RouteEndpoint)?.RoutePattern.RawText;
            recent.Add(new(DateTimeOffset.UtcNow, cause.GetType().Name, context.Request.Method, route ?? "", context.TraceIdentifier));
            logger.LogError("Unhandled {Failure} for request {CorrelationId} {Method} {Route} at {Place}", cause.GetType().Name, context.TraceIdentifier, context.Request.Method, route, place);
        }
        context.Response.StatusCode = status;
        return await problems.TryWriteAsync(new() { HttpContext = context, ProblemDetails = new ProblemDetails { Status = status, Detail = detail } });
    }

    public static void Customize(ProblemDetailsContext context)
    {
        var details = context.ProblemDetails;
        details.Extensions["message"] = details.Detail ?? details switch
        {
            HttpValidationProblemDetails v => string.Join(' ', v.Errors.SelectMany(e => e.Value)),
            { Status: 401 } => "Sign in to continue.",
            { Status: 403 } => "You do not have access to this.",
            { Status: 404 } => "Not found.",
            { Status: 429 } => "Too many requests. Wait a minute and try again.",
            _ => details.Title ?? "Request failed."
        };
        details.Extensions["correlationId"] = context.HttpContext.TraceIdentifier;
        details.Extensions.Remove("traceId");
    }
}
