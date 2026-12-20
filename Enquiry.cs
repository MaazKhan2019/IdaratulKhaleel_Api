using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace Idara.Api;

public enum EnquiryType { Volunteer, Admission, Help, Message, Donation }
public enum EnquiryStatus { New, Contacted, Done }

/// <summary>One form sent from the website.</summary>
public class Enquiry
{
    public int Id { get; set; }
    public EnquiryType Type { get; set; }
    public EnquiryStatus Status { get; set; }
    public DateTime CreatedAt { get; set; }
    [MaxLength(100)] public required string Name { get; set; }
    [MaxLength(25)] public required string Phone { get; set; }
    [MaxLength(100)] public string? City { get; set; }
    [MaxLength(2000)] public string? Details { get; set; }
    [MaxLength(60)] public string? Purpose { get; set; }
    /// <summary>Rupees the person said they want to give. It is a request, not a received payment.</summary>
    [Precision(12, 0)] public decimal? Amount { get; set; }
    /// <summary>Written by the office, never shown on the website.</summary>
    [MaxLength(1000)] public string? Note { get; set; }
}

public record NewEnquiry(
    [property: Required] EnquiryType? Type,
    [property: Required, StringLength(100, MinimumLength = 2)] string Name,
    [property: Required, RegularExpression(@"^(?=(?:\D*\d){7,15}\D*$)[+\d ()\-]{7,25}$")] string Phone,
    [property: StringLength(100)] string? City,
    [property: StringLength(2000)] string? Details,
    [property: StringLength(60)] string? Purpose,
    [property: Range(1, 100_000_000)] decimal? Amount,
    string? Website)
{
    public Enquiry ToEnquiry(DateTime now) => new()
    {
        Type = Type!.Value, CreatedAt = now, Name = Name.Trim(), Phone = Phone.Trim(),
        City = Clean(City), Details = Clean(Details), Purpose = Clean(Purpose), Amount = Amount,
    };
    static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}

public record EnquiryChange(EnquiryStatus Status, [property: StringLength(1000)] string? Note);

public class Database(DbContextOptions<Database> options) : DbContext(options)
{
    public DbSet<Enquiry> Enquiries => Set<Enquiry>();
    public DbSet<Post> Posts => Set<Post>();
    public DbSet<AdminAccount> Admins => Set<AdminAccount>();
    public DbSet<Role> Roles => Set<Role>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        Post.Configure(model);
        AdminAccount.Configure(model);
        Role.Configure(model);
        model.Entity<Enquiry>(e =>
        {
            e.Property(x => x.Type).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.CreatedAt).HasConversion(v => v, v => DateTime.SpecifyKind(v, DateTimeKind.Utc));
            e.HasIndex(x => new { x.Status, x.Type });
        });
    }
}
