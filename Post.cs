using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Idara.Api;

public enum PostKind { News, Photo, Poster }

/// <summary>News, or pictures for the gallery, written in the admin panel and shown on the website.</summary>
public class Post
{
    public int Id { get; set; }
    public PostKind Kind { get; set; }
    /// <summary>Hidden from the website until it is published.</summary>
    public bool Published { get; set; }
    public DateOnly? Date { get; set; }
    /// <summary>English and Urdu. One of the two titles may be empty; the website then shows the other.</summary>
    [MaxLength(200)] public required string Title { get; set; }
    [MaxLength(200)] public required string TitleUr { get; set; }
    [MaxLength(10000)] public required string Text { get; set; }
    [MaxLength(10000)] public required string TextUr { get; set; }
    /// <summary>A video or page to open from the post.</summary>
    [MaxLength(500)] public string? Link { get; set; }
    public List<Picture> Pictures { get; set; } = [];

    public static void Configure(ModelBuilder model) => model.Entity<Post>(e =>
    {
        e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
        // Two long varchar columns would not fit in one MySQL row
        e.Property(x => x.Text).HasColumnType("longtext");
        e.Property(x => x.TextUr).HasColumnType("longtext");
        e.Property(x => x.Pictures).HasColumnType("longtext").HasConversion(
            v => JsonSerializer.Serialize(v, JsonSerializerOptions.Web),
            v => JsonSerializer.Deserialize<List<Picture>>(v, JsonSerializerOptions.Web)!,
            new Microsoft.EntityFrameworkCore.ChangeTracking.ValueComparer<List<Picture>>((a, b) => a!.SequenceEqual(b!), v => v.Count, v => v.ToList()));
        e.HasIndex(x => new { x.Kind, x.Published, x.Date });
    });
}

/// <summary>Src is a file uploaded here (/uploads/…) or one that is part of the website (/img/…).</summary>
public record Picture(
    [property: Required, RegularExpression(@"^/(uploads/[0-9a-f]{32}|img/[\w-]+)\.jpg$")] string Src,
    [property: Range(1, 10000)] int Width,
    [property: Range(1, 10000)] int Height);

public record PostInput(
    [property: Required] PostKind? Kind,
    bool Published,
    DateOnly? Date,
    [property: StringLength(200)] string? Title,
    [property: StringLength(200)] string? TitleUr,
    [property: StringLength(10000)] string? Text,
    [property: StringLength(10000)] string? TextUr,
    [property: StringLength(500), RegularExpression(@"^(https://|/(?!/))\S+$")] string? Link,
    [property: Required, MaxLength(30)] List<Picture> Pictures)
{
    public string? Problem() =>
        string.IsNullOrWhiteSpace(Title) && string.IsNullOrWhiteSpace(TitleUr) ? "A title is needed."
        : Kind != PostKind.News && Pictures.Count == 0 ? "At least one picture is needed."
        : null;

    public Post Fill(Post post)
    {
        (post.Kind, post.Published, post.Date) = (Kind!.Value, Published, Date);
        (post.Title, post.TitleUr, post.Text, post.TextUr) = (Clean(Title), Clean(TitleUr), Clean(Text), Clean(TextUr));
        (post.Link, post.Pictures) = (Clean(Link) is { Length: > 0 } link ? link : null, Pictures);
        return post;
    }
    static string Clean(string? text) => text?.Trim() ?? "";
}

public record PostShown(bool Published);

public static class Posts
{
    public static void MapPosts(this WebApplication app, Uploads uploads)
    {
        // For the website
        app.MapGet("/api/posts", (Database db, string? kind, int page = 1, int size = 12) =>
            List(db.Posts.Where(p => p.Published), kind, page, size));
        app.MapGet("/api/posts/{id:int}", async (int id, Database db) =>
            await db.Posts.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id && p.Published) is { } post ? Results.Ok(post) : Results.NotFound());

        // For the admin panel, with drafts
        var admin = app.MapGroup("/api/admin").RequireAuthorization("posts");
        static bool May(ClaimsPrincipal user, PostKind kind) => user.Can(kind == PostKind.News ? Permission.News : Permission.Gallery);
        var forbidden = Results.StatusCode(403);
        admin.MapGet("/posts", async (Database db, ClaimsPrincipal user, string? kind, string? q, int page = 1) =>
            Enum.TryParse<PostKind>(kind, true, out var asked) && !May(user, asked) ? forbidden : await List(q?.Trim() is { Length: > 0 } s ? db.Posts.Where(p => p.Title.Contains(s) || p.TitleUr.Contains(s) || p.Text.Contains(s) || p.TextUr.Contains(s)) : db.Posts, kind, page, 20));
        admin.MapGet("/posts/{id:int}", async (int id, Database db, ClaimsPrincipal user) =>
            await db.Posts.FindAsync(id) is not { } post ? Results.NotFound() : May(user, post.Kind) ? Results.Ok(post) : forbidden);

        admin.MapPost("/posts", async (PostInput input, Database db, ClaimsPrincipal user) =>
        {
            if (input.Problem() is { } problem) return Results.Problem(problem, statusCode: 400);
            if (!May(user, input.Kind!.Value)) return forbidden;
            var post = input.Fill(new() { Title = "", TitleUr = "", Text = "", TextUr = "" });
            db.Posts.Add(post);
            await db.SaveChangesAsync();
            return Results.Ok(new { post.Id });
        });

        admin.MapPut("/posts/{id:int}", async (int id, PostInput input, Database db, ClaimsPrincipal user) =>
        {
            if (input.Problem() is { } problem) return Results.Problem(problem, statusCode: 400);
            if (await db.Posts.FindAsync(id) is not { } post) return Results.NotFound();
            if (!May(user, post.Kind) || !May(user, input.Kind!.Value)) return forbidden;
            var before = post.Pictures.ToList();
            input.Fill(post);
            await db.SaveChangesAsync();
            DeleteFiles(before.Except(post.Pictures));
            return Results.Ok(new { post.Id });
        });

        admin.MapDelete("/posts/{id:int}", async (int id, Database db, ClaimsPrincipal user) =>
        {
            if (await db.Posts.FindAsync(id) is not { } post) return Results.NotFound();
            if (!May(user, post.Kind)) return forbidden;
            db.Posts.Remove(post);
            await db.SaveChangesAsync();
            DeleteFiles(post.Pictures);
            return Results.NoContent();
        }).RequireAuthorization(nameof(Permission.DeletePosts));

        admin.MapPatch("/posts/{id:int}", async (int id, PostShown input, Database db, ClaimsPrincipal user) =>
        {
            if (await db.Posts.FindAsync(id) is not { } post) return Results.NotFound();
            if (!May(user, post.Kind)) return forbidden;
            post.Published = input.Published;
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        admin.MapPost("/pictures", async (HttpRequest request, CancellationToken stop) =>
        {
            var (src, refusal) = await uploads.Save(request, stop);
            return src == null ? refusal! : Results.Ok(new { src });
        });

        void DeleteFiles(IEnumerable<Picture> pictures)
        {
            foreach (var p in pictures) uploads.Delete(p.Src);
        }
    }

    static async Task<IResult> List(IQueryable<Post> posts, string? kindName, int page, int size)
    {
        if (!Enum.TryParse<PostKind>(kindName, true, out var kind)) return Results.Problem("Unknown kind.", statusCode: 400);
        size = Math.Clamp(size, 1, 100);
        var matching = posts.AsNoTracking().Where(p => p.Kind == kind);
        // Posts without a date come last.
        var items = await matching.OrderByDescending(p => p.Date).ThenByDescending(p => p.Id)
            .Skip((Math.Clamp(page, 1, 100_000) - 1) * size).Take(size).ToListAsync();
        return Results.Ok(new { items, total = await matching.CountAsync(), size });
    }
}

/// <param name="folder">Served as /uploads. A deploy never touches it.</param>
public class Uploads(string folder, ILogger log)
{
    const long Max = 5 * 1024 * 1024;
    public string Folder => folder;

    /// <summary>The body is one JPEG. The admin panel turns every picture into a JPEG of a sensible size first.</summary>
    public async Task<(string? Src, IResult? Refusal)> Save(HttpRequest request, CancellationToken stop)
    {
        if (request.ContentLength > Max) return (null, Results.StatusCode(413));
        var bytes = new MemoryStream();
        var part = new byte[81920];
        for (int n; (n = await request.Body.ReadAsync(part, stop)) > 0;)
        {
            bytes.Write(part, 0, n);
            if (bytes.Length > Max) return (null, Results.StatusCode(413));
        }
        var content = bytes.ToArray();
        if (content is not [0xFF, 0xD8, 0xFF, ..]) return (null, Results.Problem("Not a JPEG picture.", statusCode: 400));
        // A new random name, so an upload can neither replace a file nor choose its folder or type.
        var name = $"{Guid.NewGuid():N}.jpg";
        await File.WriteAllBytesAsync(Path.Combine(folder, name), content, stop);
        return ($"/uploads/{name}", null);
    }

    public void Delete(string? src)
    {
        if (src?.StartsWith("/uploads/") != true) return;
        // The change is already saved; a file that stays behind does no harm.
        try { File.Delete(Path.Combine(folder, Path.GetFileName(src))); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.LogWarning(e, "Could not delete {Picture}", src); }
    }
}
