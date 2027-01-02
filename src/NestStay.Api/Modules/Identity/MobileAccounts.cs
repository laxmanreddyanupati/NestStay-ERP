using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using NestStay.Api.Common;
using NestStay.Domain;
using NestStay.Infrastructure;

namespace NestStay.Api.Modules.Identity;

// Resident accounts that sign in with a mobile number. They have no password and need no email address. The owner's
// approval creates the account, and the first code sent to the number and entered by the resident activates it.
public sealed class MobileAccounts(NestStayDbContext db, UserManager<AppUser> users, SessionService sessions, IServiceProvider services)
{
    const string Prefix = "mobile-";
    // User names are unique in the database, so one number can never belong to two of these accounts, in any workspace.
    public static string UserName(string phone) => Prefix + phone;
    static bool IsMobile(AppUser user) => user.UserName?.StartsWith(Prefix, StringComparison.Ordinal) == true;

    public bool Available => services.GetService<ISmsSender>() != null;

    // Whether the number already signs someone else in. A number is free again once its resident has moved out.
    public static async Task<bool> InUse(NestStayDbContext db, string phone, int? except = null) => await (from user in db.Users
        join resident in db.Residents.IgnoreQueryFilters() on user.ResidentId equals (int?)resident.Id
        where user.Role == "Resident" && user.Id != except && resident.Status == "Active" && user.PhoneNumber != null && user.PhoneNumber.Replace(" ", "").Replace("-", "").EndsWith(phone)
        select user.Id).AnyAsync();

    // The checks to make before anything is saved.
    public async Task<string> Check(string rawPhone, int? except = null)
    {
        if (!Available) throw ApiException.Unavailable("Mobile sign-in is not set up yet. Add an SMS provider, or give the resident an email address.");
        var phone = OtpService.Normalize(rawPhone) ?? throw ApiException.Invalid("Add the resident's 10 digit mobile number before enabling login.");
        if (await InUse(db, phone, except)) throw ApiException.Conflict("This mobile number already signs in to another resident account. Correct the resident's number.");
        return phone;
    }

    public async Task Activate(Resident resident)
    {
        var account = await users.Users.SingleOrDefaultAsync(u => u.ResidentId == resident.Id && u.TenantId == resident.TenantId);
        var phone = await Check(resident.Phone, account?.Id);
        if (account == null)
        {
            AccountService.Check(await users.CreateAsync(new AppUser { UserName = UserName(phone), Name = resident.Name, PhoneNumber = phone, Role = "Resident", TenantId = resident.TenantId, ResidentId = resident.Id, LockoutEnabled = true }), conflict: true);
            return;
        }
        // Someone who has chosen a password keeps it. A temporary one that was never used is withdrawn.
        if (account.MustChangePassword) (account.PasswordHash, account.MustChangePassword) = (null, false);
        if (OtpService.Normalize(account.PhoneNumber ?? "") != phone) account.PhoneNumberConfirmed = false;
        if (account.Email == null) account.UserName = UserName(phone);
        (account.PhoneNumber, account.LockoutEnd) = (phone, null);
        AccountService.Check(await users.UpdateAsync(account), conflict: true);
        await sessions.EndAll(account);
    }

    // After the resident has proved a new number.
    public static void Move(AppUser account, string phone)
    {
        if (IsMobile(account)) account.UserName = UserName(phone);
        (account.PhoneNumber, account.PhoneNumberConfirmed) = (phone, true);
    }

    // Moving out gives the number back, so its owner can register wherever they live next.
    public async Task Release(AppUser account)
    {
        if (!IsMobile(account)) return;
        (account.UserName, account.PhoneNumber, account.PhoneNumberConfirmed) = ($"former-{account.Id}", null, false);
        AccountService.Check(await users.UpdateAsync(account), conflict: true);
    }
}

// Every account needs its own email address, except a resident who signs in by mobile.
public sealed class EmailRule : IUserValidator<AppUser>
{
    public async Task<IdentityResult> ValidateAsync(UserManager<AppUser> users, AppUser user)
    {
        if (string.IsNullOrWhiteSpace(user.Email)) return user.Role == "Resident" && user.PasswordHash == null ? IdentityResult.Success : IdentityResult.Failed(users.ErrorDescriber.InvalidEmail(user.Email));
        if (!new EmailAddressAttribute().IsValid(user.Email)) return IdentityResult.Failed(users.ErrorDescriber.InvalidEmail(user.Email));
        var owner = await users.FindByEmailAsync(user.Email);
        return owner == null || owner.Id == user.Id ? IdentityResult.Success : IdentityResult.Failed(users.ErrorDescriber.DuplicateEmail(user.Email));
    }
}
