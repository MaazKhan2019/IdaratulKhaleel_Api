using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Idara.Api;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

// dotnet run -- hash-password   reads a password and prints the value for Admin:PasswordHash
if (args is ["hash-password"])
{
    if (ReadPasswordHash() is not { } hash) return 1;
    Console.WriteLine(hash);
    return 0;
}

// dotnet run -- server-settings   asks for an admin password and prints every setting the server needs, with new random keys
if (args is ["server-settings"])
{
    if (ReadPasswordHash() is not { } hash) return 1;
    static string Key() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
    var siteKeyValue = Key();
    Console.WriteLine($"""

        API (api.idaratulkhalil.org):
        ASPNETCORE_ENVIRONMENT = Production
        ConnectionStrings__Default = Server=localhost;Port=3306;Database=DATABASE_NAME;User=DATABASE_USER;Password=DATABASE_PASSWORD;
        SiteKey = {siteKeyValue}
        Jwt__Key = {Key()}
        Admin__Username = admin
        Admin__PasswordHash = {hash}

        Website (idaratulkhalil.org):
        API_URL = https://api.idaratulkhalil.org
        API_SITE_KEY = {siteKeyValue}
        """);
    return 0;
}

// Plesk starts the API from another folder, so settings are read from the app's own one.
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = AppContext.BaseDirectory });
builder.WebHost.ConfigureKestrel(o => o.AddServerHeader = false);
var config = builder.Configuration;

string Required(string key) => config[key] is { Length: > 0 } value ? value : throw new InvalidOperationException($"Setting '{key}' is missing. See README.md.");
var siteKey = Encoding.UTF8.GetBytes(Required("SiteKey"));
var signingKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(Required("Jwt:Key")));
if (signingKey.KeySize < 256) throw new InvalidOperationException("Jwt:Key must be at least 32 characters.");
var adminName = Required("Admin:Username");
var adminHash = Required("Admin:PasswordHash");

builder.Services.AddDbContext<Database>(o => o.UseMySql(Required("ConnectionStrings:Default"), new MariaDbServerVersion(new Version(10, 4, 32)), sql => sql.EnableRetryOnFailure()));
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(System.Text.Json.JsonNamingPolicy.CamelCase, allowIntegerValues: false)));
builder.Services.Configure<RouteHandlerOptions>(o => o.ThrowOnBadRequest = false);
builder.Services.AddValidation();
builder.Services.AddProblemDetails();
builder.Services.AddAuthorization();
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o => o.TokenValidationParameters = new()
{
    ValidIssuer = "idara-api",
    ValidAudience = "idara-admin",
    IssuerSigningKey = signingKey,
    ClockSkew = TimeSpan.FromMinutes(1),
});
// Only the website's server can call the API (see the key check below), so its X-Client-Ip can be trusted here.
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    static RateLimitPartition<string> PerVisitor(HttpContext c, int limit, int minutes) => RateLimitPartition.GetFixedWindowLimiter(
        c.Request.Headers["X-Client-Ip"].ToString(), _ => new() { PermitLimit = limit, Window = TimeSpan.FromMinutes(minutes) });
    o.AddPolicy("enquiry", c => PerVisitor(c, 8, 10));
    o.AddPolicy("login", c => PerVisitor(c, 5, 15));
});

var app = builder.Build();
using (var scope = app.Services.CreateScope()) scope.ServiceProvider.GetRequiredService<Database>().Database.Migrate();

app.UseExceptionHandler();
app.UseStatusCodePages();
// Pictures posted in the admin panel. Their names are random and never used twice.
var uploads = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "wwwroot", "uploads")).FullName;
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new PhysicalFileProvider(uploads),
    RequestPath = "/uploads",
    OnPrepareResponse = c =>
    {
        c.Context.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
        c.Context.Response.Headers.XContentTypeOptions = "nosniff";
    },
});
app.Use(async (context, next) =>
{
    var given = Encoding.UTF8.GetBytes(context.Request.Headers["X-Site-Key"].ToString());
    if (context.Request.Path.StartsWithSegments("/api") && !CryptographicOperations.FixedTimeEquals(given, siteKey))
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }
    await next();
});
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/health", () => "ok");

app.MapPost("/api/enquiries", async (NewEnquiry input, Database db) =>
{
    // The hidden field was filled in, so this is an automatic form filler: answer as usual, save nothing.
    if (!string.IsNullOrEmpty(input.Website)) return Results.Accepted();
    db.Enquiries.Add(input.ToEnquiry(DateTime.UtcNow));
    await db.SaveChangesAsync();
    return Results.Accepted();
}).RequireRateLimiting("enquiry");

app.MapPost("/api/auth/login", (Login input) =>
{
    var hasher = new PasswordHasher<string>();
    // Both are always checked, so the time taken does not show which one was wrong.
    var password = hasher.VerifyHashedPassword("", adminHash, input.Password) != PasswordVerificationResult.Failed;
    var name = CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(input.Username), Encoding.UTF8.GetBytes(adminName));
    if (!(name & password)) return Results.Unauthorized();
    var expires = DateTime.UtcNow.AddHours(8);
    var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
    {
        Issuer = "idara-api",
        Audience = "idara-admin",
        Expires = expires,
        Claims = new Dictionary<string, object> { ["sub"] = adminName },
        SigningCredentials = new(signingKey, SecurityAlgorithms.HmacSha256),
    });
    return Results.Ok(new { token, expires });
}).RequireRateLimiting("login");

var admin = app.MapGroup("/api/enquiries").RequireAuthorization();

admin.MapGet("/", async (Database db, [FromQuery(Name = "type")] string? typeName, [FromQuery(Name = "status")] string? statusName, int page = 1) =>
{
    // Read by hand because query values are matched by exact case otherwise
    EnquiryType? type = Enum.TryParse<EnquiryType>(typeName, true, out var t) ? t : null;
    EnquiryStatus? status = Enum.TryParse<EnquiryStatus>(statusName, true, out var s) ? s : null;
    const int size = 25;
    var matching = db.Enquiries.AsNoTracking().Where(e => (type == null || e.Type == type) && (status == null || e.Status == status));
    var items = await matching.OrderByDescending(e => e.Id).Skip((Math.Clamp(page, 1, 100_000) - 1) * size).Take(size).ToListAsync();
    var waiting = await db.Enquiries.Where(e => e.Status == EnquiryStatus.New).GroupBy(e => e.Type).Select(g => new { type = g.Key, count = g.Count() }).ToListAsync();
    return new { items, total = await matching.CountAsync(), size, waiting };
});

admin.MapPatch("/{id:int}", async (int id, EnquiryChange change, Database db) =>
{
    if (await db.Enquiries.FindAsync(id) is not { } enquiry) return Results.NotFound();
    enquiry.Status = change.Status;
    enquiry.Note = change.Note?.Trim();
    await db.SaveChangesAsync();
    return Results.NoContent();
});

admin.MapDelete("/{id:int}", async (int id, Database db) =>
    await db.Enquiries.Where(e => e.Id == id).ExecuteDeleteAsync() == 0 ? Results.NotFound() : Results.NoContent());

app.MapPosts(uploads);

app.Run();
return 0;

static string? ReadPasswordHash()
{
    Console.Error.Write("New admin password (at least 12 characters): ");
    var typed = Console.ReadLine() ?? "";
    if (typed.Length >= 12) return new PasswordHasher<string>().HashPassword("", typed);
    Console.Error.WriteLine("Too short.");
    return null;
}
