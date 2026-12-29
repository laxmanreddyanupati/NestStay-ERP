using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using NestStay.Infrastructure;
using NestStay.Application;
using NestStay.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
namespace NestStay.Api;
public class Mutation(NestStayDbContext db, ITenantContext tenant):IAsyncActionFilter {
 public async Task OnActionExecutionAsync(ActionExecutingContext c,ActionExecutionDelegate next){
 var route=c.RouteData.Values;
 var method=c.HttpContext.Request.Method;
 if(method=="GET" || route["controller"]?.ToString() is not ("Operations" or "Crud")){await next();return;}
 await using var tx=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
 var result=await next();
 if(result.Exception is Exception error){
 if(error.GetBaseException() is SqlException {Number:2601 or 2627 or 1205}){
 result.ExceptionHandled=true;result.Result=new ConflictObjectResult("Duplicate record or concurrent update. Refresh and retry.");}
 return;
 }
 if(result.Result is Microsoft.AspNetCore.Mvc.Infrastructure.IStatusCodeActionResult {StatusCode:>=400})return;
 var segments=c.HttpContext.Request.Path.Value!.Split('/');
 var module=route["module"]?.ToString()??segments[segments[2]=="admin"?3:2];
 var id=int.TryParse(route["id"]?.ToString(),out var i)?i:((result.Result as ObjectResult)?.Value as TenantEntity)?.Id;
 var action=method switch {"DELETE"=>"Archive","PUT"=>"Edit","PATCH"=>module=="records"||route.ContainsKey("module")?"Status":"Edit",_=>route["action"]?.ToString() switch {"Transfer"=>"Transfer","Checkout"=>"Checkout","Generate"=>"Generate","Collect"=>"Collect",_=>"Create"}};
 db.AuditEntries.Add(new AuditEntry{Action=action,Entity=module,EntityId=id,UserId=tenant.UserId,Details=c.ActionArguments.Values.OfType<RecordUpdate>().FirstOrDefault()?.Status??""});
 await db.SaveChangesAsync();await tx.CommitAsync();
 }
}
