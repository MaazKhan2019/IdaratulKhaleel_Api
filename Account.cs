using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Idara.Api;

/// <summary>The one admin account. It is made on the website's /admin/setup the first time.</summary>
public class AdminAccount
{
    /// <summary>Always 1, so the database itself refuses a second account.</summary>
    public int Id { get; set; } = 1;
    [MaxLength(100)] public required string Username { get; set; }
    [MaxLength(200)] public required string PasswordHash { get; set; }
}

public record Login([property: Required, StringLength(100)] string Username, [property: Required, StringLength(200)] string Password);
public record Setup(
    [property: Required, StringLength(100, MinimumLength = 3)] string Username,
    [property: Required, StringLength(200, MinimumLength = 10)] string Password,
    [property: StringLength(200)] string? SetupKey);

public static class Account
{
    /// <param name="setupKey">Asked for once, so that a stranger who opens /admin first cannot take the site over.</param>
    public static void MapAccount(this WebApplication app, SymmetricSecurityKey signingKey, string? setupKey)
    {
        var hasher = new PasswordHasher<string>();

        app.MapGet("/api/auth/setup", async (Database db) => new { needsSetup = !await db.Admins.AnyAsync() });

        app.MapPost("/api/auth/setup", async (Setup input, Database db) =>
        {
            if (await db.Admins.AnyAsync()) return Results.NotFound();
            if (setupKey is not { Length: >= 10 }) return Results.Problem("Setup is locked. Add Setup__Key (10 or more characters) to the API's settings in Plesk and restart the API.", statusCode: 403);
            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(input.SetupKey?.Trim() ?? ""), Encoding.UTF8.GetBytes(setupKey)))
                return Results.Problem("The setup key is not right. It is the value of Setup__Key in Plesk.", statusCode: 403);
            var username = input.Username.Trim();
            db.Admins.Add(new() { Username = username, PasswordHash = hasher.HashPassword("", input.Password) });
            try { await db.SaveChangesAsync(); }
            catch (DbUpdateException) when (db.Admins.AsNoTracking().Any()) { return Results.NotFound(); }
            return Results.Ok(Session(username));
        }).RequireRateLimiting("login");

        app.MapPost("/api/auth/login", async (Login input, Database db) =>
        {
            if (await db.Admins.AsNoTracking().FirstOrDefaultAsync() is not { } admin) return Results.Unauthorized();
            // Both are always checked, so the time taken does not show which one was wrong.
            var password = hasher.VerifyHashedPassword("", admin.PasswordHash, input.Password) != PasswordVerificationResult.Failed;
            var name = string.Equals(input.Username.Trim(), admin.Username, StringComparison.OrdinalIgnoreCase);
            return name & password ? Results.Ok(Session(admin.Username)) : Results.Unauthorized();
        }).RequireRateLimiting("login");

        object Session(string username)
        {
            var expires = DateTime.UtcNow.AddHours(8);
            var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = "idara-api",
                Audience = "idara-admin",
                Expires = expires,
                Claims = new Dictionary<string, object> { ["sub"] = username },
                SigningCredentials = new(signingKey, SecurityAlgorithms.HmacSha256),
            });
            return new { token, expires };
        }
    }
}
