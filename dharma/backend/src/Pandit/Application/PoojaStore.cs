using Dharma.Pandit.Domain;

namespace Dharma.Pandit.Application;

/// <param name="Id">The Pooja.</param>
/// <param name="Name">Of the released revision, or of the first draft as long as there is none.</param>
/// <param name="IsArchived">Final.</param>
internal sealed record PoojaReference(Guid Id, string Name, bool IsArchived);

/// <summary>
/// The tables of the Pooja catalogue. Locks and stages work inside the transaction of <see cref="IPanditTransactions"/>; everything staged is saved with
/// it. A command locks its Pooja before a category. The content of a released revision can never be staged again.
/// </summary>
internal interface IPoojaStore
{
    /// <summary>Exclusively for a change; otherwise shared, so that the category stays as it is until the end of the transaction.</summary>
    Task<PoojaCategory?> LockCategoryAsync(Guid categoryId, bool forChange, CancellationToken cancellationToken);
    /// <summary>The name is unique, also without a lock.</summary>
    void StageNewCategory(PoojaCategory category, Guid createdByUserId, DateTimeOffset now);
    /// <summary>The version increases by one.</summary>
    PoojaCategory StageCategory(PoojaCategory category, DateTimeOffset now);

    Task<PoojaDetails?> LockAsync(Guid poojaId, CancellationToken cancellationToken);
    /// <summary>Shared, for a booking: until the end of its transaction the Pooja can be neither withdrawn nor replaced.</summary>
    Task LockForBookingAsync(Guid poojaId, CancellationToken cancellationToken);
    /// <summary>With its draft 1.</summary>
    void StageNew(PoojaDetails pooja, DateTimeOffset now);
    /// <summary>Only the state. The version increases by one, as with the two below.</summary>
    PoojaDetails StageLife(PoojaDetails pooja, PoojaLife life, DateTimeOffset now);
    /// <summary>The next revision with a copy of the released content.</summary>
    PoojaDetails StageRevision(PoojaDetails pooja, PoojaLife life, Guid createdByUserId, DateTimeOffset now);
    /// <summary>The content of the revision that is being worked on.</summary>
    PoojaDetails StageContent(PoojaDetails pooja, PoojaLife life, PoojaContent content, DateTimeOffset now);
    /// <summary>One step for each version of the Pooja at most.</summary>
    void StageEvent(PoojaDetails pooja, PoojaEvent entry);

    Task<IReadOnlyList<PoojaCategory>> ListCategoriesAsync(CancellationToken cancellationToken);
    Task<PoojaDetails?> GetAsync(Guid poojaId, CancellationToken cancellationToken);
    Task<(IReadOnlyList<PoojaListItem> Items, int TotalCount)> SearchAsync(PoojaSearch query, CancellationToken cancellationToken);
    /// <summary>Those that exist, by name.</summary>
    Task<IReadOnlyList<PoojaReference>> ListReferencesAsync(IReadOnlyCollection<Guid> poojaIds, CancellationToken cancellationToken);
    Task<IReadOnlyList<PoojaRevision>> ListRevisionsAsync(Guid poojaId, CancellationToken cancellationToken);
    Task<IReadOnlyList<PoojaEvent>> ListEventsAsync(Guid poojaId, CancellationToken cancellationToken);
}
