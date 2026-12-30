using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using NestStay.Infrastructure;
using NestStay.Application;
using NestStay.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
namespace NestStay.Api;
public class Mutation(NestStayDbContext db, ITenantContext tenant) : IAsyncActionFilter
{
    static bool IsConflict(Exception error) => error is DbUpdateConcurrencyException ||
        error.GetBaseException() is SqlException { Number: 2601 or 2627 or 1205 }
            or Npgsql.PostgresException { SqlState: "23505" or "40001" or "40P01" };

    static ConflictObjectResult Conflict() => new("Duplicate record or concurrent update. Refresh and retry.");

    public async Task OnActionExecutionAsync(ActionExecutingContext c, ActionExecutionDelegate next)
    {
        var route = c.RouteData.Values;
        var method = c.HttpContext.Request.Method;
        if (method == "GET" || route["controller"]?.ToString() is not ("Operations" or "Crud" or "Floor"))
        {
            await next();
            return;
        }
        ActionExecutedContext? result = null;
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
            result = await next();
            if (result.Exception is Exception error)
            {
                if (IsConflict(error))
                {
                    result.ExceptionHandled = true;
                    result.Result = Conflict();
                }
                return;
            }
            if (result.Result is Microsoft.AspNetCore.Mvc.Infrastructure.IStatusCodeActionResult { StatusCode: >= 400 }
                or ForbidResult) return;
            var segments = c.HttpContext.Request.Path.Value!.Split('/');
            var module = route["module"]?.ToString() ?? segments[segments[2] == "admin" ? 3 : 2];
            var id = int.TryParse(route["id"]?.ToString(), out var i) ? i :
                ((result.Result as ObjectResult)?.Value as TenantEntity)?.Id;
            var action = method switch
            {
                "DELETE" => "Archive",
                "PUT" when route.ContainsKey("bed") => "Bed status",
                "PUT" => "Edit",
                "PATCH" => module == "records" || route.ContainsKey("module") ? "Status" : "Edit",
                _ => route["action"]?.ToString() switch
                {
                    "Transfer" => "Transfer", "Checkout" => "Checkout", "Generate" => "Generate",
                    "Collect" => "Collect", _ => "Create"
                }
            };
            var details = c.ActionArguments.Values.OfType<BedChange>().FirstOrDefault() is { } change
                ? $"Bed {route["bed"]}: {change.PreviousStatus} to {change.Status}"
                : c.ActionArguments.Values.OfType<RecordUpdate>().FirstOrDefault()?.Status ?? "";
            db.AuditEntries.Add(new AuditEntry
            {
                Action = action, Entity = module, EntityId = id, UserId = tenant.UserId, Details = details
            });
            await db.SaveChangesAsync();
            await tx.CommitAsync();
        }
        catch (Exception error) when (IsConflict(error))
        {
            // PostgreSQL can detect serialization conflicts at commit time.
            if (result == null) c.Result = Conflict();
            else result.Result = Conflict();
        }
    }
}
