using System.Security.Claims;
using Microsoft.EntityFrameworkCore;

namespace Idara.Api;

public static class Dashboard
{
    /// <summary>The numbers on the first page of the admin panel. Parts the person may not open are left out.</summary>
    public static void MapDashboard(this WebApplication app) => app.MapGet("/api/admin/dashboard", async (Database db, ClaimsPrincipal user) =>
    {
        var (news, gallery) = (user.Can(Permission.News), user.Can(Permission.Gallery));
        var month = DateTime.UtcNow.AddDays(-30);
        return new
        {
            messages = !user.Can(Permission.Messages) ? null : new
            {
                statuses = await db.Enquiries.GroupBy(e => e.Status).Select(g => new { status = g.Key, count = g.Count() }).ToListAsync(),
                types = await db.Enquiries.GroupBy(e => e.Type).Select(g => new { type = g.Key, count = g.Count() }).ToListAsync(),
                month = await db.Enquiries.CountAsync(e => e.CreatedAt >= month),
                latest = await db.Enquiries.AsNoTracking().OrderByDescending(e => e.Id).Take(6).ToListAsync(),
            },
            posts = await db.Posts.Where(p => p.Kind == PostKind.News ? news : gallery).GroupBy(p => p.Kind)
                .Select(g => new { kind = g.Key, count = g.Count(), hidden = g.Count(p => !p.Published) }).ToListAsync(),
            users = user.Can(Permission.Users) ? await db.Admins.CountAsync() : (int?)null,
        };
    }).RequireAuthorization();
}
