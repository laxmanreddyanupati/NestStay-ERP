using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Common;

// Every action names one of these. The endpoint matrix test fails if a new action has no entry.
public static class Access
{
    // Platform accounts look after NestStay itself. They are in none of the lists below, so they cannot reach a hostel's pages.
    public const string Platform = "SuperAdmin,PlatformStaff";
    public static bool IsPlatform(string role) => role is "SuperAdmin" or "PlatformStaff";
    public const string Owners = "Owner";
    public const string Management = "Owner,Manager";
    public const string Finance = "Owner,Manager,Accountant";
    public const string FrontDesk = "Owner,Manager,Receptionist";
    public const string Staff = StaffPermissions.ManagementRoles;
    public const string Resident = "Resident";
    public const string ManagementAndResident = Management + "," + Resident;
    public const string OwnersAndResident = Owners + "," + Resident;
}

// Marks the few actions a staff member may use before replacing a temporary password.
[AttributeUsage(AttributeTargets.Method)]
public sealed class AllowTemporaryPasswordAttribute : Attribute;

public sealed class TemporaryPasswordFilter(NestStayDbContext db, ITenantContext tenant) : IAsyncAuthorizationFilter
{
    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        if (!StaffPermissions.IsStaff(tenant.Role) && !Access.IsPlatform(tenant.Role) && tenant.Role != Access.Resident || context.ActionDescriptor.EndpointMetadata.OfType<AllowTemporaryPasswordAttribute>().Any()) return;
        if (await db.Users.AnyAsync(u => u.Id == tenant.UserId && u.MustChangePassword, context.HttpContext.RequestAborted))
            throw ApiException.Forbidden("Change your temporary password before accessing the workspace.");
    }
}
