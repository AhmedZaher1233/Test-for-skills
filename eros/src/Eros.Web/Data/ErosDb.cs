using Eros.Web.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Eros.Web.Data;

public class ErosDb(DbContextOptions<ErosDb> options) : DbContext(options)
{
    public DbSet<Department> Departments => Set<Department>();
    public DbSet<User> Users => Set<User>();
    public DbSet<LeaveBalance> LeaveBalances => Set<LeaveBalance>();
    public DbSet<Request> Requests => Set<Request>();
    public DbSet<LeaveDetail> LeaveDetails => Set<LeaveDetail>();
    public DbSet<OrderDetail> OrderDetails => Set<OrderDetail>();
    public DbSet<OrderLine> OrderLines => Set<OrderLine>();
    public DbSet<DocumentDetail> DocumentDetails => Set<DocumentDetail>();
    public DbSet<CatalogItem> CatalogItems => Set<CatalogItem>();
    public DbSet<Holiday> Holidays => Set<Holiday>();
    public DbSet<Attachment> Attachments => Set<Attachment>();
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<EmailMessage> EmailOutbox => Set<EmailMessage>();
    public DbSet<UserSession> Sessions => Set<UserSession>();
    public DbSet<NumberSequence> Sequences => Set<NumberSequence>();

    protected override void ConfigureConventions(ModelConfigurationBuilder b)
    {
        // Money and day counts are stored as integer hundredths (piastres / hundredths of a day) — never floating point.
        b.Properties<decimal>().HaveConversion<HundredthsConverter>();
        b.Properties<DateTime>().HaveConversion<UtcConverter>();
        b.Properties<DateTime?>().HaveConversion<NullableUtcConverter>();
        b.Properties<Enum>().HaveConversion<string>().HaveMaxLength(40);
    }

    protected override void OnModelCreating(ModelBuilder m)
    {
        m.Entity<User>(e =>
        {
            e.HasIndex(x => x.Email).IsUnique();
            e.HasIndex(x => x.EmployeeNo).IsUnique();
            e.HasOne(x => x.Manager).WithMany().HasForeignKey(x => x.ManagerId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Department).WithMany().HasForeignKey(x => x.DepartmentId);
        });

        m.Entity<LeaveBalance>().HasIndex(x => new { x.UserId, x.Year, x.LeaveType }).IsUnique();

        m.Entity<Request>(e =>
        {
            e.HasIndex(x => x.RequestNo).IsUnique();
            e.HasIndex(x => new { x.OwnerId, x.Status });
            e.HasIndex(x => x.Status);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasOne(x => x.Owner).WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.CurrentApprover).WithMany().HasForeignKey(x => x.CurrentApproverId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Leave).WithOne().HasForeignKey<LeaveDetail>(x => x.RequestId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Order).WithOne().HasForeignKey<OrderDetail>(x => x.RequestId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Document).WithOne().HasForeignKey<DocumentDetail>(x => x.RequestId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Lines).WithOne().HasForeignKey(x => x.RequestId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Attachments).WithOne(x => x.Request).HasForeignKey(x => x.RequestId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(x => x.Audit).WithOne().HasForeignKey(x => x.RequestId).OnDelete(DeleteBehavior.Cascade);
        });

        m.Entity<LeaveDetail>().HasKey(x => x.RequestId);
        m.Entity<OrderDetail>().HasKey(x => x.RequestId);
        m.Entity<DocumentDetail>().HasKey(x => x.RequestId);
        m.Entity<OrderLine>().HasOne(x => x.CatalogItem).WithMany().HasForeignKey(x => x.CatalogItemId).OnDelete(DeleteBehavior.Restrict);
        m.Entity<CatalogItem>().HasIndex(x => x.Code).IsUnique();
        m.Entity<Holiday>().HasIndex(x => x.Date).IsUnique();
        m.Entity<AuditEntry>().HasOne(x => x.Actor).WithMany().HasForeignKey(x => x.ActorId).OnDelete(DeleteBehavior.Restrict);
        m.Entity<Notification>(e =>
        {
            e.HasIndex(x => new { x.UserId, x.Read });
            e.HasOne(x => x.Request).WithMany().HasForeignKey(x => x.RequestId).OnDelete(DeleteBehavior.Cascade);
        });
        m.Entity<UserSession>().HasKey(x => x.Id);
        m.Entity<NumberSequence>().HasKey(x => new { x.Prefix, x.Year });
    }

    private sealed class HundredthsConverter() : ValueConverter<decimal, long>(
        v => (long)decimal.Round(v * 100m, 0, MidpointRounding.AwayFromZero),
        v => v / 100m);

    private sealed class UtcConverter() : ValueConverter<DateTime, DateTime>(
        v => v.Kind == DateTimeKind.Utc ? v : v.ToUniversalTime(),
        v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

    private sealed class NullableUtcConverter() : ValueConverter<DateTime?, DateTime?>(
        v => v.HasValue ? (v.Value.Kind == DateTimeKind.Utc ? v.Value : v.Value.ToUniversalTime()) : v,
        v => v.HasValue ? DateTime.SpecifyKind(v.Value, DateTimeKind.Utc) : v);
}
