using Microsoft.EntityFrameworkCore;
using Triway.Pay.Modules.Identity.Domain;
using Triway.Pay.Modules.Payments.Domain;

namespace Triway.Pay.Modules.Payments.Persistence;

public sealed class PaymentsDbContext(DbContextOptions<PaymentsDbContext> options) : DbContext(options)
{
    internal DbSet<PaymentRow> Payments => Set<PaymentRow>();
    internal DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<TenantRow>(tenant =>
        {
            tenant.ToTable("tenants");
            tenant.HasKey(row => row.Id);
            tenant.Property(row => row.Id).HasColumnName("id").ValueGeneratedNever();
            tenant.Property(row => row.Status).HasColumnName("status").HasConversion<string>();
            tenant.Property(row => row.Plan).HasColumnName("plan");
        });

        modelBuilder.Entity<PaymentRow>(payment =>
        {
            payment.ToTable("payments", table => table.HasCheckConstraint("ck_payments_positive_amount", "amount_minor > 0"));
            payment.HasKey(row => new { row.TenantId, row.Id });
            payment.Property(row => row.TenantId).HasColumnName("tenant_id");
            payment.Property(row => row.Id).HasColumnName("id");
            payment.Property(row => row.AmountMinor).HasColumnName("amount_minor");
            payment.Property(row => row.Currency).HasColumnName("currency").HasMaxLength(3);
            payment.Property(row => row.State).HasColumnName("state").HasConversion<string>();
            payment.Property(row => row.Version).HasColumnName("version").IsConcurrencyToken();
            payment.Property(row => row.MerchantReference).HasColumnName("merchant_ref");
            payment.HasOne<TenantRow>().WithMany().HasForeignKey(row => row.TenantId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<IdempotencyRecord>(record =>
        {
            record.ToTable("idempotency_records");
            record.HasKey(row => new { row.TenantId, row.Operation, row.KeyDigest })
                .HasName("pk_idempotency_records");
            record.Property(row => row.TenantId).HasColumnName("tenant_id");
            record.Property(row => row.Operation).HasColumnName("operation");
            record.Property(row => row.KeyDigest).HasColumnName("key_digest");
            record.Property(row => row.RequestDigest).HasColumnName("request_digest");
            record.Property(row => row.ResponseRef).HasColumnName("response_ref");
            record.Property(row => row.Status).HasColumnName("status");
            record.Property(row => row.ExpiresAt).HasColumnName("expires_at").HasColumnType("timestamp with time zone");
            record.HasOne<PaymentRow>().WithMany().HasForeignKey(row => new { row.TenantId, row.ResponseRef })
                .HasConstraintName("fk_idempotency_records_payments").OnDelete(DeleteBehavior.Restrict);
        });
    }
}

internal sealed class TenantRow
{
    public Guid Id { get; init; }
    public TenantStatus Status { get; init; }
    public required string Plan { get; init; }
}

internal sealed class PaymentRow
{
    public Guid TenantId { get; init; }
    public Guid Id { get; init; }
    public long AmountMinor { get; init; }
    public required string Currency { get; init; }
    public PaymentState State { get; init; }
    public long Version { get; init; }
    public string? MerchantReference { get; init; }
}

internal sealed class IdempotencyRecord
{
    public Guid TenantId { get; init; }
    public required string Operation { get; init; }
    public required byte[] KeyDigest { get; init; }
    public required byte[] RequestDigest { get; init; }
    public Guid ResponseRef { get; init; }
    public required string Status { get; init; }
    public DateTimeOffset ExpiresAt { get; init; }
}
