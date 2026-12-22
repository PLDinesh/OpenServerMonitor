using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using OpenServerMonitor.Data;
using OpenServerMonitor.Data.Entities;
using OpenServerMonitor.Shared;
using OpenServerMonitor.Shared.Models;

namespace OpenServerMonitor.WebApi.Services;

public sealed class JwtOptions
{
    public const string SectionName = "Jwt";
    public string Issuer { get; set; } = "OpenServerMonitor";
    public string Audience { get; set; } = "OpenServerMonitor";
    public string SigningKey { get; set; } = string.Empty;
    public int ExpiryHours { get; set; } = 12;
}

public static class PasswordGenerator
{
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789!@#$%^&*_-";

    public static string GenerateSecureRandom(int length = 20)
    {
        var chars = new char[length];
        for (var i = 0; i < length; i++)
        {
            chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        }
        return new string(chars);
    }

    public static string HashToken(string token) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}

public sealed class JwtTokenService(JwtOptions options)
{
    public string CreateToken(AppUser user)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(options.SigningKey));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString("D")),
            new Claim(JwtRegisteredClaimNames.Email, user.Email),
            new Claim(ClaimTypes.Name, user.DisplayName),
            new Claim(ClaimTypes.Role, user.Role.ToString()),
            new Claim("uid", user.Id.ToString("D"))
        };

        var token = new JwtSecurityToken(
            issuer: options.Issuer,
            audience: options.Audience,
            claims: claims,
            expires: DateTime.UtcNow.AddHours(Math.Max(1, options.ExpiryHours)),
            signingCredentials: creds);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}

public static class AdminSeeder
{
    public static async Task SeedOrResetAdminAsync(
        OpenServerMonitorDbContext db,
        IPasswordHasher<AppUser> hasher,
        bool forceReset,
        string? explicitPassword,
        ILogger logger,
        CancellationToken ct = default)
    {
        var existing = await db.AppUsers.FirstOrDefaultAsync(u => u.Email == Constants.DefaultAdminEmail, ct);
        if (existing is not null && !forceReset)
        {
            // Ensure at least one Admin exists
            if (await db.AppUsers.AnyAsync(u => u.Role == UserRole.Admin && u.IsActive, ct))
                return;
        }

        var envInitialPassword = !forceReset
            ? Environment.GetEnvironmentVariable("OSM_INITIAL_ADMIN_PASSWORD")
            : null;
        var password = !string.IsNullOrWhiteSpace(explicitPassword)
            ? explicitPassword
            : !string.IsNullOrWhiteSpace(envInitialPassword)
                ? envInitialPassword
                : PasswordGenerator.GenerateSecureRandom(20);
        var usedEnvPassword = string.IsNullOrWhiteSpace(explicitPassword) && !string.IsNullOrWhiteSpace(envInitialPassword);

        if (existing is null)
        {
            existing = new AppUser
            {
                Email = Constants.DefaultAdminEmail,
                DisplayName = "Administrator",
                Role = UserRole.Admin,
                IsActive = true,
                CreatedAtUtc = DateTime.UtcNow
            };
            existing.PasswordHash = hasher.HashPassword(existing, password);
            db.AppUsers.Add(existing);
            await db.SaveChangesAsync(ct);

            logger.LogWarning("============================================================");
            logger.LogWarning("Initial Admin account created: {Email}", existing.Email);
            if (usedEnvPassword)
            {
                logger.LogWarning("Password initialized from OSM_INITIAL_ADMIN_PASSWORD.");
            }
            else
            {
                logger.LogWarning("Generated Password (shown ONCE): {Password}", password);
            }
            logger.LogWarning("Change this password immediately after signing in.");
            logger.LogWarning("============================================================");
        }
        else
        {
            existing.Role = UserRole.Admin;
            existing.IsActive = true;
            existing.PasswordHash = hasher.HashPassword(existing, password);
            await db.SaveChangesAsync(ct);

            Console.WriteLine("============================================================");
            Console.WriteLine($"Admin password reset for: {existing.Email}");
            Console.WriteLine($"New Password: {password}");
            Console.WriteLine("============================================================");
        }
    }
}
