namespace Dharma.SharedKernel.Abstractions;

/// <summary>
/// What another module may show administrators about a user. The phone number is masked (country
/// code and last four digits, e.g. <c>+91******3210</c>); the full number never leaves the Identity
/// module through this contract.
/// </summary>
public sealed record UserSummary(Guid UserId, string? DisplayName, string MaskedPhone, bool IsActive);

/// <summary>
/// Published by Identity so that other modules can show who a user is (for example the owner of a
/// shop) without reading Identity's tables.
/// </summary>
public interface IUserSummaryQuery
{
    /// <summary>
    /// Summaries of those of <paramref name="userIds"/> that exist, keyed by user id; unknown ids are
    /// left out. One batched read however many ids are given, so callers pass a page's worth.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, UserSummary>> GetUserSummariesAsync(IReadOnlyCollection<Guid> userIds, CancellationToken cancellationToken = default);
}
