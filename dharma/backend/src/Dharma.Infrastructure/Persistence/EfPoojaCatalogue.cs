using Dharma.Pandit.Application;
using Dharma.Pandit.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Dharma.Infrastructure.Persistence;

/// <inheritdoc cref="IPoojaCatalogue"/>
/// <remarks>Every read begins with <see cref="Visible"/>. The released revision that it finds never changes, so its parts always belong together.</remarks>
internal sealed class EfPoojaCatalogue(DharmaDbContext dbContext, IRetailProductReferences products) : IPoojaCatalogue
{
    private sealed class Row
    {
        public required Guid PoojaId { get; init; }
        public required PoojaRevisionRecord Revision { get; init; }
        public required string CategoryName { get; init; }
        public required int CategoryOrder { get; init; }
    }

    /// <summary>The one place that decides what customers see.</summary>
    private IQueryable<Row> Visible() => dbContext.Poojas.AsNoTracking().Where(pooja => pooja.Publication == PoojaPublication.Published)
        .Join(dbContext.PoojaRevisions.AsNoTracking().Where(revision => revision.Status == PoojaRevisionStatus.Released),
            pooja => new { PoojaId = pooja.Id, Number = pooja.LiveRevisionNumber }, revision => new { revision.PoojaId, revision.Number }, (pooja, revision) => revision)
        .Join(dbContext.PoojaCategories.AsNoTracking().Where(category => category.IsActive), revision => revision.CategoryId, category => category.Id,
            (revision, category) => new Row { PoojaId = revision.PoojaId, Revision = revision, CategoryName = category.Name, CategoryOrder = category.DisplayOrder });

    public async Task<IReadOnlyList<PoojaCategory>> ListCategoriesAsync(CancellationToken cancellationToken = default)
    {
        var rows = await dbContext.PoojaCategories.AsNoTracking().Where(category => category.IsActive).OrderBy(category => category.DisplayOrder).ThenBy(category => category.Name).ThenBy(category => category.Id).ToListAsync(cancellationToken);
        var counts = await Visible().GroupBy(row => row.Revision.CategoryId).Select(group => new { group.Key, Count = group.Count() }).ToDictionaryAsync(group => group.Key, group => group.Count, cancellationToken);
        return [.. rows.Select(row => new PoojaCategory(row.Id, new PoojaCategoryInput(row.Name, row.Description, row.DisplayOrder), row.IsActive, row.Version, counts.GetValueOrDefault(row.Id), row.UpdatedAtUtc))];
    }

    public async Task<PublishedPoojaPage> ListAsync(PublishedPoojaQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var rows = Visible();
        if (query.CategoryId is { } categoryId) rows = rows.Where(row => row.Revision.CategoryId == categoryId);
        if (query.Search is { } search)
        {
            var pattern = PoojaRows.Pattern(search);
            rows = rows.Where(row => EF.Functions.Like(row.Revision.Name, pattern, "\\") || EF.Functions.Like(row.Revision.ShortDescription, pattern, "\\"));
        }
        var total = await rows.CountAsync(cancellationToken);
        var page = await rows.OrderBy(row => row.CategoryOrder).ThenBy(row => row.CategoryName).ThenBy(row => row.Revision.DisplayOrder).ThenBy(row => row.Revision.Name).ThenBy(row => row.PoojaId)
            .Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToListAsync(cancellationToken);
        var ids = page.Select(row => row.Revision.Id).ToList();
        // A list shows whether there are additional charges, but not the checklist.
        var charges = await dbContext.PoojaCharges.AsNoTracking().Where(charge => ids.Contains(charge.RevisionId)).ToListAsync(cancellationToken);
        return new PublishedPoojaPage([.. page.Select(row => new PublishedPooja(row.PoojaId, PoojaRows.ToRevision(row.Revision, row.Revision.Status, charges, []), row.CategoryName, new HashSet<Guid>()))], query.Page, query.PageSize, total);
    }

    public async Task<PublishedPooja?> FindAsync(Guid poojaId, CancellationToken cancellationToken = default)
    {
        if (await Visible().SingleOrDefaultAsync(row => row.PoojaId == poojaId, cancellationToken) is not { } found) return null;
        var revision = (await PoojaRows.ReadAsync(dbContext, dbContext.PoojaRevisions.Where(row => row.Id == found.Revision.Id), row => row.Status, cancellationToken)).Single();
        var linked = await products.FindAsync([.. revision.Content.Samagri.Select(item => item.ProductId).OfType<Guid>().Distinct()], cancellationToken);
        return new PublishedPooja(poojaId, revision, found.CategoryName, linked.Values.Where(product => product.IsVisibleToCustomers).Select(product => product.Id).ToHashSet());
    }

    public async Task<IReadOnlyDictionary<Guid, PoojaTerms>> FindTermsAsync(IReadOnlyCollection<Guid> poojaIds, CancellationToken cancellationToken = default) =>
        await Visible().Where(row => poojaIds.Contains(row.PoojaId)).Select(row => new { row.PoojaId, row.Revision.Id, row.Revision.DurationMinutes, row.Revision.RequiredPandits })
            .ToDictionaryAsync(row => row.PoojaId, row => new PoojaTerms(row.Id, row.DurationMinutes, row.RequiredPandits), cancellationToken);
}
