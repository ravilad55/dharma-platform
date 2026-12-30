using System.Linq.Expressions;
using Dharma.Restaurant.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Dharma.Infrastructure.Persistence;

/// <summary>
/// The mapping of the food partner tables (doc 29 §11). Statuses are stored as text and compared byte by byte in the checks. MySQL accepts a check
/// whose result is NULL, so columns that may be empty are compared with IS NULL only.
/// </summary>
internal static class FoodPartnerModel
{
    public static void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<PartnerOrganizationRecord>(entity =>
        {
            entity.ToTable("partner_organizations", table => table.HasCheckConstraint("CK_partner_organizations_version", "`Version` >= 1"));
            entity.HasKey(organization => organization.Id);
            entity.Property(organization => organization.LegalName).HasMaxLength(200).IsRequired();
            entity.Property(organization => organization.DisplayName).HasMaxLength(200).IsRequired();
            Version(entity.Property(organization => organization.Version));
            entity.HasIndex(organization => organization.DisplayName);
        });

        modelBuilder.Entity<PartnerMembershipRecord>(entity =>
        {
            entity.ToTable("partner_memberships", table =>
            {
                table.HasCheckConstraint("CK_partner_memberships_role", "CAST(`Role` AS BINARY) IN ('Owner', 'Manager', 'KitchenStaff')");
                table.HasCheckConstraint("CK_partner_memberships_status", "CAST(`Status` AS BINARY) IN ('Active', 'Revoked')");
                table.HasCheckConstraint("CK_partner_memberships_revoked", "(CAST(`Status` AS BINARY) = 'Revoked') = (`RevokedAtUtc` IS NOT NULL)");
                table.HasCheckConstraint("CK_partner_memberships_version", "`Version` >= 1");
            });
            entity.HasKey(member => member.Id);
            // The target of the assignments' foreign key.
            entity.HasAlternateKey(member => new { member.Id, member.OrganizationId });
            entity.Property(member => member.Role).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(member => member.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
            Version(entity.Property(member => member.Version));
            entity.HasIndex(member => new { member.OrganizationId, member.UserId }).IsUnique();
            entity.HasIndex(member => new { member.UserId, member.Status });
            entity.HasIndex(member => new { member.OrganizationId, member.Role, member.Status });
            entity.HasOne<PartnerOrganizationRecord>().WithMany().HasForeignKey(member => member.OrganizationId).OnDelete(DeleteBehavior.Restrict);
            User(entity, member => member.UserId);
        });

        modelBuilder.Entity<FoodBusinessRecord>(entity =>
        {
            entity.ToTable("food_businesses", table =>
            {
                table.HasCheckConstraint("CK_food_businesses_status", "CAST(`Status` AS BINARY) IN ('PendingApproval', 'Approved', 'Suspended', 'Rejected')");
                table.HasCheckConstraint("CK_food_businesses_rejected", "(CAST(`Status` AS BINARY) = 'Rejected') = (`RejectedAtUtc` IS NOT NULL)");
                table.HasCheckConstraint("CK_food_businesses_rejection", AllOrNone("RejectedAtUtc", "RejectedByUserId", "RejectionReasonCode"));
                table.HasCheckConstraint("CK_food_businesses_rejection_note", Note("RejectionReasonCode", "RejectionNote"));
                table.HasCheckConstraint("CK_food_businesses_archive", AllOrNone("ArchivedAtUtc", "ArchivedByUserId", "ArchiveReasonCode"));
                table.HasCheckConstraint("CK_food_businesses_archive_note", Note("ArchiveReasonCode", "ArchiveNote"));
                table.HasCheckConstraint("CK_food_businesses_archive_status", "`ArchivedAtUtc` IS NULL OR CAST(`Status` AS BINARY) <> 'Approved'");
                table.HasCheckConstraint("CK_food_businesses_previous", "`PreviousOrganizationId` IS NULL OR `PreviousOrganizationId` <> `OrganizationId`");
                table.HasCheckConstraint("CK_food_businesses_version", "`Version` >= 1");
            });
            entity.HasKey(business => business.OrganizationId);
            entity.Property(business => business.OrganizationId).ValueGeneratedNever();
            entity.Property(business => business.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(business => business.Gstin).HasMaxLength(15);
            entity.Property(business => business.ContactPhone).HasMaxLength(32).IsRequired();
            entity.Property(business => business.ContactEmail).HasMaxLength(254);
            entity.Property(business => business.RejectionReasonCode).HasMaxLength(50);
            entity.Property(business => business.RejectionNote).HasMaxLength(500);
            entity.Property(business => business.ArchiveReasonCode).HasMaxLength(50);
            entity.Property(business => business.ArchiveNote).HasMaxLength(500);
            Version(entity.Property(business => business.Version));
            entity.HasIndex(business => new { business.Status, business.CreatedAtUtc });
            entity.HasIndex(business => business.PreviousOrganizationId);
            entity.HasOne<PartnerOrganizationRecord>().WithOne().HasForeignKey<FoodBusinessRecord>(business => business.OrganizationId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<FoodBusinessRecord>().WithMany().HasForeignKey(business => business.PreviousOrganizationId).OnDelete(DeleteBehavior.Restrict);
            User(entity, business => business.RejectedByUserId);
            User(entity, business => business.ArchivedByUserId);
        });

        modelBuilder.Entity<FoodOutletRecord>(entity =>
        {
            entity.ToTable("food_outlets", table =>
            {
                table.HasCheckConstraint("CK_food_outlets_kind", "CAST(`Kind` AS BINARY) IN ('Restaurant', 'CloudKitchen')");
                table.HasCheckConstraint("CK_food_outlets_status", "CAST(`Status` AS BINARY) IN ('Draft', 'Active', 'Deactivated')");
                table.HasCheckConstraint("CK_food_outlets_dine_in", "CAST(`Kind` AS BINARY) <> 'CloudKitchen' OR `OffersDineIn` = 0");
                table.HasCheckConstraint("CK_food_outlets_services", "CAST(`Status` AS BINARY) <> 'Active' OR `OffersDineIn` = 1 OR `OffersTakeaway` = 1 OR `OffersDelivery` = 1");
                table.HasCheckConstraint("CK_food_outlets_licence", AllOrNone("FssaiNumber", "FssaiExpiresOn", "FssaiVerifiedAtUtc", "FssaiVerifiedByUserId"));
                table.HasCheckConstraint("CK_food_outlets_licence_submitted", AllOrNone("SubmittedFssaiNumber", "SubmittedFssaiExpiresOn", "FssaiSubmittedAtUtc", "FssaiSubmittedByUserId"));
                table.HasCheckConstraint("CK_food_outlets_licence_refused",
                    "(`FssaiRefusedAtUtc` IS NULL) = (`FssaiRefusalReasonCode` IS NULL) AND (`FssaiRefusedAtUtc` IS NULL OR `SubmittedFssaiNumber` IS NULL)");
                table.HasCheckConstraint("CK_food_outlets_licence_numbers",
                    "(`FssaiNumber` IS NULL OR REGEXP_LIKE(`FssaiNumber`, '^[0-9]{14}$')) AND (`SubmittedFssaiNumber` IS NULL OR REGEXP_LIKE(`SubmittedFssaiNumber`, '^[0-9]{14}$'))");
                table.HasCheckConstraint("CK_food_outlets_licence_status", "CAST(`Status` AS BINARY) = 'Draft' OR `FssaiNumber` IS NOT NULL");
                table.HasCheckConstraint("CK_food_outlets_pause", "`PausedUntilUtc` IS NULL OR (`PausedAtUtc` IS NOT NULL AND `PausedUntilUtc` > `PausedAtUtc`)");
                table.HasCheckConstraint("CK_food_outlets_archive", AllOrNone("ArchivedAtUtc", "ArchivedByUserId", "ArchiveReasonCode"));
                table.HasCheckConstraint("CK_food_outlets_archive_note", Note("ArchiveReasonCode", "ArchiveNote"));
                table.HasCheckConstraint("CK_food_outlets_archive_status", "`ArchivedAtUtc` IS NULL OR CAST(`Status` AS BINARY) <> 'Active'");
                table.HasCheckConstraint("CK_food_outlets_order_terms", $"`MinimumOrderMinor` BETWEEN 0 AND {FoodOrderTerms.HighestMinimumOrder.MinorUnits} AND `DeliveryFeeMinor` BETWEEN 0 AND {FoodOrderTerms.HighestDeliveryFee.MinorUnits}");
                table.HasCheckConstraint("CK_food_outlets_cash", $"`CashMaximumMinor` IS NULL OR `CashMaximumMinor` BETWEEN 1 AND {FoodCashTerms.HighestMaximum.MinorUnits}");
                table.HasCheckConstraint("CK_food_outlets_versions", "`Version` >= 1 AND `PauseVersion` >= 1");
            });
            entity.HasKey(outlet => outlet.Id);
            // The target of the assignments' foreign key.
            entity.HasAlternateKey(outlet => new { outlet.Id, outlet.OrganizationId });
            entity.Property(outlet => outlet.Kind).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(outlet => outlet.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(outlet => outlet.Name).HasMaxLength(200).IsRequired();
            entity.Property(outlet => outlet.Description).HasMaxLength(500);
            entity.Property(outlet => outlet.OffersDineIn).HasDefaultValue(false);
            entity.Property(outlet => outlet.OffersTakeaway).HasDefaultValue(false);
            entity.Property(outlet => outlet.OffersDelivery).HasDefaultValue(false);
            entity.Property(outlet => outlet.MinimumOrderMinor).HasDefaultValue(0L);
            entity.Property(outlet => outlet.DeliveryFeeMinor).HasDefaultValue(0L);
            entity.Property(outlet => outlet.CashEnabled).HasDefaultValue(false);
            entity.Property(outlet => outlet.CollectionInstructions).HasMaxLength(FoodOrderTerms.CollectionInstructionsMaxLength);
            entity.Property(outlet => outlet.ContactPhone).HasMaxLength(32).IsRequired();
            entity.Property(outlet => outlet.AddressLine1).HasMaxLength(300).IsRequired();
            entity.Property(outlet => outlet.AddressLine2).HasMaxLength(300);
            entity.Property(outlet => outlet.City).HasMaxLength(100).IsRequired();
            entity.Property(outlet => outlet.State).HasMaxLength(100).IsRequired();
            entity.Property(outlet => outlet.PostalCode).HasMaxLength(20).IsRequired();
            entity.Property(outlet => outlet.Country).HasMaxLength(2).IsRequired();
            entity.Property(outlet => outlet.Latitude).HasPrecision(9, 6);
            entity.Property(outlet => outlet.Longitude).HasPrecision(9, 6);
            entity.Property(outlet => outlet.TimeZoneId).HasMaxLength(64).IsRequired();
            entity.Property(outlet => outlet.FssaiNumber).HasMaxLength(14);
            entity.Property(outlet => outlet.SubmittedFssaiNumber).HasMaxLength(14);
            entity.Property(outlet => outlet.FssaiRefusalReasonCode).HasMaxLength(50);
            entity.Property(outlet => outlet.ArchiveReasonCode).HasMaxLength(50);
            entity.Property(outlet => outlet.ArchiveNote).HasMaxLength(500);
            Version(entity.Property(outlet => outlet.Version));
            Version(entity.Property(outlet => outlet.PauseVersion));
            entity.HasIndex(outlet => new { outlet.OrganizationId, outlet.Status, outlet.Name });
            entity.HasIndex(outlet => new { outlet.Status, outlet.PostalCode });
            entity.HasIndex(outlet => new { outlet.Status, outlet.FssaiExpiresOn });
            entity.HasIndex(outlet => outlet.FssaiSubmittedAtUtc);
            entity.HasOne<FoodBusinessRecord>().WithMany().HasForeignKey(outlet => outlet.OrganizationId).OnDelete(DeleteBehavior.Restrict);
            User(entity, outlet => outlet.FssaiVerifiedByUserId);
            User(entity, outlet => outlet.FssaiSubmittedByUserId);
            User(entity, outlet => outlet.ArchivedByUserId);
        });

        modelBuilder.Entity<FoodOutletStaffRecord>(entity =>
        {
            entity.ToTable("food_outlet_staff");
            entity.HasKey(staff => new { staff.MembershipId, staff.OutletId });
            entity.HasIndex(staff => new { staff.MembershipId, staff.OrganizationId }).HasDatabaseName("IX_food_outlet_staff_Membership");
            entity.HasIndex(staff => new { staff.OutletId, staff.OrganizationId }).HasDatabaseName("IX_food_outlet_staff_Outlet");
            entity.HasOne<PartnerMembershipRecord>().WithMany()
                .HasForeignKey(staff => new { staff.MembershipId, staff.OrganizationId }).HasPrincipalKey(member => new { member.Id, member.OrganizationId })
                .HasConstraintName("FK_food_outlet_staff_partner_memberships_Membership").OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<FoodOutletRecord>().WithMany()
                .HasForeignKey(staff => new { staff.OutletId, staff.OrganizationId }).HasPrincipalKey(outlet => new { outlet.Id, outlet.OrganizationId })
                .HasConstraintName("FK_food_outlet_staff_food_outlets_Outlet").OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<FoodOutletHoursRecord>(entity =>
        {
            entity.ToTable("food_outlet_hours", table =>
            {
                table.HasCheckConstraint("CK_food_outlet_hours_day", "`DayOfWeek` BETWEEN 0 AND 6");
                // A TIME column would also take 25:00 and negative values.
                table.HasCheckConstraint("CK_food_outlet_hours_times",
                    "`OpensAt` >= '00:00:00' AND `OpensAt` < '24:00:00' AND `ClosesAt` >= '00:00:00' AND `ClosesAt` < '24:00:00' AND (`OpensAt` <> `ClosesAt` OR `OpensAt` = '00:00:00')");
            });
            entity.HasKey(hours => hours.Id);
            entity.Property(hours => hours.DayOfWeek).HasConversion<sbyte>();
            entity.HasIndex(hours => new { hours.OutletId, hours.DayOfWeek, hours.OpensAt }).IsUnique();
            entity.HasOne<FoodOutletRecord>().WithMany().HasForeignKey(hours => hours.OutletId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<FoodOutletClosureRecord>(entity =>
        {
            entity.ToTable("food_outlet_closures", table => table.HasCheckConstraint("CK_food_outlet_closures_period", "`EndsAtUtc` > `StartsAtUtc`"));
            entity.HasKey(closure => closure.Id);
            entity.Property(closure => closure.Reason).HasMaxLength(200);
            entity.HasIndex(closure => new { closure.OutletId, closure.EndsAtUtc });
            entity.HasOne<FoodOutletRecord>().WithMany().HasForeignKey(closure => closure.OutletId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<FoodOutletServiceAreaRecord>(entity =>
        {
            entity.ToTable("food_outlet_service_areas", table => table.HasCheckConstraint("CK_food_outlet_service_areas_postal_code", "REGEXP_LIKE(`PostalCode`, '^[1-9][0-9]{5}$')"));
            entity.HasKey(area => new { area.OutletId, area.PostalCode });
            entity.Property(area => area.PostalCode).HasMaxLength(6);
            // Which outlets deliver to one PIN code.
            entity.HasIndex(area => new { area.PostalCode, area.OutletId });
            entity.HasOne<FoodOutletRecord>().WithMany().HasForeignKey(area => area.OutletId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<IdentityUserRecord>().WithMany().HasForeignKey(area => area.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
        });
    }

    /// <summary>The commands lock the row and compare the version; the token is the second line of defence.</summary>
    private static void Version(PropertyBuilder<long> version) => version.HasDefaultValue(1L).IsConcurrencyToken();

    private static void User<TRecord>(EntityTypeBuilder<TRecord> entity, Expression<Func<TRecord, object?>> userId) where TRecord : class =>
        entity.HasOne<IdentityUserRecord>().WithMany().HasForeignKey(userId).OnDelete(DeleteBehavior.Restrict);

    private static string AllOrNone(string first, params string[] others) =>
        string.Join(" AND ", others.Select(other => $"(`{first}` IS NULL) = (`{other}` IS NULL)"));

    /// <summary>No note without a decision, no blank one, and always one for the reason "other", in any spelling.</summary>
    private static string Note(string reason, string note) =>
        $"(`{note}` IS NULL OR (`{reason}` IS NOT NULL AND TRIM(`{note}`) <> '')) AND (`{reason}` IS NULL OR `{reason}` <> 'other' OR `{note}` IS NOT NULL)";
}
