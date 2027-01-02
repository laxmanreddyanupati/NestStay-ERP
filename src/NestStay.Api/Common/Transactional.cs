using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.EntityFrameworkCore;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Common;

// Filled in by services when the audit entry needs more than the route provides.
public sealed class AuditScope
{
    public int? EntityId { get; set; }
    public string Details { get; set; } = "";
}

// Runs the action in one transaction under the workspace lock and records who did what in the same commit.
[AttributeUsage(AttributeTargets.Method)]
public sealed class TransactionalAttribute(string action, string? entity = null) : Attribute, IFilterFactory, IRetryOnConflict
{
    public bool IsReusable => false;
    public IFilterMetadata CreateInstance(IServiceProvider services) => new Filter(action, entity,
        services.GetRequiredService<NestStayDbContext>(), services.GetRequiredService<ITenantContext>(), services.GetRequiredService<AuditScope>(), services.GetRequiredService<AfterCommit>());

    sealed class Filter(string action, string? entity, NestStayDbContext db, ITenantContext tenant, AuditScope audit, AfterCommit afterCommit) : IAsyncActionFilter
    {
        public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
        {
            await using (var transaction = await db.BeginExclusive(tenant.TenantId))
            {
                var result = await next();
                // Leaving without a commit rolls everything back.
                if (result.Exception != null && !result.ExceptionHandled) return;
                if (result.Result is IStatusCodeActionResult { StatusCode: >= 400 }) return;
                var route = context.RouteData.Values;
                db.AuditEntries.Add(new AuditEntry
                {
                    Action = action, UserId = tenant.UserId, Details = audit.Details,
                    Entity = entity ?? route["module"]?.ToString() ?? "",
                    EntityId = audit.EntityId ?? (int.TryParse(route["id"]?.ToString(), out var id) ? id : null)
                });
                await db.SaveChangesAsync();
                // A deadlock or duplicate reported here is retried by ConflictRetry.
                await transaction.CommitAsync();
            }
            // Release the workspace queue and database transaction before any provider callback.
            await afterCommit.Run();
        }
    }
}
