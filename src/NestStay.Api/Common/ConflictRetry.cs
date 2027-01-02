namespace NestStay.Api.Common;

// Actions that are safe to run again when the database refuses their transaction.
public interface IRetryOnConflict;

[AttributeUsage(AttributeTargets.Method)]
public sealed class RetryOnConflictAttribute : Attribute, IRetryOnConflict;

// The workspace lock prevents conflicts between ordinary writes. What remains is rare: a deadlock, or a duplicate
// such as two sign-ups with one email. Nothing was saved, so the action runs again from the start with fresh
// services, and a real duplicate is then found by the service's own check, which explains it properly.
public static class ConflictRetry
{
    const int MaxAttempts = 4;

    public static void UseConflictRetry(this WebApplication app) => app.Use(async (context, next) =>
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<IRetryOnConflict>() == null) { await next(); return; }
        context.Request.EnableBuffering();
        var original = context.RequestServices;
        for (var attempt = 1; ; attempt++)
        {
            await using var scope = original.CreateAsyncScope();
            context.RequestServices = scope.ServiceProvider;
            try { await next(); return; }
            catch (Exception error) when (attempt < MaxAttempts && DatabaseErrors.IsConflict(error) && !context.Response.HasStarted)
            {
                context.Request.Body.Position = 0;
            }
            finally { context.RequestServices = original; }
            // Growing, uneven pauses so the same requests do not collide again.
            await Task.Delay(Random.Shared.Next(5, 20 * attempt * attempt), context.RequestAborted);
        }
    });
}
