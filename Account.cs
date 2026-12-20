using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Idara.Api;

/// <summary>Someone who can open the admin panel. The first one is made on the website's /admin/setup.</summary>
public class AdminAccount
{
    public int Id { get; set; }
    [MaxLength(100)] public required string Username { get; set; }
    [MaxLength(200)] public required string PasswordHash { get; set; }
    [MaxLength(100)] public required string Name { get; set; }
    /// <summary>/uploads/….jpg</summary>
    [MaxLength(60)] public string? Photo { get; set; }
    public int RoleId { get; set; }
    public Role Role { get; set; } = null!;
    public bool Active { get; set; } = true;
    /// <summary>Part of every session. A new one signs the person out everywhere.</summary>
    [MaxLength(32)] public string Stamp { get; set; } = NewStamp();
    public DateTime? LastSignIn { get; set; }

    // Two-step sign-in, see TwoFactor.cs
    public bool TwoFactorOn { get; set; }
    /// <summary>Encrypted. Until TwoFactorOn it waits for the first code from the app.</summary>
    [MaxLength(200)] public string? TwoFactorSecret { get; set; }
    public long? TwoFactorLastStep { get; set; }
    /// <summary>Hashes of the recovery codes that are not used yet, one per line.</summary>
    [MaxLength(1000)] public string? RecoveryCodes { get; set; }

    public static string NewStamp() => Guid.NewGuid().ToString("N");
    public static void Configure(ModelBuilder model) => model.Entity<AdminAccount>(e =>
    {
        e.HasIndex(x => x.Username).IsUnique();
        e.HasOne(x => x.Role).WithMany().HasForeignKey(x => x.RoleId).OnDelete(DeleteBehavior.Restrict);
        e.Property(x => x.LastSignIn).HasConversion(v => v, v => v == null ? null : DateTime.SpecifyKind(v.Value, DateTimeKind.Utc));
    });

    public object View() => new { Id, Username, Name, Photo, role = Role.View(), Active, LastSignIn, twoFactor = TwoFactorOn };
}

public record Login([property: Required, StringLength(100)] string Username, [property: Required, StringLength(200)] string Password);
public record LoginCode([property: Required, StringLength(2000)] string Challenge, [property: Required, StringLength(30)] string Code);
public record Setup(
    [property: Required, StringLength(100, MinimumLength = 3)] string Username,
    [property: Required, StringLength(200, MinimumLength = 10)] string Password,
    [property: StringLength(200)] string? SetupKey,
    [property: StringLength(100)] string? Name);
public record ProfileInput([property: Required, StringLength(100)] string Name, [property: Required, StringLength(100, MinimumLength = 3)] string Username);
public record PasswordChange([property: Required, StringLength(200)] string Current, [property: Required, StringLength(200, MinimumLength = 10)] string New);
public record PasswordOnly([property: Required, StringLength(200)] string Password);
public record CodeOnly([property: Required, StringLength(30)] string Code);
public record PasswordAndCode([property: Required, StringLength(200)] string Password, [property: Required, StringLength(30)] string Code);
/// <summary>Password is needed for a new user; for an existing one it is filled in only to replace it.</summary>
public record UserInput(
    [property: Required, StringLength(100)] string Name,
    [property: Required, StringLength(100, MinimumLength = 3)] string Username,
    int RoleId,
    bool Active,
    [property: StringLength(200, MinimumLength = 10)] string? Password);

public static class Account
{
    const string Issuer = "idara-api", Panel = "idara-admin", CodeStep = "idara-code";
    static readonly SemaphoreSlim SetupLock = new(1, 1);
    static readonly PasswordHasher<string> Hasher = new();
    // Checked when the username is unknown, so the time taken does not show that.
    static readonly string NoHash = Hasher.HashPassword("", AdminAccount.NewStamp());

    public static void AddAccounts(this IServiceCollection services, SymmetricSecurityKey signingKey)
    {
        // One rule for each permission, with its name
        var rules = services.AddAuthorizationBuilder()
            .AddPolicy("super", p => p.RequireClaim("role", Role.SuperId.ToString()))
            .AddPolicy("posts", p => p.RequireClaim("can", nameof(Permission.News), nameof(Permission.Gallery)));
        foreach (var name in Enum.GetNames<Permission>()) rules.AddPolicy(name, p => p.RequireClaim("can", name));
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
        {
            o.MapInboundClaims = false;
            o.TokenValidationParameters = Rules(signingKey, Panel);
            o.Events = new()
            {
                // Read again on every request, so a changed role or a closed account counts at once.
                OnTokenValidated = async c =>
                {
                    var account = await Find(c.HttpContext.RequestServices.GetRequiredService<Database>(), c.Principal!.Claims);
                    if (account == null) c.Fail("This session has ended.");
                    else ((ClaimsIdentity)c.Principal!.Identity!).AddClaims([new("role", account.RoleId.ToString()), .. account.Role.List().Select(p => new Claim("can", p.ToString()))]);
                },
            };
        });
    }

    static TokenValidationParameters Rules(SymmetricSecurityKey key, string audience) =>
        new() { ValidIssuer = Issuer, ValidAudience = audience, IssuerSigningKey = key, ClockSkew = TimeSpan.FromMinutes(1) };

    static async Task<AdminAccount?> Find(Database db, IEnumerable<Claim> claims)
    {
        string? Value(string type) => claims.FirstOrDefault(c => c.Type == type)?.Value;
        return int.TryParse(Value("sub"), out var id) && await Get(db, id) is { Active: true } account && account.Stamp == Value("stamp") ? account : null;
    }

    static Task<AdminAccount?> Get(Database db, int id) => db.Admins.Include(a => a.Role).FirstOrDefaultAsync(a => a.Id == id);
    /// <summary>The signed-in person.</summary>
    public static async Task<AdminAccount> Me(Database db, ClaimsPrincipal user) => (await Get(db, int.Parse(user.FindFirstValue("sub")!)))!;

    static bool IsPassword(AdminAccount? account, string password) =>
        Hasher.VerifyHashedPassword("", account?.PasswordHash ?? NoHash, password) != PasswordVerificationResult.Failed && account != null;

    static IResult Problem(string text, int status = 400) => Results.Problem(text, statusCode: status);

    /// <param name="setupKey">Asked for once, so that a stranger who opens /admin first cannot take the site over.</param>
    public static void MapAccount(this WebApplication app, SymmetricSecurityKey signingKey, string? setupKey, Uploads uploads)
    {
        var twoFactor = new TwoFactor(signingKey.Key);

        string Token(AdminAccount account, string audience, DateTime expires) => new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = audience,
            Expires = expires,
            Claims = new Dictionary<string, object> { ["sub"] = account.Id.ToString(), ["stamp"] = account.Stamp },
            SigningCredentials = new(signingKey, SecurityAlgorithms.HmacSha256),
        });
        object Session(AdminAccount account)
        {
            var expires = DateTime.UtcNow.AddHours(12);
            return new { token = Token(account, Panel, expires), expires };
        }
        static async Task<bool> Save(Database db, AdminAccount account)
        {
            if (await db.Admins.AnyAsync(a => a.Username == account.Username && a.Id != account.Id)) return false;
            await db.SaveChangesAsync();
            return true;
        }
        const string taken = "This username is already used by someone else.";

        // ---- First visit and sign-in
        static Task<bool> HasSuper(Database db) => db.Admins.AnyAsync(a => a.RoleId == Role.SuperId);
        app.MapGet("/api/auth/setup", async (Database db) => new { needsSetup = !await HasSuper(db) });

        app.MapPost("/api/auth/setup", async (Setup input, Database db) =>
        {
            await SetupLock.WaitAsync();
            try
            {
                if (await HasSuper(db)) return Results.NotFound();
                if (setupKey is not { Length: >= 10 }) return Problem("Setup is locked. Add Setup__Key (10 or more characters) to the API's settings in Plesk and restart the API.", 403);
                if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(input.SetupKey?.Trim() ?? ""), Encoding.UTF8.GetBytes(setupKey)))
                    return Problem("The setup key is not right. It is the value of Setup__Key in Plesk.", 403);
                var username = input.Username.Trim();
                var account = new AdminAccount
                {
                    Username = username, Name = string.IsNullOrWhiteSpace(input.Name) ? username : input.Name.Trim(),
                    PasswordHash = Hasher.HashPassword("", input.Password), RoleId = Role.SuperId, LastSignIn = DateTime.UtcNow,
                };
                db.Admins.Add(account);
                return await Save(db, account) ? Results.Ok(Session(account)) : Problem(taken);
            }
            finally { SetupLock.Release(); }
        }).RequireRateLimiting("login");

        // Answers with a session, or with a challenge when a code from the person's phone is needed too.
        app.MapPost("/api/auth/login", async (Login input, Database db) =>
        {
            var username = input.Username.Trim();
            var account = await db.Admins.FirstOrDefaultAsync(a => a.Username == username);
            if (!IsPassword(account, input.Password) || !account!.Active) return Results.Unauthorized();
            if (account.TwoFactorOn) return Results.Ok(new { challenge = Token(account, CodeStep, DateTime.UtcNow.AddMinutes(5)) });
            account.LastSignIn = DateTime.UtcNow;
            await db.SaveChangesAsync();
            return Results.Ok(Session(account));
        }).RequireRateLimiting("login");

        app.MapPost("/api/auth/login/code", async (LoginCode input, Database db) =>
        {
            var token = await new JsonWebTokenHandler().ValidateTokenAsync(input.Challenge, Rules(signingKey, CodeStep));
            if (!token.IsValid || await Find(db, token.ClaimsIdentity.Claims) is not { TwoFactorOn: true } account) return Problem("This took too long. Sign in again.", 410);
            if (twoFactor.IsLocked(account)) return Results.StatusCode(429);
            if (!twoFactor.Check(account, input.Code)) return Results.Unauthorized();
            account.LastSignIn = DateTime.UtcNow;
            await db.SaveChangesAsync();
            return Results.Ok(Session(account));
        }).RequireRateLimiting("login");

        // ---- The signed-in person
        var me = app.MapGroup("/api/me").RequireAuthorization();

        me.MapGet("/", async (Database db, ClaimsPrincipal user) =>
        {
            var account = await Me(db, user);
            return new
            {
                account = account.View(),
                codesLeft = TwoFactor.CodesLeft(account),
                // For the number in the menu
                waiting = !account.Role.Can(Permission.Messages) ? 0 : await db.Enquiries.CountAsync(e => e.Status == EnquiryStatus.New),
            };
        });

        me.MapPut("/", async (ProfileInput input, Database db, ClaimsPrincipal user) =>
        {
            var account = await Me(db, user);
            (account.Name, account.Username) = (input.Name.Trim(), input.Username.Trim());
            return await Save(db, account) ? Results.NoContent() : Problem(taken);
        });

        me.MapPost("/photo", async (HttpRequest request, Database db, ClaimsPrincipal user, CancellationToken stop) =>
        {
            var (src, refusal) = await uploads.Save(request, stop);
            if (src == null) return refusal!;
            var account = await Me(db, user);
            var before = account.Photo;
            account.Photo = src;
            await db.SaveChangesAsync(CancellationToken.None);
            uploads.Delete(before);
            return Results.NoContent();
        });

        me.MapDelete("/photo", async (Database db, ClaimsPrincipal user) =>
        {
            var account = await Me(db, user);
            var before = account.Photo;
            account.Photo = null;
            await db.SaveChangesAsync();
            uploads.Delete(before);
            return Results.NoContent();
        });

        // The new stamp signs out every other device; this one gets a new session.
        me.MapPut("/password", async (PasswordChange input, Database db, ClaimsPrincipal user) =>
        {
            var account = await Me(db, user);
            if (!IsPassword(account, input.Current)) return Problem("The current password is not right.");
            (account.PasswordHash, account.Stamp) = (Hasher.HashPassword("", input.New), AdminAccount.NewStamp());
            await db.SaveChangesAsync();
            return Results.Ok(Session(account));
        }).RequireRateLimiting("login");

        me.MapPost("/two-factor", async (PasswordOnly input, Database db, ClaimsPrincipal user) =>
        {
            var account = await Me(db, user);
            if (account.TwoFactorOn) return Problem("Two-step sign-in is already on.");
            if (!IsPassword(account, input.Password)) return Problem("The password is not right.");
            var (secret, qr) = twoFactor.Start(account);
            await db.SaveChangesAsync();
            return Results.Ok(new { secret, qr });
        }).RequireRateLimiting("login");

        me.MapPost("/two-factor/on", async (CodeOnly input, Database db, ClaimsPrincipal user) =>
        {
            var account = await Me(db, user);
            if (account.TwoFactorOn) return Problem("Two-step sign-in is already on.");
            if (twoFactor.TurnOn(account, input.Code) is not { } codes) return Problem("The code is not right. Use the newest one the app shows, and check that the phone's clock is right.");
            await db.SaveChangesAsync();
            return Results.Ok(new { codes });
        }).RequireRateLimiting("login");

        me.MapPost("/two-factor/off", async (PasswordAndCode input, Database db, ClaimsPrincipal user) =>
        {
            var account = await Me(db, user);
            if (!IsPassword(account, input.Password)) return Problem("The password is not right.");
            if (twoFactor.IsLocked(account)) return Results.StatusCode(429);
            if (!twoFactor.Check(account, input.Code)) return Problem("The code is not right.");
            TwoFactor.TurnOff(account);
            await db.SaveChangesAsync();
            return Results.NoContent();
        }).RequireRateLimiting("login");

        // ---- Users. People change only those whose role is below their own (Role.IsAbove). Nobody can
        // close, demote or delete their own account here, so one super admin always stays.
        var users = app.MapGroup("/api/admin/users").RequireAuthorization(nameof(Permission.Users));
        static IResult NotAllowed() => Problem("Your role is not high enough to change this user or give this role.", 403);

        users.MapGet("/", async (Database db) => (await db.Admins.AsNoTracking().Include(a => a.Role).OrderBy(a => a.Role.Rank).ThenBy(a => a.Id).ToListAsync()).Select(a => a.View()));
        users.MapGet("/{id:int}", async (int id, Database db) => await Get(db, id) is { } account ? Results.Ok(account.View()) : Results.NotFound());

        users.MapPost("/", async (UserInput input, Database db, ClaimsPrincipal user) =>
        {
            if (input.Password == null) return Problem("A password of 10 or more characters is needed.");
            if (await db.Roles.FindAsync(input.RoleId) is not { } role) return Problem("Choose a role.");
            if (!(await Me(db, user)).Role.IsAbove(role)) return NotAllowed();
            var account = new AdminAccount { Username = input.Username.Trim(), Name = input.Name.Trim(), PasswordHash = Hasher.HashPassword("", input.Password), Role = role, Active = input.Active };
            db.Admins.Add(account);
            return await Save(db, account) ? Results.Ok(new { account.Id }) : Problem(taken);
        });

        // Finds the user and checks that this person may change them
        static async Task<(AdminAccount? Account, AdminAccount Me, IResult? Refusal)> Other(int id, Database db, ClaimsPrincipal user)
        {
            var me = await Me(db, user);
            if (await Get(db, id) is not { } account) return (null, me, Results.NotFound());
            if (account.Id == me.Id) return (null, me, Problem("Change your own account on the profile page."));
            return me.Role.IsAbove(account.Role) ? (account, me, null) : (null, me, NotAllowed());
        }

        users.MapPut("/{id:int}", async (int id, UserInput input, Database db, ClaimsPrincipal user) =>
        {
            var (account, me, refusal) = await Other(id, db, user);
            if (account == null) return refusal!;
            if (await db.Roles.FindAsync(input.RoleId) is not { } role) return Problem("Choose a role.");
            if (!me.Role.IsAbove(role)) return NotAllowed();
            (account.Name, account.Username, account.Role, account.Active) = (input.Name.Trim(), input.Username.Trim(), role, input.Active);
            if (input.Password != null) (account.PasswordHash, account.Stamp) = (Hasher.HashPassword("", input.Password), AdminAccount.NewStamp());
            return await Save(db, account) ? Results.Ok(new { account.Id }) : Problem(taken);
        });

        // For someone who lost both their phone and their recovery codes
        users.MapDelete("/{id:int}/two-factor", async (int id, Database db, ClaimsPrincipal user) =>
        {
            var (account, _, refusal) = await Other(id, db, user);
            if (account == null) return refusal!;
            TwoFactor.TurnOff(account);
            account.Stamp = AdminAccount.NewStamp();
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        users.MapDelete("/{id:int}", async (int id, Database db, ClaimsPrincipal user) =>
        {
            var (account, _, refusal) = await Other(id, db, user);
            if (account == null) return refusal!;
            db.Admins.Remove(account);
            await db.SaveChangesAsync();
            uploads.Delete(account.Photo);
            return Results.NoContent();
        }).RequireAuthorization(nameof(Permission.DeleteUsers));
    }
}
