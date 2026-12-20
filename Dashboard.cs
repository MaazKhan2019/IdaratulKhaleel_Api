using System.Security.Claims;
using Microsoft.EntityFrameworkCore;

namespace Idara.Api;

public static class Dashboard
{
    /// <summary>The numbers on the first page of the admin panel. Parts the person may not open are null.</summary>
    public static void MapDashboard(this WebApplication app) => app.MapGet("/api/admin/dashboard", async (Database db, ClaimsPrincipal user) =>
    {
        var role = Enum.Parse<Role>(user.FindFirstValue("role")!);
        var month = DateTime.UtcNow.AddDays(-30);
        return new
        {
            messages = role == Role.Editor ? null : new
            {
                statuses = await db.Enquiries.GroupBy(e => e.Status).Select(g => new { status = g.Key, count = g.Count() }).ToListAsync(),
                types = await db.Enquiries.GroupBy(e => e.Type).Select(g => new { type = g.Key, count = g.Count() }).ToListAsync(),
                month = await db.Enquiries.CountAsync(e => e.CreatedAt >= month),
                latest = await db.Enquiries.AsNoTracking().OrderByDescending(e => e.Id).Take(6).ToListAsync(),
            },
            posts = role == Role.Office ? null : await db.Posts.GroupBy(p => p.Kind)
                .Select(g => new { kind = g.Key, count = g.Count(), hidden = g.Count(p => !p.Published) }).ToListAsync(),
            users = role == Role.Super ? await db.Admins.CountAsync() : (int?)null,
        };
    }).RequireAuthorization();
}
