using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using NestStay.Api.Common;
using NestStay.Api.Modules.Saas;
using NestStay.Domain;

namespace NestStay.Api.Modules.Identity;

[ApiController, Route("api/auth"), AlwaysOpen]
public sealed class AuthController(AccountService accounts, SessionService sessions, UserManager<AppUser> users, PlatformTeam team, BusinessAccount account, BrandingService branding) : ControllerBase
{
    async Task<AppUser> Current() => await users.GetUserAsync(User) ?? throw new ApiException(StatusCodes.Status401Unauthorized, "Sign in to continue.");

    [AllowAnonymous, EnableRateLimiting("sign-in"), HttpPost("login")]
    public async Task<IActionResult> Login(LoginRequest request)
    {
        try { return Ok(await accounts.Login(request, HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown")); }
        catch (MfaRequiredException error)
        {
            var problem = new ProblemDetails { Status = StatusCodes.Status401Unauthorized, Detail = error.Message };
            problem.Extensions["message"] = error.Message;
            problem.Extensions["mfaRequired"] = true;
            return Unauthorized(problem);
        }
    }

    [AllowAnonymous, EnableRateLimiting("sign-in"), HttpPost("refresh")]
    public async Task<IActionResult> Refresh(RefreshRequest request) => Ok(await sessions.Refresh(request.RefreshToken));

    [Authorize, AllowTemporaryPassword, HttpPost("logout")]
    public async Task<IActionResult> Logout(LogoutRequest request)
    {
        await sessions.EndCurrent((await Current()).Id, request.RefreshToken);
        return NoContent();
    }

    [Authorize, HttpPost("logout-others")]
    public async Task<IActionResult> LogoutOthers() => Ok(new { ended = await sessions.EndOthers((await Current()).Id) });

    [Authorize, AllowTemporaryPassword, HttpGet("me")]
    public async Task<IActionResult> Me(CancellationToken ct)
    {
        var user = await Current();
        return Ok(new { user.Id, user.Name, user.Email, user.Role, user.TenantId, user.MustChangePassword, user.TwoFactorEnabled, hasPassword = user.PasswordHash != null, phone = user.PhoneNumber, permissions = await team.Mine(user),
            // What the workspace may use and its name and colours, so that signing in does not need two more requests.
            account = Access.IsPlatform(user.Role) ? null : await account.State(ct), brand = Access.IsPlatform(user.Role) ? null : await branding.Public(ct) });
    }

    [Authorize, AllowTemporaryPassword, HttpPost("change-password")]
    public async Task<IActionResult> ChangePassword(PasswordChange input)
    {
        await accounts.ChangePassword(await Current(), input);
        return NoContent();
    }
}

[ApiController, Route("api/auth"), EnableRateLimiting("accounts")]
public sealed class AccountsController(AccountService accounts) : ControllerBase
{
    [AllowAnonymous, RetryOnConflict, HttpPost("signup")]
    public async Task<IActionResult> Signup(SignupRequest input) => await accounts.Signup(input) is { } result ? Accepted(result) : NoContent();

    [AllowAnonymous, HttpPost("signup/confirm")]
    public async Task<IActionResult> ConfirmSignup(SignupConfirmation input) { await accounts.ConfirmSignup(input.Token, input.Password); return Ok(new { message = "Workspace created. You can sign in now." }); }

    [AllowAnonymous, HttpPost("forgot-password")]
    public async Task<IActionResult> Forgot(EmailRequest input, CancellationToken cancellationToken) { await accounts.RequestReset(input.Email, cancellationToken); return Accepted(); }

    [AllowAnonymous, HttpPost("reset-password")]
    public async Task<IActionResult> Reset(ResetRequest input) => Ok(await accounts.Reset(input));

    [AllowAnonymous, HttpPost("resident-activation/request")]
    public async Task<IActionResult> RequestActivation(ActivationRequest input)
    {
        await accounts.RequestActivation(input.Email, input.Phone);
        return Accepted(new { message = "If the resident is eligible, the request has been submitted for owner review." });
    }

    [Authorize(Roles = Access.Owners), HttpGet("resident-activation/requests")]
    public Task<IActionResult> Requests([FromQuery] ListQuery query, CancellationToken cancellationToken) =>
        accounts.ActivationRequests(query).ToResult(query, "activation-requests", cancellationToken);

    [Authorize(Roles = Access.Owners), HttpPost("resident-activation/{id:int}/approve"), Transactional("Approve activation", "activation")]
    public async Task<IActionResult> Approve(int id, CancellationToken cancellationToken) => Ok(await accounts.ApproveActivation(id, cancellationToken));

    [Authorize(Roles = Access.Owners), HttpPost("resident-activation/{id:int}/reject"), Transactional("Reject activation", "activation")]
    public async Task<IActionResult> Reject(int id) { await accounts.RejectActivation(id); return NoContent(); }
}

[ApiController, Route("api/auth/mfa"), Authorize(Roles = Access.Staff + "," + Access.Platform), AlwaysOpen]
public sealed class MfaController(MfaService mfa, UserManager<AppUser> users) : ControllerBase
{
    async Task<AppUser> Current() => await users.GetUserAsync(User) ?? throw new ApiException(StatusCodes.Status401Unauthorized, "Sign in to continue.");

    [HttpPost("setup"), BeforeTwoStep] public async Task<IActionResult> Setup(MfaPassword input) => Ok(await mfa.Setup(await Current(), input.Password));
    [HttpPost("enable"), BeforeTwoStep] public async Task<IActionResult> Enable(MfaCode input) => Ok(await mfa.Enable(await Current(), input.Code));
    [HttpPost("recovery-codes")] public async Task<IActionResult> Regenerate(MfaPassword input) => Ok(await mfa.Regenerate(await Current(), input.Password));
    [HttpPost("disable")] public async Task<IActionResult> Disable(MfaPassword input) { await mfa.Disable(await Current(), input.Password); return NoContent(); }
}

[ApiController, Route("api/auth/otp"), AllowAnonymous, EnableRateLimiting("accounts")]
public sealed class OtpController(OtpService otp) : ControllerBase
{
    [HttpGet("status")] public IActionResult Status() => Ok(new { enabled = otp.Enabled });
    [HttpPost("request")] public async Task<IActionResult> Send(OtpRequest input, CancellationToken cancellationToken) => Accepted(await otp.Send(input.Phone, cancellationToken));
    [HttpPost("verify")] public async Task<IActionResult> Verify(OtpVerify input) => Ok(await otp.Verify(input.Phone, input.Code));
}

public sealed record LoginRequest([MaxLength(256)] string Email, [MaxLength(256)] string Password, [MaxLength(40)] string? Code = null);
public sealed record RefreshRequest([MaxLength(200)] string RefreshToken);
public sealed record LogoutRequest(string? RefreshToken);
public sealed record PasswordChange([MaxLength(256)] string CurrentPassword, [MaxLength(256)] string NewPassword);
public sealed record SignupRequest([Required, MaxLength(100)] string Name, [Required, MaxLength(100)] string Workspace,
    [Required, EmailAddress, MaxLength(256)] string Email, [Required, MaxLength(256)] string Password,
    [MaxLength(30)] string? Phone = null, [MaxLength(40)] string? Plan = null, [MaxLength(16)] string? Referral = null);
public sealed record SignupConfirmation([Required] string Token, [Required, MaxLength(256)] string Password);
public sealed record EmailRequest([Required, EmailAddress, MaxLength(256)] string Email);
public sealed record ActivationRequest([EmailAddress, MaxLength(256)] string? Email = null, [MaxLength(30)] string? Phone = null);
public sealed record ResetRequest(int Id, [Required] string Token, [Required, MaxLength(256)] string Password);
public sealed record MfaPassword([MaxLength(256)] string Password);
public sealed record MfaCode([MaxLength(20)] string Code);
public sealed record OtpRequest([MaxLength(30)] string Phone);
public sealed record OtpVerify([MaxLength(30)] string Phone, [MaxLength(10)] string Code);
