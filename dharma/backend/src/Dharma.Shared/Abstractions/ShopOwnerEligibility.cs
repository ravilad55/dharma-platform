namespace Dharma.SharedKernel.Abstractions;

/// <summary>Whether a user may own a partner-operated pooja shop.</summary>
public enum ShopOwnerEligibility
{
    /// <summary>The user exists, is active and holds POOJA_SHOP.</summary>
    Eligible,
    UserNotFound,
    UserInactive,
    /// <summary>The user exists and is active but does not hold POOJA_SHOP.</summary>
    MissingShopRole
}

/// <summary>
/// The outcome of <see cref="IShopOwnerEligibilityCheck.LockAndCheckAsync"/>, together with the
/// role-assignment lock. Dispose it when the surrounding transaction ends (with <c>await using</c>
/// inside the transaction body), never earlier: the lock is what stops a concurrent removal of
/// POOJA_SHOP between this check and the commit of the ownership change.
/// </summary>
public sealed class ShopOwnerCheck(ShopOwnerEligibility eligibility, IAsyncDisposable roleLock) : IAsyncDisposable
{
    public ShopOwnerEligibility Eligibility { get; } = eligibility;

    public bool IsEligible => Eligibility == ShopOwnerEligibility.Eligible;

    public ValueTask DisposeAsync() => roleLock.DisposeAsync();
}

/// <summary>
/// Lets the PoojaSamagri module check a prospective shop owner without depending on the Identity
/// module (the counterpart of <see cref="IShopOwnershipQuery"/>, which Identity uses to refuse
/// removing POOJA_SHOP from a current owner).
/// </summary>
public interface IShopOwnerEligibilityCheck
{
    /// <summary>
    /// Takes the same role-assignment lock that role changes take (held until the surrounding
    /// transaction ends), then reads the user's current state. Must be called inside the transaction
    /// that assigns the owner, before the ownership change is staged. The reads are locking reads, so
    /// the answer is current even if the transaction already read other data.
    /// </summary>
    Task<ShopOwnerCheck> LockAndCheckAsync(Guid userId, CancellationToken cancellationToken = default);
}
