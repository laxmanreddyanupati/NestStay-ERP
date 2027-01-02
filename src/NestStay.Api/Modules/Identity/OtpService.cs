using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Identity;

public sealed class OtpService(NestStayDbContext db, UserManager<AppUser> users, SessionService sessions, IConfiguration config,
    IServiceProvider services, IServiceScopeFactory scopeFactory, ILogger<OtpService> logger)
{
    const int MaxAttempts = 5, MaxPerHour = 5;
    const string SignIn = "SignIn";
    static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5), ResendDelay = TimeSpan.FromSeconds(60);

    ISmsSender? Sender => services.GetService<ISmsSender>();
    public bool Enabled => Sender != null;

    public async Task<object> Send(string rawPhone, CancellationToken cancellationToken)
    {
        if (Sender is not { } sender) throw ApiException.Unavailable("Mobile OTP sign-in is not available. Use your email and password.");
        var phone = Normalize(rawPhone) ?? throw ApiException.Invalid("Enter a 10 digit mobile number.");
        string? code = null;
        if (await Eligible(phone) is { } user) code = await Issue(sender, user.Id, SignIn, phone, "Your NestStay sign-in code is {0}. It expires in 5 minutes.", cancellationToken);
        // The same response whether or not the number is registered.
        return new { message = "If this number belongs to an active resident, a code has been sent.", developmentCode = sender.RevealsCode ? code : null };
    }

    // Null when the person has asked too often. Each purpose has its own code, so one can never be used for the other.
    async Task<string?> Issue(ISmsSender sender, int userId, string purpose, string phone, string text, CancellationToken cancellationToken)
    {
        // Counting and adding happen under the workspace lock, so requests sent together cannot each send a message.
        var tenantId = await db.Users.Where(u => u.Id == userId).Select(u => u.TenantId).SingleAsync(cancellationToken);
        await using var work = await db.BeginExclusive(tenantId, cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var since = now.AddHours(-1);
        var recent = await db.OtpChallenges.Where(x => x.UserId == userId && x.Purpose == purpose && x.CreatedAt > since).Select(x => x.CreatedAt).ToListAsync(cancellationToken);
        if (recent.Count >= MaxPerHour || recent.Any(x => x > now - ResendDelay)) return null;
        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        var challenge = new OtpChallenge { UserId = userId, Purpose = purpose, Target = purpose == SignIn ? "" : phone, CodeHash = Hash(userId, purpose, code), CreatedAt = now, ExpiresAt = now + Lifetime };
        db.OtpChallenges.Add(challenge);
        await db.SaveChangesAsync(cancellationToken);
        await work.CommitAsync(cancellationToken);
        await work.DisposeAsync();
        // Do not hold an HTTP request or workspace resources on an external SMS provider.
        // A very short grace period keeps fast test/dev gateways deterministic while a
        // slow provider continues independently.
        var delivery = Task.Run(async () =>
        {
            bool delivered;
            try { delivered = await sender.Send(phone, string.Format(text, code), CancellationToken.None); }
            catch (Exception error) { logger.LogWarning(error, "SMS code failed for user {UserId}", userId); delivered = false; }
            if (!delivered)
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var context = scope.ServiceProvider.GetRequiredService<NestStayDbContext>();
                await context.OtpChallenges.Where(x => x.Id == challenge.Id).ExecuteDeleteAsync();
                logger.LogError("SMS code for user {UserId} was not delivered", userId);
            }
        });
        await Task.WhenAny(delivery, Task.Delay(100, cancellationToken));
        return code;
    }

    // Checks the newest code for this purpose and uses it up.
    async Task<OtpChallenge?> Redeem(int userId, string purpose, string code)
    {
        var now = DateTimeOffset.UtcNow;
        var challenge = await db.OtpChallenges.AsNoTracking().Where(x => x.UserId == userId && x.Purpose == purpose).OrderByDescending(x => x.Id).FirstOrDefaultAsync();
        if (challenge == null || challenge.ConsumedAt != null || challenge.ExpiresAt <= now) return null;
        // Count the attempt before comparing, so parallel guesses cannot exceed the limit.
        var counted = await db.OtpChallenges.Where(x => x.Id == challenge.Id && x.ConsumedAt == null && x.Attempts < MaxAttempts)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.Attempts, x => x.Attempts + 1));
        if (counted != 1 || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Hash(userId, purpose, code.Trim())), Encoding.ASCII.GetBytes(challenge.CodeHash))) return null;
        return await db.OtpChallenges.Where(x => x.Id == challenge.Id && x.ConsumedAt == null).ExecuteUpdateAsync(set => set.SetProperty(x => x.ConsumedAt, now)) == 1 ? challenge : null;
    }

    public async Task<object> SendPhoneChange(int userId, string current, string rawPhone, CancellationToken cancellationToken)
    {
        if (Sender is not { } sender) throw ApiException.Unavailable("Mobile numbers cannot be verified right now. Ask your property to change it.");
        var phone = Normalize(rawPhone) ?? throw ApiException.Invalid("Enter a 10 digit mobile number.");
        if (phone == Normalize(current)) throw ApiException.Invalid("This is already your mobile number.");
        // A number that belongs to another resident gets no code, and the answer does not say so.
        var code = await MobileAccounts.InUse(db, phone, userId) ? null : await Issue(sender, userId, "Phone", phone, "Your NestStay code to confirm this mobile number is {0}. It expires in 5 minutes.", cancellationToken);
        return new { message = "If this number can be used, a code has been sent to it.", developmentCode = sender.RevealsCode ? code : null };
    }

    public async Task<string> ConfirmPhoneChange(int userId, string code)
    {
        var challenge = await Redeem(userId, "Phone", code) ?? throw ApiException.Invalid("That code is invalid or expired.");
        return await MobileAccounts.InUse(db, challenge.Target, userId) ? throw ApiException.Conflict("This number can no longer be used.") : challenge.Target;
    }

    public async Task<SessionTokens> Verify(string rawPhone, string code)
    {
        if (!Enabled) throw ApiException.Unavailable("Mobile OTP sign-in is not available.");
        var invalid = new ApiException(StatusCodes.Status401Unauthorized, "That code is invalid or expired.");
        var user = Normalize(rawPhone) is { } phone ? await Eligible(phone) : null;
        if (user == null || await Redeem(user.Id, SignIn, code) == null) throw invalid;
        // The first code activates a mobile account: it proves that the number belongs to this person.
        if (!user.PhoneNumberConfirmed) { user.PhoneNumberConfirmed = true; AccountService.Check(await users.UpdateAsync(user)); }
        logger.LogInformation("Resident user {UserId} signed in with a mobile code", user.Id);
        return await sessions.Issue(user);
    }

    // Only residents the owner has approved. An account with a temporary password must replace it first. The account's
    // mobile sign-in number is copied to AppUser when the portal is enabled; resident profile
    // edits must not silently move that credential.
    async Task<AppUser?> Eligible(string phone)
    {
        var now = DateTimeOffset.UtcNow;
        var matches = await (from user in db.Users
                             join resident in db.Residents.IgnoreQueryFilters() on user.ResidentId equals (int?)resident.Id
                             where user.Role == "Resident" && !user.MustChangePassword && resident.Status == "Active" && resident.TenantId == user.TenantId
                                 && user.PhoneNumber != null
                                 && resident.Phone.Replace(" ", "").Replace("-", "").EndsWith(phone)
                                 && user.PhoneNumber.Replace(" ", "").Replace("-", "").EndsWith(phone)
                             select new { user.Id, user.LockoutEnd, user.UserName }).Take(5).ToListAsync();
        var open = matches.Where(x => !(x.LockoutEnd > now)).ToList();
        // An account made for this number comes before one that only mentions it.
        if (open.FirstOrDefault(x => x.UserName == MobileAccounts.UserName(phone)) is { } own) return await users.FindByIdAsync(own.Id.ToString());
        return open.Count == 1 ? await users.FindByIdAsync(open[0].Id.ToString()) : null;
    }

    public static string? Normalize(string value)
    {
        var digits = new string((value ?? "").Where(char.IsAsciiDigit).ToArray());
        if (digits.Length == 12 && digits.StartsWith("91")) digits = digits[2..];
        return digits.Length == 10 ? digits : null;
    }

    string Hash(int userId, string purpose, string code) =>
        Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(config["Jwt:Key"]!), Encoding.UTF8.GetBytes($"otp:{purpose}:{userId}:{code}")));
}
