using Microsoft.AspNetCore.Identity;
using NestStay.Api.Common;
using NestStay.Domain;

namespace NestStay.Api.Modules.Identity;

// Opt-in authenticator-app verification for owner and staff accounts.
public sealed class MfaService(UserManager<AppUser> users, SessionService sessions, Throttle throttle, ILogger<MfaService> logger)
{
    const int MaxFailures = 10;

    public async Task<object> Setup(AppUser user, string password)
    {
        await RequirePassword(user, password);
        if (user.TwoFactorEnabled) throw ApiException.Conflict("Turn off two-step verification before setting it up again.");
        await users.ResetAuthenticatorKeyAsync(user);
        var key = await users.GetAuthenticatorKeyAsync(user);
        return new { key, uri = $"otpauth://totp/NestStay:{Uri.EscapeDataString(user.Email!)}?secret={key}&issuer=NestStay&digits=6" };
    }

    public async Task<object> Enable(AppUser user, string code)
    {
        if (user.TwoFactorEnabled) throw ApiException.Conflict("Two-step verification is already on.");
        if (!await users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, code.Replace(" ", "")))
            throw ApiException.Invalid("That code is not valid. Check your device clock and try again.");
        AccountService.Check(await users.SetTwoFactorEnabledAsync(user, true));
        await sessions.EndOthers(user.Id);
        logger.LogInformation("User {UserId} turned on two-step verification", user.Id);
        return await RecoveryCodes(user);
    }

    public async Task<object> Regenerate(AppUser user, string password)
    {
        await RequirePassword(user, password);
        if (!user.TwoFactorEnabled) throw ApiException.Conflict("Two-step verification is off.");
        return await RecoveryCodes(user);
    }

    public async Task Disable(AppUser user, string password)
    {
        if (Access.IsPlatform(user.Role)) throw ApiException.Conflict("Platform accounts always use two-step verification.");
        await RequirePassword(user, password);
        await Clear(user);
    }

    // For someone who lost both their device and recovery codes. An administrator decides; every session ends.
    public async Task Reset(AppUser user)
    {
        await Clear(user);
        await sessions.EndAll(user);
    }

    async Task Clear(AppUser user)
    {
        AccountService.Check(await users.SetTwoFactorEnabledAsync(user, false));
        AccountService.Check(await users.ResetAuthenticatorKeyAsync(user));
        logger.LogInformation("Two-step verification removed for user {UserId}", user.Id);
    }

    async Task<object> RecoveryCodes(AppUser user) => new { recoveryCodes = await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 8) };

    async Task RequirePassword(AppUser user, string password)
    {
        var key = $"password-failures:{user.Id}";
        if (!throttle.TryTake(key, MaxFailures, TimeSpan.FromMinutes(15)))
            throw new ApiException(StatusCodes.Status429TooManyRequests, "Too many failed attempts. Try again in 15 minutes.");
        if (!await users.CheckPasswordAsync(user, password)) throw ApiException.Invalid("Current password is incorrect.");
    }
}
