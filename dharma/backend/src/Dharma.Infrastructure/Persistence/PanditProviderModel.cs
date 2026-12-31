using Dharma.Pandit.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dharma.Infrastructure.Persistence;

// Internal: no other project can receive one of these records, only the snapshots of the store.

/// <summary>V1 knows only one person. Another kind needs a migration that extends the check, and rules of its own.</summary>
internal enum ServiceProviderKind { Individual = 1 }

/// <summary>What a partner organisation is for Pandit services, as <c>food_businesses</c> is for food. The names and members belong to Identity.</summary>
internal sealed class ServiceProviderRecord
{
    public Guid OrganizationId { get; set; }
    public ServiceProviderKind Kind { get; set; }
    public ProviderStatus Status { get; set; }
    public DateTimeOffset? DeactivatedAtUtc { get; set; }
    public Guid? DeactivatedByUserId { get; set; }
    public string? DeactivationReasonCode { get; set; }
    public string? DeactivationNote { get; set; }
    public Guid CreatedByUserId { get; set; }
    public long Version { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

/// <summary>One step of a verification. Append-only.</summary>
internal sealed class PanditVerificationRecord
{
    public Guid Id { get; set; }
    public Guid PanditId { get; set; }
    public int Number { get; set; }
    public VerificationStatus? FromStatus { get; set; }
    public VerificationStatus ToStatus { get; set; }
    public string? ReasonCode { get; set; }
    public string? Note { get; set; }
    public Guid DecidedByUserId { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
}

/// <summary>Whether one check was passed. Append-only. There is deliberately no column for a document, its kind or its number.</summary>
internal sealed class PanditVerificationCheckRecord
{
    public Guid VerificationId { get; set; }
    public string CheckCode { get; set; } = string.Empty;
    public bool Passed { get; set; }
}

/// <summary>The <c>Idempotency-Key</c> of a creation, as hashes. Append-only, and kept as long as the Pandit.</summary>
internal sealed class PanditCreationRequestRecord
{
    public string RequestKey { get; set; } = string.Empty;
    public string RequestFingerprint { get; set; } = string.Empty;
    public Guid PanditId { get; set; }
    public Guid CreatedByUserId { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
}

/// <summary>
/// The mapping of Pandit providers. Statuses are stored as text and compared byte by byte in the checks. MySQL accepts a check whose result is
/// NULL, so columns that may be empty are compared with IS NULL first.
/// </summary>
internal static class PanditProviderModel
{
    public static void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ServiceProviderRecord>(entity =>
        {
            entity.ToTable("service_providers", table =>
            {
                table.HasCheckConstraint("CK_service_providers_kind", "CAST(`Kind` AS BINARY) = 'Individual'");
                table.HasCheckConstraint("CK_service_providers_status", "CAST(`Status` AS BINARY) IN ('Inactive', 'Active')");
                table.HasCheckConstraint("CK_service_providers_deactivation",
                    "(`DeactivatedAtUtc` IS NULL) = (`DeactivatedByUserId` IS NULL) AND (`DeactivatedAtUtc` IS NULL) = (`DeactivationReasonCode` IS NULL)");
                table.HasCheckConstraint("CK_service_providers_active", "CAST(`Status` AS BINARY) <> 'Active' OR `DeactivatedAtUtc` IS NULL");
                table.HasCheckConstraint("CK_service_providers_deactivation_note",
                    "(`DeactivationNote` IS NULL OR (`DeactivationReasonCode` IS NOT NULL AND TRIM(`DeactivationNote`) <> '')) AND " +
                    "(`DeactivationReasonCode` IS NULL OR `DeactivationReasonCode` <> 'other' OR `DeactivationNote` IS NOT NULL)");
                table.HasCheckConstraint("CK_service_providers_version", "`Version` >= 1");
            });
            entity.HasKey(provider => provider.OrganizationId);
            entity.Property(provider => provider.OrganizationId).ValueGeneratedNever();
            entity.Property(provider => provider.Kind).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(provider => provider.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(provider => provider.DeactivationReasonCode).HasMaxLength(50);
            entity.Property(provider => provider.DeactivationNote).HasMaxLength(PanditNote.MaxLength);
            Version(entity.Property(provider => provider.Version));
            entity.HasIndex(provider => new { provider.Status, provider.CreatedAtUtc });
            entity.HasOne<PartnerOrganizationRecord>().WithOne().HasForeignKey<ServiceProviderRecord>(provider => provider.OrganizationId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<IdentityUserRecord>().WithMany().HasForeignKey(provider => provider.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<IdentityUserRecord>().WithMany().HasForeignKey(provider => provider.DeactivatedByUserId).OnDelete(DeleteBehavior.Restrict);
        });

        // What the existing table gets in addition. Its rows without a provider keep their meaning, and so do the endpoints that read them.
        modelBuilder.Entity<PanditRecord>(entity =>
        {
            entity.ToTable(table =>
            {
                table.HasCheckConstraint("CK_pandits_provider", "(`OrganizationId` IS NULL) = (`VerificationStatus` IS NULL) AND (`OrganizationId` IS NULL) = (`VerificationNumber` = 0) AND `VerificationNumber` >= 0");
                table.HasCheckConstraint("CK_pandits_verification_status", "`VerificationStatus` IS NULL OR CAST(`VerificationStatus` AS BINARY) IN ('Pending', 'Verified', 'Rejected', 'Revoked')");
                table.HasCheckConstraint("CK_pandits_verified",
                    "(`VerificationStatus` IS NOT NULL AND CAST(`VerificationStatus` AS BINARY) = 'Verified') = (`VerifiedAtUtc` IS NOT NULL) AND (`VerifiedAtUtc` IS NULL) = (`VerifiedByUserId` IS NULL)");
                // The old endpoints show every active row. Nothing about a real Pandit is published before discovery is built for it.
                table.HasCheckConstraint("CK_pandits_not_public", "`OrganizationId` IS NULL OR `IsActive` = 0");
                table.HasCheckConstraint("CK_pandits_version", "`Version` >= 1");
            });
            entity.Property(pandit => pandit.VerificationStatus).HasConversion<string>().HasMaxLength(20);
            entity.Property(pandit => pandit.VerificationNumber).HasDefaultValue(0);
            Version(entity.Property(pandit => pandit.Version));
            // One Pandit for each provider in V1. An organisation with several Pandits needs only a later migration that drops the uniqueness.
            entity.HasIndex(pandit => pandit.OrganizationId).IsUnique();
            entity.HasIndex(pandit => new { pandit.VerificationStatus, pandit.CreatedAtUtc });
            entity.HasOne<ServiceProviderRecord>().WithOne().HasForeignKey<PanditRecord>(pandit => pandit.OrganizationId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<IdentityUserRecord>().WithMany().HasForeignKey(pandit => pandit.VerifiedByUserId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PanditVerificationRecord>(entity =>
        {
            entity.ToTable("pandit_verifications", table =>
            {
                table.HasCheckConstraint("CK_pandit_verifications_number", "`Number` >= 1 AND (`Number` = 1) = (`FromStatus` IS NULL)");
                table.HasCheckConstraint("CK_pandit_verifications_step",
                    "(`FromStatus` IS NULL AND CAST(`ToStatus` AS BINARY) = 'Pending') OR (`FromStatus` IS NOT NULL AND (" +
                    "(CAST(`FromStatus` AS BINARY) = 'Pending' AND CAST(`ToStatus` AS BINARY) IN ('Verified', 'Rejected')) OR " +
                    "(CAST(`FromStatus` AS BINARY) = 'Verified' AND CAST(`ToStatus` AS BINARY) = 'Revoked') OR " +
                    "(CAST(`FromStatus` AS BINARY) IN ('Rejected', 'Revoked') AND CAST(`ToStatus` AS BINARY) = 'Pending')))");
                table.HasCheckConstraint("CK_pandit_verifications_reason", "(CAST(`ToStatus` AS BINARY) IN ('Rejected', 'Revoked')) = (`ReasonCode` IS NOT NULL)");
                table.HasCheckConstraint("CK_pandit_verifications_note", "(`Note` IS NULL OR TRIM(`Note`) <> '') AND (`ReasonCode` IS NULL OR `ReasonCode` <> 'other' OR `Note` IS NOT NULL)");
            });
            entity.HasKey(step => step.Id);
            entity.Property(step => step.FromStatus).HasConversion<string>().HasMaxLength(20);
            entity.Property(step => step.ToStatus).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(step => step.ReasonCode).HasMaxLength(50);
            entity.Property(step => step.Note).HasMaxLength(PanditNote.MaxLength);
            // Two decisions can never become the same step.
            entity.HasIndex(step => new { step.PanditId, step.Number }).IsUnique();
            entity.HasOne<PanditRecord>().WithMany().HasForeignKey(step => step.PanditId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<IdentityUserRecord>().WithMany().HasForeignKey(step => step.DecidedByUserId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PanditVerificationCheckRecord>(entity =>
        {
            entity.ToTable("pandit_verification_checks", table => table.HasCheckConstraint("CK_pandit_verification_checks_code",
                "CAST(`CheckCode` AS BINARY) IN ('identity_seen', 'phone_confirmed', 'conversation_held', 'reference_contacted')"));
            entity.HasKey(check => new { check.VerificationId, check.CheckCode });
            entity.Property(check => check.CheckCode).HasMaxLength(50);
            entity.HasOne<PanditVerificationRecord>().WithMany().HasForeignKey(check => check.VerificationId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PanditCreationRequestRecord>(entity =>
        {
            entity.ToTable("pandit_creation_requests");
            // Compared exactly, as the keys of orders and stock. The key is unique, so two instances can never save the same creation twice.
            entity.HasKey(request => request.RequestKey);
            entity.Property(request => request.RequestKey).HasMaxLength(80).UseCollation("utf8mb4_0900_bin");
            entity.Property(request => request.RequestFingerprint).HasMaxLength(64).IsRequired();
            entity.HasIndex(request => request.PanditId).IsUnique();
            entity.HasOne<PanditRecord>().WithOne().HasForeignKey<PanditCreationRequestRecord>(request => request.PanditId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<IdentityUserRecord>().WithMany().HasForeignKey(request => request.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
        });
    }

    /// <summary>The commands lock the row and compare the version; the token is the second line of defence.</summary>
    private static void Version(PropertyBuilder<long> version) => version.HasDefaultValue(1L).IsConcurrencyToken();
}
