using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Idara.Api;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.IdentityModel.Tokens;

// dotnet run -- server-settings   prints every setting the server needs, with new random keys
if (args is ["server-settings"])
{
    static string Key() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
    var siteKeyValue = Key();
    Console.WriteLine($"""

        API (api.idaratulkhalil.org):
        ASPNETCORE_ENVIRONMENT = Production
        ConnectionStrings__Default = Server=localhost;Port=3306;Database=DATABASE_NAME;User=DATABASE_USER;Password=DATABASE_PASSWORD;
        SiteKey = {siteKeyValue}
        Jwt__Key = {Key()}
        Setup__Key = {Key()}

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

builder.Services.AddDbContext<Database>(o => o.UseMySql(Required("ConnectionStrings:Default"), new MariaDbServerVersion(new Version(10, 4, 32)), sql => sql.EnableRetryOnFailure()));
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(System.Text.Json.JsonNamingPolicy.CamelCase, allowIntegerValues: false)));
builder.Services.Configure<RouteHandlerOptions>(o => o.ThrowOnBadRequest = false);
builder.Services.AddValidation();
builder.Services.AddProblemDetails();
builder.Services.AddAccounts(signingKey);
// Only the website's server can call the API (see the key check below), so its X-Client-Ip can be trusted here.
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    static RateLimitPartition<string> PerVisitor(HttpContext c, int limit, int minutes) => RateLimitPartition.GetFixedWindowLimiter(
        c.Request.Headers["X-Client-Ip"].ToString(), _ => new() { PermitLimit = limit, Window = TimeSpan.FromMinutes(minutes) });
    o.AddPolicy("enquiry", c => PerVisitor(c, 8, 10));
    o.AddPolicy("login", c => PerVisitor(c, 10, 15));
});

var app = builder.Build();
using (var scope = app.Services.CreateScope()) scope.ServiceProvider.GetRequiredService<Database>().Database.Migrate();

app.UseExceptionHandler();
app.UseStatusCodePages();
// Pictures posted in the admin panel. Their names are random and never used twice.
var uploads = new Uploads(Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "wwwroot", "uploads")).FullName, app.Logger);
app.UseStaticFiles(new StaticFileOptions
{
    FileProvider = new PhysicalFileProvider(uploads.Folder),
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

app.MapAccount(signingKey, config["Setup:Key"]?.Trim(), uploads);
app.MapRoles();
app.MapDashboard();

var admin = app.MapGroup("/api/enquiries").RequireAuthorization(nameof(Permission.Messages));

static IQueryable<Enquiry> Matching(Database db, string? typeName, string? statusName, string? search)
{
    // Read by hand because query values are matched by exact case otherwise
    EnquiryType? type = Enum.TryParse<EnquiryType>(typeName, true, out var t) ? t : null;
    EnquiryStatus? status = Enum.TryParse<EnquiryStatus>(statusName, true, out var s) ? s : null;
    var found = db.Enquiries.AsNoTracking().Where(e => (type == null || e.Type == type) && (status == null || e.Status == status));
    if (search?.Trim() is { Length: > 0 } q)
        found = found.Where(e => e.Name.Contains(q) || e.Phone.Contains(q) || e.City!.Contains(q) || e.Details!.Contains(q) || e.Note!.Contains(q));
    return found.OrderByDescending(e => e.Id);
}

admin.MapGet("/", async (Database db, string? type, string? status, string? q, int page = 1) =>
{
    const int size = 20;
    var matching = Matching(db, type, status, q);
    var items = await matching.Skip((Math.Clamp(page, 1, 100_000) - 1) * size).Take(size).ToListAsync();
    var waiting = await db.Enquiries.Where(e => e.Status == EnquiryStatus.New).GroupBy(e => e.Type).Select(g => new { type = g.Key, count = g.Count() }).ToListAsync();
    return new { items, total = await matching.CountAsync(), size, waiting };
});

// Everything that matches, for the Excel file
admin.MapGet("/all", (Database db, string? type, string? status, string? q) => Matching(db, type, status, q).Take(20_000).ToListAsync());

admin.MapPatch("/{id:int}", async (int id, EnquiryChange change, Database db) =>
{
    if (await db.Enquiries.FindAsync(id) is not { } enquiry) return Results.NotFound();
    enquiry.Status = change.Status;
    enquiry.Note = change.Note?.Trim();
    await db.SaveChangesAsync();
    return Results.NoContent();
});

admin.MapDelete("/{id:int}", async (int id, Database db) =>
    await db.Enquiries.Where(e => e.Id == id).ExecuteDeleteAsync() == 0 ? Results.NotFound() : Results.NoContent())
    .RequireAuthorization(nameof(Permission.DeleteMessages));

app.MapPosts(uploads);

app.Run();
return 0;
