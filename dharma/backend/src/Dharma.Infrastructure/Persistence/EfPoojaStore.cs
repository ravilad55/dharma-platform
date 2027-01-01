using Dharma.Pandit.Application;
using Dharma.Pandit.Domain;
using Microsoft.EntityFrameworkCore;

namespace Dharma.Infrastructure.Persistence;

/// <inheritdoc cref="IPoojaStore"/>
/// <remarks>In the lock order of all partners the catalogue has the last place, after the account of the administrator.</remarks>
internal sealed class EfPoojaStore(DharmaDbContext dbContext, PartnerLockOrder order) : IPoojaStore
{
    // ---- categories ----

    public async Task<PoojaCategory?> LockCategoryAsync(Guid categoryId, bool forChange, CancellationToken cancellationToken)
    {
        order.Before(PartnerLock.Outlet);
        var rows = await (forChange
            ? dbContext.PoojaCategories.FromSql($"SELECT * FROM `pooja_categories` WHERE `Id` = {categoryId} FOR UPDATE")
            : dbContext.PoojaCategories.FromSql($"SELECT * FROM `pooja_categories` WHERE `Id` = {categoryId} FOR SHARE")).ToListAsync(cancellationToken);
        return rows.SingleOrDefault() is { } row ? ToCategory(row, await PublishedIn(categoryId).CountAsync(cancellationToken)) : null;
    }

    public void StageNewCategory(PoojaCategory category, Guid createdByUserId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(category);
        var record = new PoojaCategoryRecord { Id = category.Id, CreatedByUserId = createdByUserId, Version = category.Version, CreatedAtUtc = now };
        Write(record, category, now);
        dbContext.PoojaCategories.Add(record);
    }

    public PoojaCategory StageCategory(PoojaCategory category, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(category);
        var record = dbContext.PoojaCategories.Local.Single(row => row.Id == category.Id);
        Write(record, category, now);
        record.Version++;
        return category with { Version = record.Version, UpdatedAtUtc = now };
    }

    public async Task<IReadOnlyList<PoojaCategory>> ListCategoriesAsync(CancellationToken cancellationToken)
    {
        var rows = await dbContext.PoojaCategories.AsNoTracking().OrderBy(row => row.DisplayOrder).ThenBy(row => row.Name).ThenBy(row => row.Id).ToListAsync(cancellationToken);
        var published = await PublishedIn(null).GroupBy(categoryId => categoryId).Select(group => new { group.Key, Count = group.Count() }).ToDictionaryAsync(group => group.Key, group => group.Count, cancellationToken);
        return [.. rows.Select(row => ToCategory(row, published.GetValueOrDefault(row.Id)))];
    }

    /// <summary>One id of a category for each Pooja that is published in it.</summary>
    private IQueryable<Guid> PublishedIn(Guid? categoryId) => dbContext.Poojas.AsNoTracking().Where(pooja => pooja.Publication == PoojaPublication.Published)
        .Join(dbContext.PoojaRevisions, pooja => new { PoojaId = pooja.Id, Number = pooja.LiveRevisionNumber }, revision => new { revision.PoojaId, revision.Number }, (_, revision) => revision.CategoryId)
        .Where(id => categoryId == null || id == categoryId);

    // ---- one Pooja, locked ----

    public async Task<PoojaDetails?> LockAsync(Guid poojaId, CancellationToken cancellationToken)
    {
        order.Before(PartnerLock.Outlet);
        var pooja = (await dbContext.Poojas.FromSql($"SELECT * FROM `poojas` WHERE `Id` = {poojaId} FOR UPDATE").ToListAsync(cancellationToken)).SingleOrDefault();
        if (pooja is null) return null;
        // Every command locks the row of the Pooja first, so nothing below can change in the meantime. Tracked, because it may be staged.
        var revisions = await dbContext.PoojaRevisions.Where(row => row.PoojaId == poojaId && (row.Number == pooja.LiveRevisionNumber || row.Number == pooja.LastRevisionNumber)).ToListAsync(cancellationToken);
        var ids = revisions.Select(row => row.Id).ToList();
        var charges = await dbContext.PoojaCharges.Where(row => ids.Contains(row.RevisionId)).ToListAsync(cancellationToken);
        var samagri = await dbContext.PoojaSamagriItems.Where(row => ids.Contains(row.RevisionId)).ToListAsync(cancellationToken);
        return ToDetails(pooja, [.. revisions.Select(row => PoojaRows.ToRevision(row, row.Status, charges, samagri))]);
    }

    public async Task LockForBookingAsync(Guid poojaId, CancellationToken cancellationToken)
    {
        order.Before(PartnerLock.Outlet);
        await dbContext.Database.SqlQuery<Guid>($"SELECT `Id` AS `Value` FROM `poojas` WHERE `Id` = {poojaId} FOR SHARE").ToListAsync(cancellationToken);
    }

    public void StageNew(PoojaDetails pooja, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(pooja);
        var record = new PoojaRecord { Id = pooja.Id, Version = pooja.Version, CreatedAtUtc = now };
        Write(record, pooja.Life, now);
        dbContext.Poojas.Add(record);
        AddRevision(pooja.Id, pooja.Working!, now);
    }

    public PoojaDetails StageLife(PoojaDetails pooja, PoojaLife life, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(pooja);
        ArgumentNullException.ThrowIfNull(life);
        var changed = pooja.Working;
        if (changed is not null && changed.Status != life.LastStatus)
        {
            changed = changed with { Status = life.LastStatus, UpdatedAtUtc = now };
            var record = dbContext.PoojaRevisions.Local.Single(row => row.Id == changed.Id);
            (record.Status, record.UpdatedAtUtc) = (life.LastStatus, now);
        }
        return life.WorkingNumber is null && changed is not null ? Save(pooja, life, now) with { Live = changed, Working = null } : Save(pooja, life, now) with { Working = changed };
    }

    public PoojaDetails StageRevision(PoojaDetails pooja, PoojaLife life, Guid createdByUserId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(pooja);
        ArgumentNullException.ThrowIfNull(life);
        var revision = AddRevision(pooja.Id, new PoojaRevision(Guid.NewGuid(), life.LastNumber, life.LastStatus, pooja.Live!.Content, createdByUserId, now), now);
        return Save(pooja, life, now) with { Working = revision };
    }

    public PoojaDetails StageContent(PoojaDetails pooja, PoojaLife life, PoojaContent content, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(pooja);
        ArgumentNullException.ThrowIfNull(life);
        ArgumentNullException.ThrowIfNull(content);
        var record = dbContext.PoojaRevisions.Local.Single(row => row.Id == pooja.Working!.Id);
        Write(record, content);
        (record.Status, record.UpdatedAtUtc) = (life.LastStatus, now);
        var charges = Replace(dbContext.PoojaCharges, record.Id, content.Charges.Count);
        for (var index = 0; index < charges.Count; index++) Write(charges[index], content.Charges[index], index + 1);
        var samagri = Replace(dbContext.PoojaSamagriItems, record.Id, content.Samagri.Count);
        for (var index = 0; index < samagri.Count; index++) Write(samagri[index], content.Samagri[index], index + 1);
        return Save(pooja, life, now) with { Working = PoojaRows.ToRevision(record, record.Status, charges, samagri) };
    }

    public void StageEvent(PoojaDetails pooja, PoojaEvent entry)
    {
        ArgumentNullException.ThrowIfNull(pooja);
        ArgumentNullException.ThrowIfNull(entry);
        dbContext.PoojaEvents.Add(new PoojaEventRecord
        {
            Id = Guid.NewGuid(), PoojaId = pooja.Id, PoojaVersion = pooja.Version, RevisionNumber = entry.RevisionNumber, Step = entry.Step, Note = entry.Note, ActorUserId = entry.ByUserId, CreatedAtUtc = entry.AtUtc
        });
    }

    private PoojaDetails Save(PoojaDetails pooja, PoojaLife life, DateTimeOffset now)
    {
        var record = dbContext.Poojas.Local.Single(row => row.Id == pooja.Id);
        Write(record, life, now);
        record.Version++;
        return pooja with { Life = life, Version = record.Version };
    }

    private PoojaRevision AddRevision(Guid poojaId, PoojaRevision revision, DateTimeOffset now)
    {
        var record = new PoojaRevisionRecord { Id = revision.Id, PoojaId = poojaId, Number = revision.Number, Status = revision.Status, CreatedByUserId = revision.CreatedByUserId, CreatedAtUtc = now, UpdatedAtUtc = now };
        Write(record, revision.Content);
        dbContext.PoojaRevisions.Add(record);
        var charges = revision.Content.Charges.Select((charge, index) => Write(new PoojaChargeRecord { Id = Guid.NewGuid(), RevisionId = record.Id }, charge, index + 1)).ToList();
        var samagri = revision.Content.Samagri.Select((item, index) => Write(new PoojaSamagriItemRecord { Id = Guid.NewGuid(), RevisionId = record.Id }, item, index + 1)).ToList();
        dbContext.PoojaCharges.AddRange(charges);
        dbContext.PoojaSamagriItems.AddRange(samagri);
        return PoojaRows.ToRevision(record, record.Status, charges, samagri);
    }

    /// <summary>As many rows as the new list needs: the first ones are used again, the others are added or removed. So no position is ever taken twice while it is saved.</summary>
    private static List<PoojaChargeRecord> Replace(DbSet<PoojaChargeRecord> set, Guid revisionId, int count)
    {
        var rows = set.Local.Where(row => row.RevisionId == revisionId).OrderBy(row => row.Position).ToList();
        set.RemoveRange(rows.Skip(count));
        var added = Enumerable.Range(0, Math.Max(0, count - rows.Count)).Select(_ => new PoojaChargeRecord { Id = Guid.NewGuid(), RevisionId = revisionId }).ToList();
        set.AddRange(added);
        return [.. rows.Take(count), .. added];
    }

    /// <inheritdoc cref="Replace(DbSet{PoojaChargeRecord}, Guid, int)"/>
    private static List<PoojaSamagriItemRecord> Replace(DbSet<PoojaSamagriItemRecord> set, Guid revisionId, int count)
    {
        var rows = set.Local.Where(row => row.RevisionId == revisionId).OrderBy(row => row.Position).ToList();
        set.RemoveRange(rows.Skip(count));
        var added = Enumerable.Range(0, Math.Max(0, count - rows.Count)).Select(_ => new PoojaSamagriItemRecord { Id = Guid.NewGuid(), RevisionId = revisionId }).ToList();
        set.AddRange(added);
        return [.. rows.Take(count), .. added];
    }

    // ---- reading ----

    public async Task<PoojaDetails?> GetAsync(Guid poojaId, CancellationToken cancellationToken)
    {
        // Version and states in one statement, and the content after it: if the content is newer, a decision with this version is refused.
        var found = await WithLastRevision(dbContext.Poojas.Where(row => row.Id == poojaId)).SingleOrDefaultAsync(cancellationToken);
        if (found is null) return null;
        var (pooja, status) = (found.Pooja, found.Revision.Status);
        var numbers = new[] { pooja.LiveRevisionNumber, pooja.LastRevisionNumber };
        var revisions = await PoojaRows.ReadAsync(dbContext, dbContext.PoojaRevisions.Where(row => row.PoojaId == poojaId && numbers.Contains(row.Number)),
            row => row.Number == pooja.LastRevisionNumber ? status : PoojaRevisionStatus.Released, cancellationToken);
        return ToDetails(pooja, revisions);
    }

    public async Task<(IReadOnlyList<PoojaListItem> Items, int TotalCount)> SearchAsync(PoojaSearch query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var poojas = dbContext.Poojas.AsQueryable();
        if (query.Publication is { } publication) poojas = poojas.Where(row => row.Publication == publication);
        if (query.Revision is not null) poojas = poojas.Where(row => row.Publication != PoojaPublication.Archived);
        var pairs = WithLastRevision(poojas);
        if (query.Revision is { } status) pairs = pairs.Where(pair => pair.Revision.Status == status);
        if (query.CategoryId is { } categoryId) pairs = pairs.Where(pair => pair.Revision.CategoryId == categoryId);
        if (query.Search is { } search)
        {
            var pattern = PoojaRows.Pattern(search);
            pairs = pairs.Where(pair => EF.Functions.Like(pair.Revision.Name, pattern, "\\") || EF.Functions.Like(pair.Revision.ShortDescription, pattern, "\\"));
        }
        var total = await pairs.CountAsync(cancellationToken);
        var page = await pairs.OrderByDescending(pair => pair.Pooja.UpdatedAtUtc).ThenBy(pair => pair.Pooja.Id).Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToListAsync(cancellationToken);
        return ([.. page.Select(pair => new PoojaListItem(pair.Pooja.Id, ToLife(pair.Pooja, pair.Revision.Status), pair.Revision.Name, pair.Revision.CategoryId, pair.Revision.DurationMinutes,
            pair.Revision.RequiredPandits, pair.Revision.BasePriceMinor, pair.Pooja.UpdatedAtUtc))], total);
    }

    public async Task<IReadOnlyList<PoojaReference>> ListReferencesAsync(IReadOnlyCollection<Guid> poojaIds, CancellationToken cancellationToken) =>
        [.. (await dbContext.Poojas.AsNoTracking().Where(row => poojaIds.Contains(row.Id))
                // Without a released revision the first one is the only one.
                .Join(dbContext.PoojaRevisions, pooja => new { PoojaId = pooja.Id, Number = pooja.LiveRevisionNumber == 0 ? 1 : pooja.LiveRevisionNumber }, revision => new { revision.PoojaId, revision.Number },
                    (pooja, revision) => new { pooja.Id, revision.Name, pooja.Publication })
                .OrderBy(row => row.Name).ThenBy(row => row.Id).ToListAsync(cancellationToken)).Select(row => new PoojaReference(row.Id, row.Name, row.Publication == PoojaPublication.Archived))];

    public async Task<IReadOnlyList<PoojaRevision>> ListRevisionsAsync(Guid poojaId, CancellationToken cancellationToken) =>
        await PoojaRows.ReadAsync(dbContext, dbContext.PoojaRevisions.Where(row => row.PoojaId == poojaId), row => row.Status, cancellationToken);

    public async Task<IReadOnlyList<PoojaEvent>> ListEventsAsync(Guid poojaId, CancellationToken cancellationToken) =>
        await dbContext.PoojaEvents.AsNoTracking().Where(row => row.PoojaId == poojaId).OrderBy(row => row.PoojaVersion)
            .Select(row => new PoojaEvent(row.Step, row.RevisionNumber, row.Note, row.ActorUserId, row.CreatedAtUtc)).ToListAsync(cancellationToken);

    private sealed class Pair
    {
        public required PoojaRecord Pooja { get; init; }
        public required PoojaRevisionRecord Revision { get; init; }
    }

    private IQueryable<Pair> WithLastRevision(IQueryable<PoojaRecord> poojas) => poojas.AsNoTracking()
        .Join(dbContext.PoojaRevisions.AsNoTracking(), pooja => new { PoojaId = pooja.Id, Number = pooja.LastRevisionNumber }, revision => new { revision.PoojaId, revision.Number },
            (pooja, revision) => new Pair { Pooja = pooja, Revision = revision });

    // ---- rows and snapshots ----

    private static PoojaDetails ToDetails(PoojaRecord pooja, IReadOnlyList<PoojaRevision> revisions)
    {
        var life = ToLife(pooja, revisions.Single(revision => revision.Number == pooja.LastRevisionNumber).Status);
        return new PoojaDetails(pooja.Id, life, pooja.Version, revisions.SingleOrDefault(revision => revision.Number == life.LiveNumber), revisions.SingleOrDefault(revision => revision.Number == life.WorkingNumber), pooja.CreatedAtUtc);
    }

    private static PoojaLife ToLife(PoojaRecord row, PoojaRevisionStatus lastStatus) => PoojaLife.Restore(row.Publication, row.LiveRevisionNumber, row.LastRevisionNumber, lastStatus);

    private static PoojaCategory ToCategory(PoojaCategoryRecord row, int published) => new(row.Id, new PoojaCategoryInput(row.Name, row.Description, row.DisplayOrder), row.IsActive, row.Version, published, row.UpdatedAtUtc);

    private static void Write(PoojaCategoryRecord record, PoojaCategory category, DateTimeOffset now) =>
        (record.Name, record.Description, record.DisplayOrder, record.IsActive, record.UpdatedAtUtc) = (category.Input.Name, category.Input.Description, category.Input.DisplayOrder, category.IsActive, now);

    private static void Write(PoojaRecord record, PoojaLife life, DateTimeOffset now) =>
        (record.Publication, record.LiveRevisionNumber, record.LastRevisionNumber, record.UpdatedAtUtc) = (life.Publication, life.LiveNumber, life.LastNumber, now);

    private static void Write(PoojaRevisionRecord record, PoojaContent content)
    {
        (record.CategoryId, record.Name, record.ShortDescription, record.Description) = (content.CategoryId, content.Name, content.ShortDescription, content.Description);
        (record.Instructions, record.LocationNotes, record.DurationMinutes, record.RequiredPandits) = (content.Instructions, content.LocationNotes, content.DurationMinutes, content.RequiredPandits);
        (record.BasePriceMinor, record.SamagriArrangement, record.DisplayOrder) = (content.BasePriceMinor, content.SamagriArrangement, content.DisplayOrder);
        record.Languages = [.. content.Languages];
    }

    private static PoojaChargeRecord Write(PoojaChargeRecord record, PoojaCharge charge, int position)
    {
        (record.Position, record.Name, record.Description, record.AmountMinor) = (position, charge.Name, charge.Description, charge.AmountMinor);
        return record;
    }

    private static PoojaSamagriItemRecord Write(PoojaSamagriItemRecord record, PoojaSamagriItem item, int position)
    {
        (record.Position, record.Name, record.Description, record.Quantity) = (position, item.Name, item.Description, item.Quantity);
        (record.Unit, record.IsMandatory, record.SuppliedBy, record.ProductId) = (item.Unit, item.IsMandatory, item.SuppliedBy, item.ProductId);
        return record;
    }
}

/// <summary>Reading that administrators and customers have in common.</summary>
internal static class PoojaRows
{
    /// <summary>By number. The parts are read with one statement each.</summary>
    public static async Task<List<PoojaRevision>> ReadAsync(DharmaDbContext dbContext, IQueryable<PoojaRevisionRecord> query, Func<PoojaRevisionRecord, PoojaRevisionStatus> status, CancellationToken cancellationToken)
    {
        var rows = await query.AsNoTracking().OrderBy(row => row.Number).ToListAsync(cancellationToken);
        var ids = rows.Select(row => row.Id).ToList();
        var charges = await dbContext.PoojaCharges.AsNoTracking().Where(row => ids.Contains(row.RevisionId)).ToListAsync(cancellationToken);
        var samagri = await dbContext.PoojaSamagriItems.AsNoTracking().Where(row => ids.Contains(row.RevisionId)).ToListAsync(cancellationToken);
        return [.. rows.Select(row => ToRevision(row, status(row), charges, samagri))];
    }

    public static PoojaRevision ToRevision(PoojaRevisionRecord row, PoojaRevisionStatus status, IEnumerable<PoojaChargeRecord> charges, IEnumerable<PoojaSamagriItemRecord> samagri) =>
        new(row.Id, row.Number, status, new PoojaContent(row.CategoryId, row.Name, row.ShortDescription, row.Description, row.Instructions, row.LocationNotes, row.DurationMinutes, row.RequiredPandits,
            [.. row.Languages], row.BasePriceMinor,
            [.. charges.Where(charge => charge.RevisionId == row.Id).OrderBy(charge => charge.Position).Select(charge => new PoojaCharge(charge.Name, charge.Description, charge.AmountMinor) { Id = charge.Id })],
            row.SamagriArrangement,
            [.. samagri.Where(item => item.RevisionId == row.Id).OrderBy(item => item.Position)
                .Select(item => new PoojaSamagriItem(item.Name, item.Description, item.Quantity, item.Unit, item.IsMandatory, item.SuppliedBy, item.ProductId) { Id = item.Id })],
            row.DisplayOrder), row.CreatedByUserId, row.UpdatedAtUtc);

    /// <summary>What was typed is searched as it is, also with <c>%</c> and <c>_</c>.</summary>
    public static string Pattern(string search) =>
        "%" + search.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%";
}
