using Dharma.Pandit.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Dharma.Infrastructure.Persistence;

// Internal: no other project can receive one of these records, only the snapshots of the store.

internal sealed class PoojaCategoryRecord
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public int DisplayOrder { get; set; }
    public bool IsActive { get; set; }
    public Guid CreatedByUserId { get; set; }
    public long Version { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

/// <summary>What stays the same for all versions of the content, and which of them customers see. The rules are in <see cref="PoojaLife"/>.</summary>
internal sealed class PoojaRecord
{
    public Guid Id { get; set; }
    public PoojaPublication Publication { get; set; }
    public int LiveRevisionNumber { get; set; }
    public int LastRevisionNumber { get; set; }
    public long Version { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

/// <summary>One version of the content. Once released it never changes; a booking of a later phase refers to its id.</summary>
internal sealed class PoojaRevisionRecord
{
    public Guid Id { get; set; }
    public Guid PoojaId { get; set; }
    public int Number { get; set; }
    public PoojaRevisionStatus Status { get; set; }
    public Guid CategoryId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string ShortDescription { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string? Instructions { get; set; }
    public string? LocationNotes { get; set; }
    public int DurationMinutes { get; set; }
    public int RequiredPandits { get; set; }
    public List<string> Languages { get; set; } = [];
    public long BasePriceMinor { get; set; }
    public string Currency { get; set; } = "INR";
    public SamagriSupplier SamagriArrangement { get; set; }
    public int DisplayOrder { get; set; }
    public Guid CreatedByUserId { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

/// <summary>A row that belongs to one revision and is as unchangeable as the revision itself.</summary>
internal interface IPoojaRevisionPart
{
    Guid RevisionId { get; }
}

internal sealed class PoojaChargeRecord : IPoojaRevisionPart
{
    public Guid Id { get; set; }
    public Guid RevisionId { get; set; }
    public int Position { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public long AmountMinor { get; set; }
}

internal sealed class PoojaSamagriItemRecord : IPoojaRevisionPart
{
    public Guid Id { get; set; }
    public Guid RevisionId { get; set; }
    public int Position { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public decimal? Quantity { get; set; }
    public string? Unit { get; set; }
    public bool IsMandatory { get; set; }
    public SamagriSupplier SuppliedBy { get; set; }
    public Guid? ProductId { get; set; }
}

/// <summary>One step in the life of a Pooja. Append-only.</summary>
internal sealed class PoojaEventRecord
{
    public Guid Id { get; set; }
    public Guid PoojaId { get; set; }
    public long PoojaVersion { get; set; }
    public int RevisionNumber { get; set; }
    public PoojaStep Step { get; set; }
    public string? Note { get; set; }
    public Guid ActorUserId { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
}

/// <summary>
/// The mapping of the Pooja catalogue. Nothing is ever deleted with something else: every key refuses. Statuses are stored as text and compared
/// byte by byte in the checks. MySQL accepts a check whose result is NULL, so columns that may be empty are compared with IS NULL first.
/// </summary>
internal static class PoojaCatalogueModel
{
    private const string Suppliers = "('Customer', 'Dharma', 'Pandit')";

    public static void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<PoojaCategoryRecord>(entity =>
        {
            entity.ToTable("pooja_categories", table =>
            {
                table.HasCheckConstraint("CK_pooja_categories_name", "TRIM(`Name`) <> ''");
                table.HasCheckConstraint("CK_pooja_categories_order", $"`DisplayOrder` BETWEEN 0 AND {PoojaLimits.MaxDisplayOrder}");
                table.HasCheckConstraint("CK_pooja_categories_version", "`Version` >= 1");
            });
            entity.HasKey(category => category.Id);
            entity.Property(category => category.Name).HasMaxLength(PoojaLimits.Name).IsRequired();
            entity.Property(category => category.Description).HasMaxLength(PoojaLimits.PartDescription);
            Version(entity.Property(category => category.Version));
            entity.HasIndex(category => category.Name).IsUnique();
            entity.HasIndex(category => new { category.IsActive, category.DisplayOrder });
            entity.HasOne<IdentityUserRecord>().WithMany().HasForeignKey(category => category.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PoojaRecord>(entity =>
        {
            entity.ToTable("poojas", table =>
            {
                table.HasCheckConstraint("CK_poojas_publication", "CAST(`Publication` AS BINARY) IN ('NeverPublished', 'Published', 'Unpublished', 'Archived')");
                // At most one revision is being worked on, and only a released one can be seen.
                table.HasCheckConstraint("CK_poojas_revisions", "`LiveRevisionNumber` >= 0 AND `LastRevisionNumber` >= 1 AND `LastRevisionNumber` - `LiveRevisionNumber` IN (0, 1)");
                table.HasCheckConstraint("CK_poojas_live",
                    "CAST(`Publication` AS BINARY) = 'Archived' OR (CAST(`Publication` AS BINARY) = 'NeverPublished') = (`LiveRevisionNumber` = 0)");
                table.HasCheckConstraint("CK_poojas_version", "`Version` >= 1");
            });
            entity.HasKey(pooja => pooja.Id);
            entity.Property(pooja => pooja.Publication).HasConversion<string>().HasMaxLength(20).IsRequired();
            Version(entity.Property(pooja => pooja.Version));
            entity.HasIndex(pooja => new { pooja.Publication, pooja.UpdatedAtUtc });
        });

        modelBuilder.Entity<PoojaRevisionRecord>(entity =>
        {
            entity.ToTable("pooja_revisions", table =>
            {
                table.HasCheckConstraint("CK_pooja_revisions_number", "`Number` >= 1");
                table.HasCheckConstraint("CK_pooja_revisions_status", "CAST(`Status` AS BINARY) IN ('Draft', 'PendingApproval', 'Rejected', 'Approved', 'Released')");
                table.HasCheckConstraint("CK_pooja_revisions_text", "TRIM(`Name`) <> '' AND TRIM(`ShortDescription`) <> '' AND TRIM(`Description`) <> ''");
                table.HasCheckConstraint("CK_pooja_revisions_duration", $"`DurationMinutes` BETWEEN {PoojaLimits.DurationStepMinutes} AND {PoojaLimits.MaxDurationMinutes}");
                table.HasCheckConstraint("CK_pooja_revisions_pandits", $"`RequiredPandits` BETWEEN 1 AND {PoojaLimits.MaxPandits}");
                table.HasCheckConstraint("CK_pooja_revisions_price", $"`BasePriceMinor` BETWEEN 1 AND {PoojaLimits.MaxAmountMinor}");
                table.HasCheckConstraint("CK_pooja_revisions_currency", "CAST(`Currency` AS BINARY) = 'INR'");
                table.HasCheckConstraint("CK_pooja_revisions_samagri", $"CAST(`SamagriArrangement` AS BINARY) IN {Suppliers}");
                table.HasCheckConstraint("CK_pooja_revisions_order", $"`DisplayOrder` BETWEEN 0 AND {PoojaLimits.MaxDisplayOrder}");
            });
            entity.HasKey(revision => revision.Id);
            entity.Property(revision => revision.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(revision => revision.Name).HasMaxLength(PoojaLimits.Name).IsRequired();
            entity.Property(revision => revision.ShortDescription).HasMaxLength(PoojaLimits.ShortDescription).IsRequired();
            entity.Property(revision => revision.Description).HasMaxLength(PoojaLimits.LongText).IsRequired();
            entity.Property(revision => revision.Instructions).HasMaxLength(PoojaLimits.LongText);
            entity.Property(revision => revision.LocationNotes).HasMaxLength(PoojaLimits.LocationNotes);
            // As the languages of a Pandit.
            entity.Property(revision => revision.Languages).HasMaxLength(500).IsRequired().HasConversion(
                new ValueConverter<List<string>, string>(languages => string.Join('|', languages), value => value.Split('|', StringSplitOptions.RemoveEmptyEntries).ToList()),
                new ValueComparer<List<string>>((left, right) => left!.SequenceEqual(right!), list => list.Aggregate(0, (hash, item) => HashCode.Combine(hash, item.GetHashCode(StringComparison.Ordinal))), list => list.ToList()));
            entity.Property(revision => revision.Currency).HasMaxLength(3).IsRequired();
            entity.Property(revision => revision.SamagriArrangement).HasConversion<string>().HasMaxLength(20).IsRequired();
            // Two administrators can never begin the same revision.
            entity.HasIndex(revision => new { revision.PoojaId, revision.Number }).IsUnique();
            entity.HasIndex(revision => new { revision.CategoryId, revision.DisplayOrder });
            entity.HasOne<PoojaRecord>().WithMany().HasForeignKey(revision => revision.PoojaId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<PoojaCategoryRecord>().WithMany().HasForeignKey(revision => revision.CategoryId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<IdentityUserRecord>().WithMany().HasForeignKey(revision => revision.CreatedByUserId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PoojaChargeRecord>(entity =>
        {
            entity.ToTable("pooja_charges", table =>
            {
                table.HasCheckConstraint("CK_pooja_charges_position", "`Position` >= 1");
                table.HasCheckConstraint("CK_pooja_charges_text", "TRIM(`Name`) <> '' AND TRIM(`Description`) <> ''");
                table.HasCheckConstraint("CK_pooja_charges_amount", $"`AmountMinor` BETWEEN 1 AND {PoojaLimits.MaxAmountMinor}");
            });
            entity.HasKey(charge => charge.Id);
            entity.Property(charge => charge.Name).HasMaxLength(PoojaLimits.Name).IsRequired();
            entity.Property(charge => charge.Description).HasMaxLength(PoojaLimits.PartDescription).IsRequired();
            entity.HasIndex(charge => new { charge.RevisionId, charge.Position }).IsUnique();
            entity.HasOne<PoojaRevisionRecord>().WithMany().HasForeignKey(charge => charge.RevisionId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PoojaSamagriItemRecord>(entity =>
        {
            entity.ToTable("pooja_samagri_items", table =>
            {
                table.HasCheckConstraint("CK_pooja_samagri_items_position", "`Position` >= 1");
                table.HasCheckConstraint("CK_pooja_samagri_items_name", "TRIM(`Name`) <> ''");
                table.HasCheckConstraint("CK_pooja_samagri_items_quantity", "(`Quantity` IS NULL OR `Quantity` > 0) AND (`Unit` IS NULL OR (`Quantity` IS NOT NULL AND TRIM(`Unit`) <> ''))");
                table.HasCheckConstraint("CK_pooja_samagri_items_supplier", $"CAST(`SuppliedBy` AS BINARY) IN {Suppliers}");
            });
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Name).HasMaxLength(PoojaLimits.Name).IsRequired();
            entity.Property(item => item.Description).HasMaxLength(PoojaLimits.PartDescription);
            entity.Property(item => item.Quantity).HasPrecision(10, PoojaLimits.QuantityDecimals);
            entity.Property(item => item.Unit).HasMaxLength(PoojaLimits.Unit);
            entity.Property(item => item.SuppliedBy).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.HasIndex(item => new { item.RevisionId, item.Position }).IsUnique();
            entity.HasOne<PoojaRevisionRecord>().WithMany().HasForeignKey(item => item.RevisionId).OnDelete(DeleteBehavior.Restrict);
            // Only a reference to the shop. No price and no stock is copied, and the shop never reads this table.
            entity.HasOne<ProductRecord>().WithMany().HasForeignKey(item => item.ProductId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PoojaEventRecord>(entity =>
        {
            entity.ToTable("pooja_events", table =>
            {
                table.HasCheckConstraint("CK_pooja_events_step",
                    "CAST(`Step` AS BINARY) IN ('Created', 'RevisionStarted', 'Submitted', 'Withdrawn', 'Approved', 'Rejected', 'Published', 'Unpublished', 'Archived')");
                table.HasCheckConstraint("CK_pooja_events_note", "(`Note` IS NULL OR TRIM(`Note`) <> '') AND (CAST(`Step` AS BINARY) <> 'Rejected' OR `Note` IS NOT NULL)");
                table.HasCheckConstraint("CK_pooja_events_numbers", "`PoojaVersion` >= 1 AND `RevisionNumber` >= 1");
            });
            entity.HasKey(entry => entry.Id);
            entity.Property(entry => entry.Step).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(entry => entry.Note).HasMaxLength(PanditNote.MaxLength);
            // Two decisions can never become the same step.
            entity.HasIndex(entry => new { entry.PoojaId, entry.PoojaVersion }).IsUnique();
            entity.HasOne<PoojaRecord>().WithMany().HasForeignKey(entry => entry.PoojaId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<IdentityUserRecord>().WithMany().HasForeignKey(entry => entry.ActorUserId).OnDelete(DeleteBehavior.Restrict);
        });
    }

    /// <summary>Refuses to save a change of a released revision or of one of its parts, whoever staged it.</summary>
    public static void GuardReleasedContent(ChangeTracker tracker)
    {
        var revisions = tracker.Entries<PoojaRevisionRecord>().ToDictionary(entry => entry.Entity.Id);
        if (revisions.Values.Any(entry => entry.State == EntityState.Deleted || (entry.State == EntityState.Modified && WasReleased(entry))))
            throw new InvalidOperationException("A released revision of a Pooja cannot be modified, and no revision can be deleted.");
        // A part can only be saved with its revision in the same context, so that this can be checked here.
        if (tracker.Entries<IPoojaRevisionPart>().Any(part => part.State is EntityState.Added or EntityState.Modified or EntityState.Deleted
                && (!revisions.TryGetValue(part.Entity.RevisionId, out var revision) || (revision.State != EntityState.Added && WasReleased(revision)))))
            throw new InvalidOperationException("The charges and the samagri of a released revision cannot be modified.");
    }

    private static bool WasReleased(EntityEntry<PoojaRevisionRecord> entry) => entry.OriginalValues.GetValue<PoojaRevisionStatus>(nameof(PoojaRevisionRecord.Status)) == PoojaRevisionStatus.Released;

    /// <summary>The commands lock the row and compare the version; the token is the second line of defence.</summary>
    private static void Version(PropertyBuilder<long> version) => version.HasDefaultValue(1L).IsConcurrencyToken();
}
