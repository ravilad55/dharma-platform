using System.Globalization;
using Dharma.Pandit.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Pandit.Application;

internal sealed class PoojaAdministrationService(IPanditTransactions transactions, IPoojaStore reads, IRetailProductReferences products) : IPoojaAdministrationService
{
    // ---- categories ----

    public Task<IReadOnlyList<PoojaCategory>> ListCategoriesAsync(CancellationToken cancellationToken = default) => reads.ListCategoriesAsync(cancellationToken);

    public Task<PoojaCategory> CreateCategoryAsync(AuditActor approver, PoojaCategoryInput input, CancellationToken cancellationToken = default)
    {
        var cleaned = PoojaInput.Clean(input);
        var categoryId = Guid.NewGuid();
        return transactions.RunAsync(CategoryCommand(approver, "create", categoryId), async (unit, ct) =>
        {
            await unit.RequireActiveAdministratorAsync(ct);
            var now = unit.Now;
            var category = new PoojaCategory(categoryId, cleaned, IsActive: false, Version: 1, PublishedPoojas: 0, now);
            unit.Poojas.StageNewCategory(category, approver.UserId, now);
            unit.Record(now, null, CategoryValues(category));
            return category;
        }, cancellationToken);
    }

    public Task<PoojaCategory> UpdateCategoryAsync(AuditActor approver, Guid categoryId, PoojaCategoryInput input, string? ifMatch, CancellationToken cancellationToken = default)
    {
        var cleaned = PoojaInput.Clean(input);
        return ChangeCategoryAsync(CategoryCommand(approver, "update", categoryId), ifMatch, category => category with { Input = cleaned }, cancellationToken);
    }

    public Task<PoojaCategory> SetCategoryActiveAsync(AuditActor approver, Guid categoryId, bool active, string? ifMatch, CancellationToken cancellationToken = default) =>
        ChangeCategoryAsync(CategoryCommand(approver, active ? "activate" : "deactivate", categoryId), ifMatch, category => category with { IsActive = active }, cancellationToken);

    private Task<PoojaCategory> ChangeCategoryAsync(PanditCommand command, string? ifMatch, Func<PoojaCategory, PoojaCategory> change, CancellationToken cancellationToken)
    {
        var expected = PoojaETag.RequireCategory(ifMatch);
        return transactions.RunAsync(command, async (unit, ct) =>
        {
            await unit.RequireActiveAdministratorAsync(ct);
            var category = await unit.Poojas.LockCategoryAsync(command.TargetId, forChange: true, ct) ?? throw PoojaErrors.CategoryNotFound();
            PanditETag.RequireCurrent(expected, category.Version);
            var changed = change(category);
            // Nothing changes, so there is nothing to audit either.
            if (changed == category) return category;
            var now = unit.Now;
            var saved = unit.Poojas.StageCategory(changed, now);
            unit.Record(now, CategoryValues(category), CategoryValues(saved));
            return saved;
        }, cancellationToken);
    }

    // ---- reading ----

    public async Task<PoojaSearchPage> ListAsync(PoojaSearch query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var (items, total) = await reads.SearchAsync(query, cancellationToken);
        return new PoojaSearchPage(items, query.Page, query.PageSize, total);
    }

    public async Task<PoojaDetails> GetAsync(Guid poojaId, CancellationToken cancellationToken = default) => await reads.GetAsync(poojaId, cancellationToken) ?? throw PoojaErrors.NotFound();

    // A Pooja always has a revision and a first event, so an empty list means that there is no such Pooja.
    public async Task<IReadOnlyList<PoojaRevision>> ListRevisionsAsync(Guid poojaId, CancellationToken cancellationToken = default) =>
        await reads.ListRevisionsAsync(poojaId, cancellationToken) is { Count: > 0 } revisions ? revisions : throw PoojaErrors.NotFound();

    public async Task<IReadOnlyList<PoojaEvent>> ListEventsAsync(Guid poojaId, CancellationToken cancellationToken = default) =>
        await reads.ListEventsAsync(poojaId, cancellationToken) is { Count: > 0 } events ? events : throw PoojaErrors.NotFound();

    public Task<IReadOnlyDictionary<Guid, RetailProductReference>> FindProductsAsync(IEnumerable<PoojaRevision> revisions, CancellationToken cancellationToken = default) =>
        products.FindAsync([.. revisions.SelectMany(revision => revision.Content.Samagri).Select(item => item.ProductId).OfType<Guid>().Distinct()], cancellationToken);

    // ---- drafts ----

    public Task<PoojaDetails> CreateAsync(AuditActor administrator, PoojaContent content, CancellationToken cancellationToken = default)
    {
        var cleaned = PoojaInput.Clean(content);
        var poojaId = Guid.NewGuid();
        return transactions.RunAsync(PoojaCommand(administrator, "create", poojaId), async (unit, ct) =>
        {
            await unit.RequireActiveAdministratorAsync(ct);
            await RequireReferencesAsync(unit, cleaned, ct);
            var now = unit.Now;
            var life = PoojaLife.Create();
            var pooja = new PoojaDetails(poojaId, life, Version: 1, Live: null, new PoojaRevision(Guid.NewGuid(), life.LastNumber, life.LastStatus, cleaned, administrator.UserId, now), now);
            unit.Poojas.StageNew(pooja, now);
            unit.Poojas.StageEvent(pooja, new PoojaEvent(PoojaStep.Created, life.LastNumber, null, administrator.UserId, now));
            unit.Record(now, null, new Dictionary<string, string?>(PriceValues(cleaned), StringComparer.Ordinal) { ["categoryId"] = cleaned.CategoryId.ToString(), ["status"] = PoojaCodes.Of(life.LastStatus) });
            return pooja;
        }, cancellationToken);
    }

    public Task<PoojaDetails> StartRevisionAsync(AuditActor administrator, Guid poojaId, string? ifMatch, CancellationToken cancellationToken = default) =>
        ChangeAsync(PoojaCommand(administrator, "revision.start", poojaId), ifMatch, (unit, pooja, now, _) =>
        {
            var saved = unit.Poojas.StageRevision(pooja, pooja.Life.StartRevision(), administrator.UserId, now);
            StageStep(unit, pooja, saved, PoojaStep.RevisionStarted, saved.Life.LastNumber, null, now);
            return Task.FromResult(saved);
        }, cancellationToken);

    public Task<PoojaDetails> UpdateDraftAsync(AuditActor administrator, Guid poojaId, PoojaContent content, string? ifMatch, CancellationToken cancellationToken = default)
    {
        var cleaned = PoojaInput.Clean(content);
        return ChangeAsync(PoojaCommand(administrator, "draft.update", poojaId), ifMatch, async (unit, pooja, now, ct) =>
        {
            var life = pooja.Life.Edit();
            var before = pooja.Working!.Content;
            var fields = PoojaInput.ChangedFields(before, cleaned);
            if (fields.Count == 0 && life == pooja.Life) return pooja;
            await RequireReferencesAsync(unit, cleaned, ct);
            var saved = unit.Poojas.StageContent(pooja, life, cleaned, now);
            var (from, to) = (Values(pooja, pooja.Life.LastNumber), Values(saved, saved.Life.LastNumber));
            foreach (var (key, value) in PriceValues(before)) from[key] = value;
            foreach (var (key, value) in PriceValues(cleaned)) to[key] = value;
            to["changedFields"] = string.Join(',', fields);
            unit.Record(now, from, to);
            return saved;
        }, cancellationToken);
    }

    public Task<PoojaDetails> SubmitAsync(AuditActor administrator, Guid poojaId, string? ifMatch, CancellationToken cancellationToken = default) =>
        MoveAsync(PoojaCommand(administrator, "submit", poojaId), ifMatch, PoojaStep.Submitted, life => life.Submit(), null, cancellationToken);

    public Task<PoojaDetails> WithdrawAsync(AuditActor administrator, Guid poojaId, string? ifMatch, CancellationToken cancellationToken = default) =>
        MoveAsync(PoojaCommand(administrator, "withdraw", poojaId), ifMatch, PoojaStep.Withdrawn, life => life.Withdraw(), null, cancellationToken);

    // ---- decisions of a content approver ----

    public Task<PoojaDetails> ApproveAsync(AuditActor approver, Guid poojaId, string? ifMatch, CancellationToken cancellationToken = default) =>
        MoveAsync(PoojaCommand(approver, "approve", poojaId), ifMatch, PoojaStep.Approved, life => life.Approve(), null, cancellationToken);

    public Task<PoojaDetails> RejectAsync(AuditActor approver, Guid poojaId, string? note, string? ifMatch, CancellationToken cancellationToken = default) =>
        MoveAsync(PoojaCommand(approver, "reject", poojaId), ifMatch, PoojaStep.Rejected, life => life.Reject(), PoojaInput.Note(note, required: true), cancellationToken);

    public Task<PoojaDetails> PublishAsync(AuditActor approver, Guid poojaId, int revisionNumber, string? ifMatch, CancellationToken cancellationToken = default) =>
        ChangeAsync(PoojaCommand(approver, "publish", poojaId), ifMatch, async (unit, pooja, now, ct) =>
        {
            var life = pooja.Life.Publish(revisionNumber);
            var content = (pooja.Working?.Number == revisionNumber ? pooja.Working : pooja.Live)!.Content;
            // Locked until the commit, so that it cannot become inactive in between.
            if (await unit.Poojas.LockCategoryAsync(content.CategoryId, forChange: false, ct) is not { IsActive: true })
                throw new PanditException("pooja_category_inactive", 409, "The category of this Pooja is not active. Activate it first.");
            var saved = unit.Poojas.StageLife(pooja, life, now);
            StageStep(unit, pooja, saved, PoojaStep.Published, revisionNumber, null, now);
            return saved;
        }, cancellationToken);

    public Task<PoojaDetails> UnpublishAsync(AuditActor approver, Guid poojaId, string? note, string? ifMatch, CancellationToken cancellationToken = default) =>
        MoveAsync(PoojaCommand(approver, "unpublish", poojaId), ifMatch, PoojaStep.Unpublished, life => life.Unpublish(), PoojaInput.Note(note, required: false), cancellationToken);

    public Task<PoojaDetails> ArchiveAsync(AuditActor approver, Guid poojaId, string? note, string? ifMatch, CancellationToken cancellationToken = default) =>
        MoveAsync(PoojaCommand(approver, "archive", poojaId), ifMatch, PoojaStep.Archived, life => life.Archive(), PoojaInput.Note(note, required: false), cancellationToken);

    // ---- shared ----

    /// <summary>Changes only the state.</summary>
    private Task<PoojaDetails> MoveAsync(PanditCommand command, string? ifMatch, PoojaStep step, Func<PoojaLife, PoojaLife> move, string? note, CancellationToken cancellationToken) =>
        ChangeAsync(command, ifMatch, (unit, pooja, now, _) =>
        {
            var saved = unit.Poojas.StageLife(pooja, move(pooja.Life), now);
            // Taking it back from customers is about what they see; the other steps are about the latest revision.
            StageStep(unit, pooja, saved, step, step == PoojaStep.Unpublished ? pooja.Life.LiveNumber : pooja.Life.LastNumber, note, now);
            return Task.FromResult(saved);
        }, cancellationToken);

    /// <summary>Locks the Pooja and compares the version before anything is decided.</summary>
    private Task<PoojaDetails> ChangeAsync(PanditCommand command, string? ifMatch, Func<PanditUnit, PoojaDetails, DateTimeOffset, CancellationToken, Task<PoojaDetails>> change, CancellationToken cancellationToken)
    {
        var expected = PoojaETag.RequirePooja(ifMatch);
        return transactions.RunAsync(command, async (unit, ct) =>
        {
            await unit.RequireActiveAdministratorAsync(ct);
            var pooja = await unit.Poojas.LockAsync(command.TargetId, ct) ?? throw PoojaErrors.NotFound();
            PanditETag.RequireCurrent(expected, pooja.Version);
            return await change(unit, pooja, unit.Now, ct);
        }, cancellationToken);
    }

    /// <summary>One entry of the history and one of the audit. The audit never gets the note.</summary>
    private static void StageStep(PanditUnit unit, PoojaDetails before, PoojaDetails after, PoojaStep step, int revisionNumber, string? note, DateTimeOffset now)
    {
        unit.Poojas.StageEvent(after, new PoojaEvent(step, revisionNumber, note, unit.Command.Actor.UserId, now));
        unit.Record(now, Values(before, before.Life.LastNumber), Values(after, revisionNumber));
    }

    /// <summary>The category and every linked product must exist. Whether the product is on sale is a question for later and only shown.</summary>
    private static async Task RequireReferencesAsync(PanditUnit unit, PoojaContent content, CancellationToken cancellationToken)
    {
        if (await unit.Poojas.LockCategoryAsync(content.CategoryId, forChange: false, cancellationToken) is null) throw PoojaErrors.InvalidField("categoryId");
        var ids = content.Samagri.Select(item => item.ProductId).OfType<Guid>().ToHashSet();
        if (ids.Count == 0) return;
        var known = await unit.Products.FindAsync(ids, cancellationToken);
        for (var index = 0; index < content.Samagri.Count; index++)
            if (content.Samagri[index].ProductId is { } id && !known.ContainsKey(id)) throw PoojaErrors.InvalidField($"samagri[{index}].productId");
    }

    private static PanditCommand CategoryCommand(AuditActor actor, string action, Guid categoryId) =>
        new(actor, "pooja.category." + action, PanditCommand.PoojaCategory, categoryId) { Prefix = "pooja", DuplicateCode = "pooja_category_name_taken" };

    private static PanditCommand PoojaCommand(AuditActor actor, string action, Guid poojaId) => new(actor, "pooja." + action, PanditCommand.Pooja, poojaId) { Prefix = "pooja" };

    private static Dictionary<string, string?> CategoryValues(PoojaCategory category) => new(StringComparer.Ordinal)
    {
        ["name"] = category.Input.Name,
        ["displayOrder"] = category.Input.DisplayOrder.ToString(CultureInfo.InvariantCulture),
        ["active"] = category.IsActive ? "true" : "false"
    };

    private static Dictionary<string, string?> Values(PoojaDetails pooja, int revisionNumber) => new(StringComparer.Ordinal)
    {
        ["publication"] = PoojaCodes.Of(pooja.Life.Publication),
        ["status"] = PoojaCodes.Of(pooja.Life.LastStatus),
        ["liveRevision"] = pooja.Life.LiveNumber.ToString(CultureInfo.InvariantCulture),
        ["revision"] = revisionNumber.ToString(CultureInfo.InvariantCulture)
    };

    private static Dictionary<string, string?> PriceValues(PoojaContent content) => new(StringComparer.Ordinal)
    {
        ["basePriceMinor"] = content.BasePriceMinor.ToString(CultureInfo.InvariantCulture),
        ["chargesMinor"] = string.Join(',', content.Charges.Select(charge => charge.AmountMinor.ToString(CultureInfo.InvariantCulture)))
    };
}

/// <summary>ETags of the catalogue, in the form of <see cref="PanditETag"/> with letters of their own.</summary>
public static class PoojaETag
{
    public static string Pooja(long version) => PanditETag.Of('p', version);
    public static string Category(long version) => PanditETag.Of('c', version);

    internal static long RequirePooja(string? ifMatch) => PanditETag.Require(ifMatch, 'p');
    internal static long RequireCategory(string? ifMatch) => PanditETag.Require(ifMatch, 'c');
}
