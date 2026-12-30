using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using System.Text.Json;
using System.Security.Cryptography;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api;

[ApiController, Route("api/auth"), EnableRateLimiting("accounts")]
public sealed class AccountsController(UserManager<AppUser> users, NestStayDbContext db,
    IHttpClientFactory clients, IConfiguration config, IMemoryCache cache,
    ILogger<AccountsController> logger) : ControllerBase
{
    [HttpPost("resident-activation/request")]
    public async Task<IActionResult> RequestResidentActivation(ResidentActivationRequest input)
    {
        // Always return the same response so unauthenticated callers cannot discover registered emails.
        var email = input.Email.Trim().ToLowerInvariant();
        var resident = await db.Residents.IgnoreQueryFilters().SingleOrDefaultAsync(x => x.Email != null && x.Email.ToLower() == email && x.Status == "Active");
        if (resident is not null && !await db.Users.AnyAsync(u => u.TenantId == resident.TenantId && u.ResidentId == resident.Id))
        {
            var pending = await db.Records.IgnoreQueryFilters().AnyAsync(x => x.TenantId == resident.TenantId && x.Module == "activation" && x.ResidentId == resident.Id && x.Status == "Requested");
            if (!pending)
            {
                db.Records.Add(new OperationalRecord { TenantId = resident.TenantId, ResidentId = resident.Id, Module = "activation", Status = "Requested", RecordDate = DateOnly.FromDateTime(DateTime.UtcNow), DataJson = JsonSerializer.Serialize(new { email }) });
                await db.SaveChangesAsync();
            }
        }
        return Accepted(new { message = "If the resident is eligible, the request has been submitted for owner review." });
    }

    [Authorize(Roles = "Owner,Manager,SuperAdmin")]
    [HttpGet("resident-activation/requests")]
    public async Task<IActionResult> ActivationRequests() => Ok(await (from record in db.Records join resident in db.Residents on record.ResidentId equals resident.Id where record.Module == "activation" && record.Status == "Requested" select new { record.Id, record.ResidentId, resident = resident.Name, resident.Email, record.RecordDate, record.Status }).ToListAsync());

    [Authorize(Roles = "Owner,Manager,SuperAdmin")]
    [HttpPost("resident-activation/{id:int}/approve")]
    public async Task<IActionResult> ApproveActivation(int id)
    {
        var request = await db.Records.SingleOrDefaultAsync(x => x.Id == id && x.Module == "activation" && x.Status == "Requested");
        var resident = request?.ResidentId is int residentId ? await db.Residents.SingleOrDefaultAsync(x => x.Id == residentId) : null;
        if (request is null || resident is null || string.IsNullOrWhiteSpace(resident.Email)) return NotFound();
        var user = await users.FindByEmailAsync(resident.Email);
        if (user is null)
        {
            user = new AppUser { Name = resident.Name, Email = resident.Email, UserName = resident.Email, TenantId = resident.TenantId, ResidentId = resident.Id, Role = "Resident", EmailConfirmed = true, MustChangePassword = true };
            var created = await users.CreateAsync(user, Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)) + "Aa1!");
            if (!created.Succeeded) return Conflict(string.Join(" ", created.Errors.Select(e => e.Description)));
        }
        var token = await users.GeneratePasswordResetTokenAsync(user);
        request.Status = "Approved";
        request.DataJson = JsonSerializer.Serialize(new { email = resident.Email, userId = user.Id, approvedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        return Ok(new { userId = user.Id, email = user.Email, activationToken = token, expiresInMinutes = 30 });
    }

    [Authorize(Roles = "Owner,Manager,SuperAdmin")]
    [HttpPost("resident-activation/{id:int}/reject")]
    public async Task<IActionResult> RejectActivation(int id)
    {
        var request = await db.Records.SingleOrDefaultAsync(x => x.Id == id && x.Module == "activation" && x.Status == "Requested");
        if (request is null) return NotFound();
        request.Status = "Rejected";
        await db.SaveChangesAsync();
        return NoContent();
    }
    [HttpPost("signup")]
    public async Task<IActionResult> Signup(SignupRequest input)
    {
        var email = input.Email.Trim();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var tenant = new Tenant { Name = input.Workspace.Trim(), Slug = Guid.NewGuid().ToString("N") };
        db.Tenants.Add(tenant);
        await db.SaveChangesAsync();
        var owner = new AppUser
        {
            Name = input.Name.Trim(), Email = email, UserName = email,
            TenantId = tenant.Id, Role = "Owner"
        };
        try
        {
            var created = await users.CreateAsync(owner, input.Password);
            if (!created.Succeeded)
                return BadRequest(string.Join(" ", created.Errors.Select(e => e.Description)));
            await transaction.CommitAsync();
            return NoContent();
        }
        catch (DbUpdateException e) when (e.InnerException is Npgsql.PostgresException { SqlState: "23505" }
            or Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 })
        {
            return Conflict("This email is already registered. Sign in or reset your password.");
        }
    }

    [HttpPost("forgot-password")]
    public async Task<IActionResult> Forgot(EmailRequest input)
    {
        var key = config["Mail:ApiKey"];
        var sender = config["Mail:From"];
        var origin = config["Cors:AllowedOrigin"]?.Split(';')[0].TrimEnd('/');
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(sender) || string.IsNullOrEmpty(origin))
            return StatusCode(503, "Email recovery is unavailable. Contact your NestStay administrator.");

        var user = await users.FindByEmailAsync(input.Email.Trim());
        if (user == null || user.LockoutEnd > DateTimeOffset.UtcNow || cache.TryGetValue(user.Id, out _))
            return Accepted();
        cache.Set(user.Id, true, TimeSpan.FromMinutes(1));
        var token = await users.GeneratePasswordResetTokenAsync(user);
        var link = $"{origin}/#reset={Uri.EscapeDataString(token)}&id={user.Id}";
        using var message = new HttpRequestMessage(HttpMethod.Post, "https://api.resend.com/emails");
        message.Headers.Authorization = new("Bearer", key);
        message.Content = JsonContent.Create(new
        {
            from = sender, to = new[] { user.Email }, subject = "Reset your NestStay password",
            text = $"Use this link within 30 minutes to choose a new NestStay password:\n\n{link}\n\nIf you didn't request this, you can ignore this email."
        });
        try
        {
            using var response = await clients.CreateClient("mail").SendAsync(message);
            if (!response.IsSuccessStatusCode)
                logger.LogError("Reset email delivery failed with status {Status}", response.StatusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogError("Reset email service unavailable");
        }
        return Accepted();
    }

    [HttpPost("reset-password")]
    public async Task<IActionResult> Reset(ResetRequest input)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        var user = await users.FindByIdAsync(input.Id.ToString());
        const string invalid = "This link is invalid or expired. Request a new one.";
        if (user == null || user.LockoutEnd > DateTimeOffset.UtcNow) return BadRequest(invalid);
        user.MustChangePassword = false;
        user.EmailConfirmed = true;
        var result = await users.ResetPasswordAsync(user, input.Token, input.Password);
        if (!result.Succeeded)
            return BadRequest(result.Errors.Any(e => e.Code == "InvalidToken")
                ? invalid : string.Join(" ", result.Errors.Select(e => e.Description)));
        var version = await users.SetAuthenticationTokenAsync(user, "NestStay", "SessionVersion", Guid.NewGuid().ToString("N"));
        if (!version.Succeeded) return Conflict(invalid);
        await db.RefreshTokens.Where(t => t.UserId == user.Id && t.RevokedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(t => t.RevokedAt, DateTimeOffset.UtcNow));
        await transaction.CommitAsync();
        return Ok(new { user.Email, user.Role });
    }
}

public record SignupRequest([Required, MaxLength(100)] string Name, [Required, MaxLength(100)] string Workspace,
    [Required, EmailAddress, MaxLength(256)] string Email, [Required, MaxLength(256)] string Password);
public record EmailRequest([Required, EmailAddress, MaxLength(256)] string Email);
public record ResetRequest(int Id, [Required] string Token, [Required, MaxLength(256)] string Password);
public record ResidentActivationRequest([Required, EmailAddress, MaxLength(256)] string Email);
