using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;

namespace Idara.Api;

/// <summary>What a role may open or do. The numbers are stored, so never change them. Everyone can open the dashboard.</summary>
public enum Permission { Messages = 1, News = 2, Gallery = 4, Users = 8, DeleteMessages = 16, DeletePosts = 32, DeleteUsers = 64 }

/// <summary>Made and changed by the super admin. Rank 1 is the super admin; a bigger number is a lower rank.</summary>
public class Role
{
    /// <summary>The role that can do everything and can never be changed or deleted.</summary>
    public const int SuperId = 1;

    public int Id { get; set; }
    [MaxLength(60)] public required string Name { get; set; }
    public int Rank { get; set; }
    /// <summary>The permissions added together.</summary>
    public int Permissions { get; set; }

    public bool IsSuper => Id == SuperId;
    public bool Can(Permission p) => IsSuper || (Permissions & (int)p) != 0;
    public IEnumerable<Permission> List() => Enum.GetValues<Permission>().Where(Can);

    /// <summary>
    /// Whether people with this role may give the other role to someone, or change someone who has it.
    /// It must be lower and may not allow anything they cannot do themselves.
    /// </summary>
    public bool IsAbove(Role other) => IsSuper || (other.Rank > Rank && !other.List().Any(p => !Can(p)));

    public object View() => new { Id, Name, Rank, can = List() };

    public static void Configure(ModelBuilder model) => model.Entity<Role>(e =>
    {
        e.ToTable("Roles").HasIndex(x => x.Name).IsUnique();
        e.HasData(
            new Role { Id = SuperId, Name = "Super admin", Rank = 1, Permissions = 127 },
            new Role { Id = 2, Name = "Admin", Rank = 2, Permissions = 127 },
            new Role { Id = 3, Name = "Manager", Rank = 3, Permissions = 1 + 2 + 4 + 16 + 32 },
            new Role { Id = 4, Name = "Editor", Rank = 4, Permissions = 2 + 4 + 32 },
            new Role { Id = 5, Name = "Office", Rank = 4, Permissions = 1 + 16 });
    });
}

public record RoleInput([property: Required, StringLength(60)] string Name, [property: Range(2, 99)] int Rank, [property: Required, MaxLength(20)] List<Permission> Can)
{
    public int Sum()
    {
        var all = Can.Aggregate(0, (sum, p) => sum | (int)p);
        // Deleting is of no use without the page it is on.
        if (Can.Contains(Permission.DeleteMessages)) all |= (int)Permission.Messages;
        if (Can.Contains(Permission.DeleteUsers)) all |= (int)Permission.Users;
        return all;
    }
}

public static class Roles
{
    public static bool Can(this ClaimsPrincipal user, Permission p) => user.HasClaim("can", p.ToString());

    public static void MapRoles(this WebApplication app)
    {
        var roles = app.MapGroup("/api/admin/roles").RequireAuthorization(nameof(Permission.Users));

        roles.MapGet("/", async (Database db, ClaimsPrincipal user) =>
        {
            var mine = (await Account.Me(db, user)).Role;
            var people = await db.Admins.GroupBy(a => a.RoleId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count);
            // give: whether this person may give the role to someone
            return (await db.Roles.AsNoTracking().OrderBy(r => r.Rank).ThenBy(r => r.Id).ToListAsync())
                .Select(r => new { r.Id, r.Name, r.Rank, can = r.List(), users = people.GetValueOrDefault(r.Id), give = mine.IsAbove(r) });
        });

        var super = roles.MapGroup("").RequireAuthorization("super");

        super.MapPost("/", async (RoleInput input, Database db) =>
        {
            var role = new Role { Name = "" };
            db.Roles.Add(role);
            return await Save(db, role, input);
        });

        super.MapPut("/{id:int}", async (int id, RoleInput input, Database db) =>
            await db.Roles.FindAsync(id) is not { } role ? Results.NotFound()
            : role.IsSuper ? Results.Problem("The super admin role cannot be changed.", statusCode: 400)
            : await Save(db, role, input));

        super.MapDelete("/{id:int}", async (int id, Database db) =>
        {
            if (await db.Roles.FindAsync(id) is not { } role) return Results.NotFound();
            if (role.IsSuper) return Results.Problem("The super admin role cannot be deleted.", statusCode: 400);
            if (await db.Admins.AnyAsync(a => a.RoleId == id)) return Results.Problem("Someone still has this role. Give them another role first.", statusCode: 400);
            db.Roles.Remove(role);
            await db.SaveChangesAsync();
            return Results.NoContent();
        });
    }

    static async Task<IResult> Save(Database db, Role role, RoleInput input)
    {
        (role.Name, role.Rank, role.Permissions) = (input.Name.Trim(), input.Rank, input.Sum());
        if (role.Name == "") return Results.Problem("A name is needed.", statusCode: 400);
        if (await db.Roles.AnyAsync(r => r.Name == role.Name && r.Id != role.Id)) return Results.Problem("There is already a role with this name.", statusCode: 400);
        await db.SaveChangesAsync();
        return Results.Ok(new { role.Id });
    }
}
