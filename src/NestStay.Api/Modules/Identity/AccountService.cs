using System.Security.Cryptography;
using System.Text.Json;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using NestStay.Api.Common;
using NestStay.Api.Modules.Saas;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Identity;

public sealed class AccountService(UserManager<AppUser> users, NestStayDbContext db, SessionService sessions, IMailSender mail,
    IConfiguration config, IMemoryCache cache, Throttle throttle, IEnumerable<IPasswordHasher<AppUser>> passwordHashers, AfterCommit afterCommit, AuditScope audit, MobileAccounts mobiles, ILogger<AccountService> logger)
{
    const int MaxFailures = 10;
    // One address trying many accounts, and one account tried from many addresses. The second is only reported, because
    // closing the account would let a stranger keep its owner out.
    const int MaxAddressFailures = 100, NotableAccountFailures = 30;
    public static DateTimeOffset TemporaryUntil() => DateTimeOffset.UtcNow.AddDays(14);
    // Checked when there is no such account, so that the answer takes as long as for a real one.
    static string? placeholder;
    const string BadLink = "This link is invalid or expired. Request a new one.";

    public async Task<SessionTokens> Login(LoginRequest request, string address)
    {
        // A throttle, not an account lockout: a stranger's bad guesses must not end the owner's live sessions.
        var throttleKey = $"login-failures:{address}:{request.Email.Trim().ToUpperInvariant()}";
        var addressKey = $"login-address:{address}";
        if (!throttle.TryTake(throttleKey, MaxFailures, TimeSpan.FromMinutes(15)) || !throttle.TryTake(addressKey, MaxAddressFailures, TimeSpan.FromMinutes(15)))
            throw new ApiException(StatusCodes.Status429TooManyRequests, "Too many failed attempts. Try again in 15 minutes.");

        var user = await users.FindByEmailAsync(request.Email.Trim());
        var hasher = passwordHashers.Last();
        var verificationUser = user ?? new AppUser();
        var passwordHash = user?.PasswordHash ?? (placeholder ??= hasher.HashPassword(new AppUser(), "NestStay-unavailable-placeholder"));
        var passwordValid = false;
        foreach (var candidate in passwordHashers)
            passwordValid |= candidate.VerifyHashedPassword(verificationUser, passwordHash, request.Password) != PasswordVerificationResult.Failed;
        // Without a password the check above compared against the placeholder, which must never count as a match.
        if (user?.PasswordHash is null || user.LockoutEnd > DateTimeOffset.UtcNow || !passwordValid)
        {
            if (user != null && !throttle.TryTake($"login-account:{user.Id}", NotableAccountFailures, TimeSpan.FromMinutes(15))) logger.LogWarning("Many failed sign-ins for user {UserId}", user.Id);
            throw new ApiException(StatusCodes.Status401Unauthorized, "Invalid credentials");
        }
        // Only wrong passwords count against the address, which a whole building may share.
        throttle.GiveBack(addressKey);
        // Without email there would be no way to get another password, so then it keeps working.
        if (user.MustChangePassword && user.TemporaryPasswordUntil < DateTimeOffset.UtcNow && mail.Configured)
            throw new ApiException(StatusCodes.Status401Unauthorized, "This temporary password has expired. Choose \"Forgot password\" to set your own.");
        if (!await sessions.ResidentMaySignIn(user)) throw new ApiException(StatusCodes.Status401Unauthorized, "Resident access is inactive");
        if (user.TwoFactorEnabled)
        {
            var mfaKey = $"mfa-failures:{user.Id}";
            if (!throttle.TryTake(mfaKey, MaxFailures, TimeSpan.FromMinutes(15)))
                throw new ApiException(StatusCodes.Status429TooManyRequests, "Too many failed attempts. Try again in 15 minutes.");
            if (string.IsNullOrWhiteSpace(request.Code)) throw new MfaRequiredException("Enter the code from your authenticator app.");
            var valid = await users.VerifyTwoFactorTokenAsync(user, users.Options.Tokens.AuthenticatorTokenProvider, request.Code.Replace(" ", ""))
                || (await users.RedeemTwoFactorRecoveryCodeAsync(user, request.Code.Trim())).Succeeded;
            if (!valid) throw new MfaRequiredException("That code is not valid.");
            throttle.Clear(mfaKey);
        }
        throttle.Clear(throttleKey);
        logger.LogInformation("User {UserId} signed in", user.Id);
        return await sessions.Issue(user);
    }

    public async Task ChangePassword(AppUser user, PasswordChange input)
    {
        if (input.NewPassword == input.CurrentPassword || input.NewPassword.Length < 12) throw ApiException.Invalid("Password must contain at least 12 characters and differ from the current one.");
        const int maxFailures = 10;
        var throttleKey = $"password-failures:{user.Id}";
        if (!throttle.TryTake(throttleKey, maxFailures, TimeSpan.FromMinutes(15)))
            throw new ApiException(StatusCodes.Status429TooManyRequests, "Too many failed attempts. Try again in 15 minutes.");
        var result = await users.ChangePasswordAsync(user, input.CurrentPassword, input.NewPassword);
        if (!result.Succeeded) throw ApiException.Invalid(string.Join(" ", result.Errors.Select(e => e.Description)));
        (user.MustChangePassword, user.TemporaryPasswordUntil) = (false, null);
        Check(await users.UpdateAsync(user));
        await sessions.EndOthers(user.Id);
        logger.LogInformation("User {UserId} changed their password", user.Id);
    }

    public async Task<object?> Signup(SignupRequest input)
    {
        var (email, phone) = (input.Email.Trim(), input.Phone?.Trim() ?? "");
        if (phone != "" && OtpService.Normalize(phone) == null) throw ApiException.Invalid("Enter a 10 digit mobile number, or leave it empty.");
        if (mail.Configured)
        {
            // Validate before creating a challenge, but do not create a tenant or account until
            // the owner proves control of the inbox.
            foreach (var validator in users.PasswordValidators)
            {
                var validation = await validator.ValidateAsync(users, new AppUser { Email = email, UserName = email }, input.Password);
                if (!validation.Succeeded) Check(validation);
            }
            if (await users.FindByEmailAsync(email) != null)
            {
                _ = Task.Run(async () =>
                {
                    try { await mail.Send(email, "NestStay sign-up request", "This email already has a NestStay account. A sign-up was requested for it; if you did not request it, you can ignore this message.", CancellationToken.None); }
                    catch (Exception error) { logger.LogWarning(error, "Existing-account sign-up notice failed"); }
                });
                return new { message = "Check your inbox to confirm your NestStay workspace." };
            }
            var rawToken = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
            var challenge = new SignupChallenge
            {
                Email = email.ToLowerInvariant(), Name = input.Name.Trim(), Workspace = input.Workspace.Trim(),
                PasswordHash = passwordHashers.Last().HashPassword(new AppUser { Email = email }, input.Password), TokenHash = TokenHash(rawToken),
                ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(30), Phone = phone, PlanKey = input.Plan?.Trim() ?? "", ReferralCode = input.Referral?.Trim() ?? ""
            };
            db.SignupChallenges.Add(challenge);
            await db.SaveChangesAsync();
            var link = AppLinks.SignupLink(config, rawToken);
            _ = Task.Run(async () =>
            {
                try { await mail.Send(email, "Open your NestStay workspace", $"Confirm your NestStay workspace from this link within 30 minutes:\n\n{link}", CancellationToken.None); }
                catch (Exception error) { logger.LogWarning(error, "Sign-up email failed"); }
            });
            return new { message = "Check your inbox to confirm your NestStay workspace." };
        }
        await using var transaction = await db.Database.BeginTransactionAsync();
        var tenant = new Tenant { Name = input.Workspace.Trim(), Slug = Guid.NewGuid().ToString("N") };
        db.Tenants.Add(tenant);
        await db.SaveAcrossWorkspaces();
        // Two sign-ups with one email at the same moment: the second retries and is then told the email is taken.
        Check(await users.CreateAsync(new AppUser { Name = input.Name.Trim(), Email = email, UserName = email, TenantId = tenant.Id, Role = "Owner" }, input.Password));
        await NewBusiness.Open(db, tenant, input.Name.Trim(), email, phone, input.Plan?.Trim() ?? "", input.Referral?.Trim() ?? "", verified: false);
        await transaction.CommitAsync();
        logger.LogInformation("Workspace {TenantId} created", tenant.Id);
        return null;
    }

    public async Task ConfirmSignup(string rawToken, string password)
    {
        if (string.IsNullOrWhiteSpace(rawToken)) throw ApiException.Invalid("This sign-up link is invalid or expired.");
        var challenge = await db.SignupChallenges.SingleOrDefaultAsync(x => x.TokenHash == TokenHash(rawToken));
        if (challenge == null || challenge.ExpiresAt <= DateTimeOffset.UtcNow) throw ApiException.Invalid("This sign-up link is invalid or expired.");
        if (passwordHashers.Last().VerifyHashedPassword(new AppUser { Email = challenge.Email }, challenge.PasswordHash, password) == PasswordVerificationResult.Failed)
            throw ApiException.Invalid("Use the password selected when the sign-up request was created.");
        foreach (var validator in users.PasswordValidators)
        {
            var validation = await validator.ValidateAsync(users, new AppUser { Email = challenge.Email, UserName = challenge.Email }, password);
            if (!validation.Succeeded) Check(validation);
        }
        await using var transaction = await db.Database.BeginTransactionAsync();
        var consumed = await db.SignupChallenges.Where(x => x.Id == challenge.Id && x.ConsumedAt == null && x.ExpiresAt > DateTimeOffset.UtcNow)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.ConsumedAt, DateTimeOffset.UtcNow));
        if (consumed != 1) throw ApiException.Conflict("This sign-up link has already been used.");
        if (await users.FindByEmailAsync(challenge.Email) != null) throw ApiException.Conflict("This email address already has an account.");
        var tenant = new Tenant { Name = challenge.Workspace, Slug = Guid.NewGuid().ToString("N") };
        db.Tenants.Add(tenant);
        await db.SaveAcrossWorkspaces();
        var owner = new AppUser { Name = challenge.Name, Email = challenge.Email, UserName = challenge.Email, TenantId = tenant.Id, Role = "Owner", EmailConfirmed = true, PasswordHash = challenge.PasswordHash };
        Check(await users.CreateAsync(owner), conflict: true);
        await NewBusiness.Open(db, tenant, challenge.Name, challenge.Email, challenge.Phone, challenge.PlanKey, challenge.ReferralCode, verified: true);
        await transaction.CommitAsync();
        logger.LogInformation("Workspace {TenantId} created after inbox confirmation", tenant.Id);
    }

    static string TokenHash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    public async Task RequestReset(string address, CancellationToken cancellationToken)
    {
        if (!mail.Configured) throw ApiException.Unavailable("Email recovery is unavailable. Contact your NestStay administrator.");
        var user = await users.FindByEmailAsync(address.Trim());
        if (user == null || user.LockoutEnd > DateTimeOffset.UtcNow || cache.TryGetValue($"reset:{user.Id}", out _)) return;
        cache.Set($"reset:{user.Id}", true, TimeSpan.FromMinutes(1));
        var link = AppLinks.PasswordLink(config, user.Id, await users.GeneratePasswordResetTokenAsync(user));
        _ = Task.Run(async () =>
        {
            try { await mail.Send(user.Email!, "Reset your NestStay password",
                $"Use this link within 30 minutes to choose a new NestStay password:\n\n{link}\n\nIf you didn't request this, you can ignore this email.", CancellationToken.None); }
            catch (Exception error) { logger.LogWarning(error, "Password reset email failed"); }
        });
    }

    public async Task<object> Reset(ResetRequest input)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        var user = await users.FindByIdAsync(input.Id.ToString());
        if (user == null || user.LockoutEnd > DateTimeOffset.UtcNow) throw ApiException.Invalid(BadLink);
        user.MustChangePassword = false;
        user.EmailConfirmed = true;
        var result = await users.ResetPasswordAsync(user, input.Token, input.Password);
        if (!result.Succeeded && result.Errors.Any(e => e.Code == "InvalidToken")) throw ApiException.Invalid(BadLink);
        Check(result);
        await sessions.EndAll(user);
        await transaction.CommitAsync();
        logger.LogInformation("User {UserId} reset their password", user.Id);
        return new { user.Email, user.Role };
    }

    // The caller always gets the same answer, so registered addresses cannot be discovered here.
    public async Task RequestActivation(string? address, string? rawPhone)
    {
        var email = string.IsNullOrWhiteSpace(address) ? null : address.Trim().ToLowerInvariant();
        string? phone = null;
        if (email == null)
        {
            phone = OtpService.Normalize(rawPhone ?? "") ?? throw ApiException.Invalid("Enter your 10 digit mobile number or your email address.");
            if (!mobiles.Available) throw ApiException.Unavailable("Mobile sign-in is not available yet. Use the email address your property has for you.");
        }
        var residents = await db.Residents.IgnoreQueryFilters().Where(x => (email != null ? x.Email != null && x.Email.ToLower() == email : x.Phone.Replace(" ", "").Replace("-", "").EndsWith(phone!)) && x.Status == "Active"
                && !db.Users.Any(u => u.TenantId == x.TenantId && u.ResidentId == x.Id)
                && !db.Records.IgnoreQueryFilters().Any(r => r.TenantId == x.TenantId && r.Module == "activation" && r.ResidentId == x.Id && r.Status == "Requested"))
            .Select(x => new { x.Id, x.TenantId }).Take(10).ToListAsync();
        db.Records.AddRange(residents.Select(x => new OperationalRecord
        {
            TenantId = x.TenantId, ResidentId = x.Id, Module = "activation", Status = "Requested", RecordDate = Clock.Today, DataJson = email != null ? JsonSerializer.Serialize(new { email }) : JsonSerializer.Serialize(new { phone })
        }));
        await db.SaveAcrossWorkspaces();
    }

    public IQueryable<ActivationRow> ActivationRequests(ListQuery query)
    {
        var rows = from record in db.Records
                   join resident in db.Residents on record.ResidentId equals resident.Id
                   where record.Module == "activation" && record.Status == "Requested"
                   select new ActivationRow { Id = record.Id, ResidentId = resident.Id, Resident = resident.Name, Email = resident.Email, Phone = resident.Phone, Method = record.DataJson.Contains("\"phone\"") ? "Mobile" : "Email", RecordDate = record.RecordDate, Status = record.Status };
        if (query.Term is { } term) rows = rows.Where(x => x.Resident.ToLower().Contains(term) || x.Phone.Contains(term) || x.Email!.ToLower().Contains(term));
        return rows.OrderBy(x => x.Id);
    }

    public async Task<object> ApproveActivation(int id, CancellationToken cancellationToken)
    {
        var request = await db.Records.SingleOrDefaultAsync(x => x.Id == id && x.Module == "activation" && x.Status == "Requested") ?? throw ApiException.NotFound();
        var resident = await db.Residents.SingleOrDefaultAsync(x => x.Id == request.ResidentId && x.Status == "Active") ?? throw ApiException.NotFound();
        if (request.DataJson.Contains("\"phone\""))
        {
            // No link to send: the number itself is proved by the first code.
            await mobiles.Activate(resident);
            (request.Status, request.DataJson) = ("Approved", JsonSerializer.Serialize(new { phone = resident.Phone, approvedAt = DateTimeOffset.UtcNow }));
            await db.SaveChangesAsync();
            audit.Details = $"Resident {resident.Id}, mobile";
            return new ActivationResult { Method = "Mobile" };
        }
        if (string.IsNullOrWhiteSpace(resident.Email)) throw ApiException.Invalid("Add an email address to the resident first.");
        var user = await users.FindByEmailAsync(resident.Email);
        // The link below can set this account's password, so it must be this resident's own account.
        // Otherwise a resident record carrying someone else's email would hand over that person's login.
        if (user is not null && (user.Role != "Resident" || user.TenantId != resident.TenantId || user.ResidentId != resident.Id))
            throw ApiException.Conflict("This email address already belongs to another account. Correct the resident's email.");
        if (user is null)
        {
            var phone = resident.Phone;
            var normalizedPhone = OtpService.Normalize(phone);
            if (normalizedPhone != null && await MobileAccounts.InUse(db, normalizedPhone))
                phone = "";
            user = new AppUser
            {
                Name = resident.Name, Email = resident.Email, UserName = resident.Email, PhoneNumber = phone, TenantId = resident.TenantId,
                ResidentId = resident.Id, Role = "Resident", EmailConfirmed = true, MustChangePassword = true
            };
            Check(await users.CreateAsync(user, Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)) + "Aa1!"), conflict: true);
        }
        var token = await users.GeneratePasswordResetTokenAsync(user);
        var link = AppLinks.PasswordLink(config, user.Id, token);
        request.Status = "Approved";
        request.DataJson = JsonSerializer.Serialize(new { email = resident.Email, userId = user.Id, approvedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();
        audit.Details = $"Resident {resident.Id}";
        // Prefer sending the link straight to the resident. Only show it to the owner when email is not available.
        var result = new ActivationResult { UserId = user.Id, Email = user.Email!, ActivationToken = mail.Configured ? null : token, ActivationLink = mail.Configured ? null : link };
        if (mail.Configured) afterCommit.Add(async () =>
        {
            try
            {
                var sent = await mail.Send(resident.Email, "Activate your NestStay resident account",
                    $"{MailText.Greeting(resident.Name)}\n\nYour property has approved your resident portal account. Choose a password within 30 minutes:\n\n{link}", CancellationToken.None);
                result.EmailSent = sent;
                if (!sent) { result.ActivationToken = token; result.ActivationLink = link; }
            }
            catch (Exception error)
            {
                logger.LogWarning(error, "Resident activation email failed for {ResidentId}", resident.Id);
                result.ActivationToken = token;
                result.ActivationLink = link;
            }
        });
        return result;
    }

    public async Task RejectActivation(int id)
    {
        var request = await db.Records.SingleOrDefaultAsync(x => x.Id == id && x.Module == "activation" && x.Status == "Requested") ?? throw ApiException.NotFound();
        request.Status = "Rejected";
        await db.SaveChangesAsync();
    }

    public static void Check(IdentityResult result, bool conflict = false)
    {
        if (result.Succeeded) return;
        var message = string.Join(" ", result.Errors.Select(e => e.Description));
        throw conflict ? ApiException.Conflict(message) : ApiException.Invalid(message);
    }

    public static string TemporaryPassword()
    {
        const string upper = "ABCDEFGHJKLMNPQRSTUVWXYZ", lower = "abcdefghijkmnopqrstuvwxyz", digits = "23456789", symbols = "!@#$%*-_+";
        var password = new char[20];
        string[] required = [upper, lower, digits, symbols];
        for (var i = 0; i < password.Length; i++)
        {
            var set = i < required.Length ? required[i] : upper + lower + digits + symbols;
            password[i] = set[RandomNumberGenerator.GetInt32(set.Length)];
        }
        RandomNumberGenerator.Shuffle(password.AsSpan());
        return new string(password);
    }
}

public sealed class ActivationResult
{
    public string Method { get; init; } = "Email";
    public int UserId { get; init; }
    public string Email { get; init; } = "";
    public bool EmailSent { get; set; }
    public string? ActivationToken { get; set; }
    public string? ActivationLink { get; set; }
    public int ExpiresInMinutes { get; } = 30;
}

public sealed class MfaRequiredException(string message) : Exception(message);

public sealed class ActivationRow
{
    public int Id { get; init; }
    public int ResidentId { get; init; }
    public string Resident { get; init; } = "";
    public string? Email { get; init; }
    public string Phone { get; init; } = "";
    public string Method { get; init; } = "";
    public DateOnly RecordDate { get; init; }
    public string Status { get; init; } = "";
}
