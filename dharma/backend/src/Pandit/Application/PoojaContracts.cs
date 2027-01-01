using Dharma.Pandit.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Pandit.Application;

/// <param name="Name">Unique, whatever its upper and lower case.</param>
/// <param name="Description">Optional.</param>
/// <param name="DisplayOrder">Small numbers first, then by name.</param>
public sealed record PoojaCategoryInput(string Name, string? Description, int DisplayOrder);

/// <param name="Id">The category.</param>
/// <param name="Input">What was entered.</param>
/// <param name="IsActive">Customers see an inactive category and its Poojas nowhere.</param>
/// <param name="Version">For <c>If-Match</c>.</param>
/// <param name="PublishedPoojas">How many published Poojas are in it.</param>
/// <param name="UpdatedAtUtc">The last change.</param>
public sealed record PoojaCategory(Guid Id, PoojaCategoryInput Input, bool IsActive, long Version, int PublishedPoojas, DateTimeOffset UpdatedAtUtc);

/// <summary>Something the customer may choose in addition. Whatever is not optional belongs into the base price, so that no charge surprises anybody.</summary>
/// <param name="Name">For customers.</param>
/// <param name="Description">What it is for. Required.</param>
/// <param name="AmountMinor">Paise.</param>
public sealed record PoojaCharge(string Name, string Description, long AmountMinor)
{
    /// <summary>Of the stored row; empty for something that was typed in.</summary>
    public Guid Id { get; init; }
}

/// <summary>One line of the checklist.</summary>
/// <param name="Name">For customers and Pandits.</param>
/// <param name="Description">How to prepare it. Optional.</param>
/// <param name="Quantity">Optional, up to three decimals.</param>
/// <param name="Unit">Only with a quantity.</param>
/// <param name="IsMandatory">Otherwise it is optional.</param>
/// <param name="SuppliedBy">Who brings it.</param>
/// <param name="ProductId">A product of the Pooja Samagri shop. Only a reference: price and stock are never copied.</param>
public sealed record PoojaSamagriItem(string Name, string? Description, decimal? Quantity, string? Unit, bool IsMandatory, SamagriSupplier SuppliedBy, Guid? ProductId)
{
    /// <summary>Without trailing zeros: the column stores three decimals, but nobody typed 1.500 kg.</summary>
    public decimal? Quantity { get; init; } = Quantity / 1.0000000000000000000000000000m;

    /// <summary>Of the stored row; empty for something that was typed in.</summary>
    public Guid Id { get; init; }
}

/// <summary>Everything about a Pooja that customers may see. It is approved and published as a whole.</summary>
/// <param name="CategoryId">Its category.</param>
/// <param name="Name">The name.</param>
/// <param name="ShortDescription">For lists.</param>
/// <param name="Description">The whole description.</param>
/// <param name="Instructions">What the customer prepares. Optional.</param>
/// <param name="LocationNotes">What the place must offer, for example room for a fire. Optional.</param>
/// <param name="DurationMinutes">In steps of 15.</param>
/// <param name="RequiredPandits">At least one.</param>
/// <param name="Languages">Possible languages of the ceremony. May be empty.</param>
/// <param name="BasePriceMinor">Paise. For the whole Pooja with all its Pandits.</param>
/// <param name="Charges">Optional additional charges, in order.</param>
/// <param name="SamagriArrangement">Who arranges the samagri in general. A line of the checklist can name somebody else.</param>
/// <param name="Samagri">The checklist, in order.</param>
/// <param name="DisplayOrder">Small numbers first, then by name.</param>
public sealed record PoojaContent(Guid CategoryId, string Name, string ShortDescription, string Description, string? Instructions, string? LocationNotes, int DurationMinutes, int RequiredPandits,
    IReadOnlyList<string> Languages, long BasePriceMinor, IReadOnlyList<PoojaCharge> Charges, SamagriSupplier SamagriArrangement, IReadOnlyList<PoojaSamagriItem> Samagri, int DisplayOrder);

/// <param name="Id">The revision.</param>
/// <param name="Number">From 1 on, for each Pooja.</param>
/// <param name="Status">Where it stands.</param>
/// <param name="Content">The content.</param>
/// <param name="CreatedByUserId">Who began it.</param>
/// <param name="UpdatedAtUtc">The last change of content or status.</param>
public sealed record PoojaRevision(Guid Id, int Number, PoojaRevisionStatus Status, PoojaContent Content, Guid CreatedByUserId, DateTimeOffset UpdatedAtUtc);

/// <param name="Id">The Pooja.</param>
/// <param name="Life">Its state.</param>
/// <param name="Version">For <c>If-Match</c>. It increases with every change, also of the draft.</param>
/// <param name="Live">The latest released revision. Customers see it only while the Pooja is published.</param>
/// <param name="Working">The revision that is being worked on.</param>
/// <param name="CreatedAtUtc">When it was created.</param>
public sealed record PoojaDetails(Guid Id, PoojaLife Life, long Version, PoojaRevision? Live, PoojaRevision? Working, DateTimeOffset CreatedAtUtc);

/// <summary>A Pooja in the list of administrators, with the content of its latest revision.</summary>
public sealed record PoojaListItem(Guid Id, PoojaLife Life, string Name, Guid CategoryId, int DurationMinutes, int RequiredPandits, long BasePriceMinor, DateTimeOffset UpdatedAtUtc);

public sealed record PoojaSearchPage(IReadOnlyList<PoojaListItem> Items, int Page, int PageSize, int TotalCount);

/// <param name="Step">What happened.</param>
/// <param name="RevisionNumber">The revision it was about.</param>
/// <param name="Note">Internal. Never for customers or Pandits.</param>
/// <param name="ByUserId">The administrator.</param>
/// <param name="AtUtc">When.</param>
public sealed record PoojaEvent(PoojaStep Step, int RevisionNumber, string? Note, Guid ByUserId, DateTimeOffset AtUtc);

/// <summary>
/// The catalogue of Poojas for administrators. The API must check its administrator policy before it calls a method, and its policy for content
/// approvers before those marked with "approver". Every change is one transaction with its audit record and compares the version that the caller saw.
/// </summary>
public interface IPoojaAdministrationService
{
    Task<IReadOnlyList<PoojaCategory>> ListCategoriesAsync(CancellationToken cancellationToken = default);
    /// <summary>Approver. It starts inactive.</summary>
    Task<PoojaCategory> CreateCategoryAsync(AuditActor approver, PoojaCategoryInput input, CancellationToken cancellationToken = default);
    /// <summary>Approver. Categories have no draft: an active one changes for customers at once.</summary>
    Task<PoojaCategory> UpdateCategoryAsync(AuditActor approver, Guid categoryId, PoojaCategoryInput input, string? ifMatch, CancellationToken cancellationToken = default);
    /// <summary>Approver.</summary>
    Task<PoojaCategory> SetCategoryActiveAsync(AuditActor approver, Guid categoryId, bool active, string? ifMatch, CancellationToken cancellationToken = default);

    /// <summary>The latest change first.</summary>
    Task<PoojaSearchPage> ListAsync(PoojaSearch query, CancellationToken cancellationToken = default);
    Task<PoojaDetails> GetAsync(Guid poojaId, CancellationToken cancellationToken = default);
    /// <summary>Every revision, the first one first.</summary>
    Task<IReadOnlyList<PoojaRevision>> ListRevisionsAsync(Guid poojaId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PoojaEvent>> ListEventsAsync(Guid poojaId, CancellationToken cancellationToken = default);

    /// <summary>A Pooja with the draft 1.</summary>
    Task<PoojaDetails> CreateAsync(AuditActor administrator, PoojaContent content, CancellationToken cancellationToken = default);
    /// <summary>Begins the next revision as a copy of the released one.</summary>
    Task<PoojaDetails> StartRevisionAsync(AuditActor administrator, Guid poojaId, string? ifMatch, CancellationToken cancellationToken = default);
    /// <summary>Replaces the whole content of a draft or a rejected revision, with charges and checklist.</summary>
    Task<PoojaDetails> UpdateDraftAsync(AuditActor administrator, Guid poojaId, PoojaContent content, string? ifMatch, CancellationToken cancellationToken = default);
    Task<PoojaDetails> SubmitAsync(AuditActor administrator, Guid poojaId, string? ifMatch, CancellationToken cancellationToken = default);
    Task<PoojaDetails> WithdrawAsync(AuditActor administrator, Guid poojaId, string? ifMatch, CancellationToken cancellationToken = default);

    /// <summary>Approver. The version guarantees that exactly the content is approved that was looked at.</summary>
    Task<PoojaDetails> ApproveAsync(AuditActor approver, Guid poojaId, string? ifMatch, CancellationToken cancellationToken = default);
    /// <summary>Approver. The note is required and internal.</summary>
    Task<PoojaDetails> RejectAsync(AuditActor approver, Guid poojaId, string? note, string? ifMatch, CancellationToken cancellationToken = default);
    /// <summary>Approver. Needs an active category.</summary>
    Task<PoojaDetails> PublishAsync(AuditActor approver, Guid poojaId, int revisionNumber, string? ifMatch, CancellationToken cancellationToken = default);
    /// <summary>Approver.</summary>
    Task<PoojaDetails> UnpublishAsync(AuditActor approver, Guid poojaId, string? note, string? ifMatch, CancellationToken cancellationToken = default);
    /// <summary>Approver. Final.</summary>
    Task<PoojaDetails> ArchiveAsync(AuditActor approver, Guid poojaId, string? note, string? ifMatch, CancellationToken cancellationToken = default);

    /// <summary>The products that a checklist names, for display.</summary>
    Task<IReadOnlyDictionary<Guid, RetailProductReference>> FindProductsAsync(IEnumerable<PoojaRevision> revisions, CancellationToken cancellationToken = default);
}

/// <summary>What customers see: published Poojas in active categories, always one released revision as a whole. Reading only.</summary>
public interface IPoojaCatalogue
{
    Task<IReadOnlyList<PoojaCategory>> ListCategoriesAsync(CancellationToken cancellationToken = default);
    Task<PublishedPoojaPage> ListAsync(PublishedPoojaQuery query, CancellationToken cancellationToken = default);
    /// <summary>Null for everything that is not published now, whatever the reason.</summary>
    Task<PublishedPooja?> FindAsync(Guid poojaId, CancellationToken cancellationToken = default);
    /// <summary>Those of the Poojas that are published now, with what a free time depends on.</summary>
    Task<IReadOnlyDictionary<Guid, PoojaTerms>> FindTermsAsync(IReadOnlyCollection<Guid> poojaIds, CancellationToken cancellationToken = default);
}

/// <summary>From the released revision. A client never sends these values.</summary>
public sealed record PoojaTerms(Guid RevisionId, int DurationMinutes, int RequiredPandits);

/// <param name="IsOn">Whether customers can read the catalogue at all. Administrators always can.</param>
public sealed record PoojaCatalogueSwitch(bool IsOn);

/// <param name="Id">The Pooja.</param>
/// <param name="Revision">The released revision.</param>
/// <param name="CategoryName">Of its category.</param>
/// <param name="ProductsOnSale">Those of the linked products that customers can see in the shop now. Empty in a list.</param>
public sealed record PublishedPooja(Guid Id, PoojaRevision Revision, string CategoryName, IReadOnlySet<Guid> ProductsOnSale);

public sealed record PublishedPoojaPage(IReadOnlyList<PublishedPooja> Items, int Page, int PageSize, int TotalCount);
