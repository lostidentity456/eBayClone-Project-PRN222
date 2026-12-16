using System.Security.Cryptography;
using CloneEbay.Data;
using CloneEbay.Data.Entities;
using CloneEbay.Services.Common;
using CloneEbay.Services.Messaging;
using Microsoft.EntityFrameworkCore;

namespace CloneEbay.Services.Accounts;

public class AccountService(CloneEbayDbContext db, IEmailSender email, NotificationService notifications,
    ISecureAuditLog audit)
{
    public async Task<Result<User>> RegisterAsync(string username, string emailAddress, string password,
        Func<string, string> verifyLinkFor)
    {
        emailAddress = emailAddress.Trim().ToLowerInvariant();
        if (await db.Users.AnyAsync(u => u.Email == emailAddress))
            return Result<User>.Fail("This e-mail is already registered.");

        var user = new User
        {
            Username = username.Trim(),
            Email = emailAddress,
            Password = PasswordHasher.Hash(password),
            Role = Roles.Buyer,
            CreatedAt = DateTime.Now,
            EmailVerifyToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)),
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();

        var link = verifyLinkFor(user.EmailVerifyToken);
        await email.SendAsync(user.Email, "Confirm your CloneEbay account",
            $"<p>Hello {System.Net.WebUtility.HtmlEncode(user.Username)},</p>" +
            $"<p>Click this link to confirm your e-mail: <a href=\"{link}\">{link}</a></p>");
        audit.Write("account", $"register userId={user.Id} email={user.Email}");
        return Result<User>.Success(user);
    }

    public async Task<bool> VerifyEmailAsync(string token)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.EmailVerifyToken == token);
        if (user == null) return false;
        user.IsEmailVerified = true;
        user.EmailVerifyToken = null;
        await db.SaveChangesAsync();
        await notifications.NotifyAsync(user.Id, "Welcome to CloneEbay",
            "Your e-mail is confirmed. Happy shopping!", "/Products");
        return true;
    }

    public async Task ResendVerificationAsync(int userId, Func<string, string> verifyLinkFor)
    {
        var user = await db.Users.FindAsync(userId);
        if (user == null || user.IsEmailVerified) return;
        user.EmailVerifyToken ??= Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        await db.SaveChangesAsync();
        var link = verifyLinkFor(user.EmailVerifyToken);
        await email.SendAsync(user.Email!, "Confirm your CloneEbay account",
            $"<p>Click this link to confirm your e-mail: <a href=\"{link}\">{link}</a></p>");
    }

    public async Task<Result<User>> ValidateLoginAsync(string emailAddress, string password, string? ip)
    {
        emailAddress = emailAddress.Trim().ToLowerInvariant();
        var user = await db.Users.FirstOrDefaultAsync(u => u.Email == emailAddress);
        if (user == null || !PasswordHasher.Verify(password, user.Password))
        {
            audit.Write("login", $"FAILED email={emailAddress} ip={ip}");
            return Result<User>.Fail("Wrong e-mail or password.");
        }
        if (user.IsLocked)
        {
            audit.Write("login", $"LOCKED userId={user.Id} ip={ip}");
            return Result<User>.Fail("Your account is locked. Please contact support.");
        }
        audit.Write("login", $"OK userId={user.Id} role={user.Role} ip={ip}");
        return Result<User>.Success(user);
    }

    public Task<User?> GetAsync(int id) => db.Users.Include(u => u.Store).FirstOrDefaultAsync(u => u.Id == id);

    public async Task<Result> UpdateProfileAsync(int userId, string username, string? avatarUrl)
    {
        var user = await db.Users.FindAsync(userId);
        if (user == null) return Result.Fail("User not found.");
        user.Username = username.Trim();
        if (avatarUrl != null) user.AvatarUrl = avatarUrl;
        await db.SaveChangesAsync();
        return Result.Success();
    }

    public async Task<Result> ChangePasswordAsync(int userId, string current, string next)
    {
        var user = await db.Users.FindAsync(userId);
        if (user == null || !PasswordHasher.Verify(current, user.Password))
            return Result.Fail("The current password is wrong.");
        user.Password = PasswordHasher.Hash(next);
        await db.SaveChangesAsync();
        audit.Write("account", $"password changed userId={userId}");
        return Result.Success();
    }

    // ----- addresses -----

    public Task<List<Address>> AddressesAsync(int userId) =>
        db.Addresses.AsNoTracking().Where(a => a.UserId == userId)
            .OrderByDescending(a => a.IsDefault).ThenBy(a => a.Id).ToListAsync();

    public async Task<Address> SaveAddressAsync(int userId, Address input)
    {
        Address target;
        if (input.Id > 0)
        {
            target = await db.Addresses.FirstAsync(a => a.Id == input.Id && a.UserId == userId);
        }
        else
        {
            target = new Address { UserId = userId };
            db.Addresses.Add(target);
        }
        target.FullName = input.FullName;
        target.Phone = input.Phone;
        target.Street = input.Street;
        target.City = input.City;
        target.State = input.State;
        target.Country = input.Country;

        var hasDefault = await db.Addresses.AnyAsync(a => a.UserId == userId && a.IsDefault == true && a.Id != input.Id);
        target.IsDefault = input.IsDefault == true || !hasDefault;
        await db.SaveChangesAsync();
        if (target.IsDefault == true) await SetDefaultAddressAsync(userId, target.Id);
        return target;
    }

    public async Task SetDefaultAddressAsync(int userId, int addressId)
    {
        await db.Addresses.Where(a => a.UserId == userId)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.IsDefault, a => a.Id == addressId));
    }

    public async Task<Result> DeleteAddressAsync(int userId, int addressId)
    {
        var a = await db.Addresses.FirstOrDefaultAsync(x => x.Id == addressId && x.UserId == userId);
        if (a == null) return Result.Fail("Address not found.");
        if (await db.Orders.AnyAsync(o => o.AddressId == addressId))
        {
            // Keep it for old orders, but detach it from the user.
            a.UserId = null;
            a.IsDefault = false;
        }
        else db.Addresses.Remove(a);
        await db.SaveChangesAsync();
        return Result.Success();
    }

    // ----- seller mode -----

    public async Task<Result> RequestSellerAsync(int userId, string storeName, string? description)
    {
        var user = await db.Users.Include(u => u.Store).FirstAsync(u => u.Id == userId);
        if (!user.IsEmailVerified) return Result.Fail("Please confirm your e-mail first.");
        if (user.SellerStatus is SellerStatuses.Pending or SellerStatuses.Approved)
            return Result.Fail("You already sent a request.");
        user.Store ??= new Store { SellerId = userId };
        user.Store.StoreName = storeName.Trim();
        user.Store.Description = description;
        user.SellerStatus = SellerStatuses.Pending;
        await db.SaveChangesAsync();
        await notifications.NotifyAdminsAsync("New seller request",
            $"{user.Username} wants to open the store \"{storeName}\".", "/Admin/Users?filter=pending");
        return Result.Success();
    }
}
