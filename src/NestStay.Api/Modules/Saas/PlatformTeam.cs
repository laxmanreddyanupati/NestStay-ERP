using System.ComponentModel.DataAnnotations;
using System.Net.Mail;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Api.Modules.Identity;
using NestStay.Application;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Saas;

public sealed record TeamMember([Required, MaxLength(100)] string Name, [Required, EmailAddress, MaxLength(256)] string Email, [Required, MinLength(12), MaxLength(256)] string TemporaryPassword, [Required] string[] Permissions);
public sealed record TeamChange([Required] string[] Permissions, bool Enabled = true);
public sealed record LeadInput([Required, MaxLength(10)] string Kind, [Required, MaxLength(100)] string Name, [Required, EmailAddress, MaxLength(256)] string Email, [MaxLength(30)] string? Phone, [MaxLength(150)] string? Business, int? Beds, [Required, MaxLength(2000)] string Message, [MaxLength(200)] string? Website = null, int Seconds = 0);
public sealed record LeadChange([Required, MaxLength(16)] string Status, [MaxLength(500)] string? Note = null);

// The people who run the platform. Each has only the permissions they were given.
public sealed class PlatformTeam(NestStayDbContext db, ITenantContext tenant, UserManager<AppUser> users, SessionService sessions, AuditScope audit, Throttle throttle)
{
    static string Check(string[] permissions)
    {
        var all = PlatformPermissions.All.Select(p => p.Key).ToArray();
        if (permissions.Length == 0 || permissions.Except(all).Any()) throw ApiException.Invalid("Choose at least one permission from the list.");
        return string.Join(',', all.Where(permissions.Contains));
    }

    public async Task<string[]?> Mine(AppUser user) => user.Role switch
    {
        "SuperAdmin" => [.. PlatformPermissions.All.Select(p => p.Key)],
        "PlatformStaff" => (await db.PlatformMembers.Where(m => m.UserId == user.Id).Select(m => m.Permissions).SingleOrDefaultAsync() ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries),
        _ => null
    };

    public async Task<object> List(CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var people = await db.Users.AsNoTracking().Where(u => u.Role == "SuperAdmin" || u.Role == "PlatformStaff").OrderBy(u => u.Name).Select(u => new { u.Id, u.Name, u.Email, u.Role, enabled = u.LockoutEnd == null || u.LockoutEnd <= now, u.TwoFactorEnabled, Permissions = db.PlatformMembers.Where(m => m.UserId == u.Id).Select(m => m.Permissions).FirstOrDefault() }).ToListAsync(ct);
        return new { people = people.Select(p => new { p.Id, p.Name, p.Email, p.Role, p.enabled, p.TwoFactorEnabled, permissions = p.Role == "SuperAdmin" ? null : (p.Permissions ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries) }), permissions = PlatformPermissions.All };
    }

    // For choosing who a ticket is given to.
    public async Task<object> SupportPeople(CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        return await db.Users.AsNoTracking().Where(u => (u.LockoutEnd == null || u.LockoutEnd <= now) && (u.Role == "SuperAdmin" || u.Role == "PlatformStaff" && db.PlatformMembers.Any(m => m.UserId == u.Id && ("," + m.Permissions + ",").Contains(",support,")))).OrderBy(u => u.Name).Select(u => new { u.Id, u.Name }).ToListAsync(ct);
    }

    public async Task<object> Add(TeamMember input)
    {
        var permissions = Check(input.Permissions);
        var email = input.Email.Trim();
        var user = new AppUser { Name = input.Name.Trim(), Email = email, UserName = email, TenantId = tenant.TenantId, Role = "PlatformStaff", EmailConfirmed = true, MustChangePassword = true, TemporaryPasswordUntil = AccountService.TemporaryUntil() };
        AccountService.Check(await users.CreateAsync(user, input.TemporaryPassword));
        db.PlatformMembers.Add(new PlatformMember { UserId = user.Id, Permissions = permissions });
        await db.SaveChangesAsync();
        (audit.EntityId, audit.Details) = (user.Id, permissions);
        return new { user.Id };
    }

    public async Task Change(int id, TeamChange input)
    {
        var user = await users.Users.SingleOrDefaultAsync(u => u.Id == id && u.Role == "PlatformStaff" && u.TenantId == tenant.TenantId) ?? throw ApiException.NotFound("Team member not found.");
        var member = await db.PlatformMembers.SingleOrDefaultAsync(m => m.UserId == id);
        if (member == null) db.PlatformMembers.Add(member = new PlatformMember { UserId = id });
        member.Permissions = Check(input.Permissions);
        (user.LockoutEnabled, user.LockoutEnd) = (true, input.Enabled ? null : DateTimeOffset.MaxValue);
        AccountService.Check(await users.UpdateAsync(user), conflict: true);
        await sessions.EndAll(user);
        await db.SaveChangesAsync();
        audit.Details = input.Enabled ? member.Permissions : "Disabled";
    }

    // ---- People who wrote from the website ----

    public async Task<object> Enquire(LeadInput input, string address, CancellationToken ct)
    {
        var thanks = new { message = "Thank you. We will write to you soon." };
        // People never see this field, so only an automated form filler writes in it. It is told nothing.
        if (!string.IsNullOrEmpty(input.Website)) return thanks;
        if (input.Seconds < 2) throw ApiException.Invalid("Please check your details and send the form again.");
        if (input.Kind is not ("Demo" or "Contact") || string.IsNullOrWhiteSpace(input.Name) || string.IsNullOrWhiteSpace(input.Message) || input.Beds is < 0 or > 1_000_000 || !MailAddress.TryCreate(input.Email.Trim(), out _)) throw ApiException.Invalid("Enter your name, email address and message.");
        if (!string.IsNullOrWhiteSpace(input.Phone) && OtpService.Normalize(input.Phone) == null) throw ApiException.Invalid("Enter a 10 digit mobile number, or leave it empty.");
        if (!throttle.TryTake($"lead:{address}", 5, TimeSpan.FromHours(1))) throw ApiException.TooMany("You have written to us several times already. We will reply soon.");
        db.SalesLeads.Add(new SalesLead { Kind = input.Kind, Name = input.Name.Trim(), Email = input.Email.Trim(), Phone = input.Phone?.Trim() ?? "", Business = input.Business?.Trim() ?? "", Beds = input.Beds, Message = input.Message.Trim() });
        await db.SaveChangesAsync(ct);
        return thanks;
    }

    public IQueryable<SalesLead> Leads(ListQuery query)
    {
        var rows = db.SalesLeads.AsNoTracking();
        if (query.Status is { Length: > 0 } status) rows = rows.Where(l => l.Status == status);
        if (query.Term is { } term) rows = rows.Where(l => l.Name.ToLower().Contains(term) || l.Email.ToLower().Contains(term) || l.Business.ToLower().Contains(term));
        return rows.OrderByDescending(l => l.Id);
    }

    public async Task SaveLead(int id, LeadChange input, CancellationToken ct)
    {
        if (input.Status is not ("New" or "Contacted" or "Closed")) throw ApiException.Invalid("Choose a status.");
        var lead = await db.SalesLeads.SingleOrDefaultAsync(l => l.Id == id, ct) ?? throw ApiException.NotFound("Enquiry not found.");
        (lead.Status, lead.Note) = (input.Status, input.Note?.Trim() ?? lead.Note);
        audit.Details = input.Status;
        await db.SaveChangesAsync(ct);
    }
}
