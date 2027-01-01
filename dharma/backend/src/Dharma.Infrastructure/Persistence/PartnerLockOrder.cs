using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Dharma.Infrastructure.Persistence;

/// <summary>The lock order of everything around food partners (design §10.4). A command may skip a level but never goes back.</summary>
internal enum PartnerLock
{
    Organization = 1,
    Business = 2,
    Membership = 3,
    User = 4,
    /// <summary>A booking of a Pooja. Pooja and Pandits come after it, on the last level.</summary>
    Booking = 5,
    Outlet = 6
}

/// <summary>
/// Refuses a lock against the order before its statement is sent; otherwise the mistake would show only as a rare deadlock. One per scope,
/// shared by the stores that lock.
/// </summary>
internal sealed class PartnerLockOrder(DharmaDbContext dbContext)
{
    private Guid? transaction;
    private PartnerLock last;

    public void Before(PartnerLock level)
    {
        var current = dbContext.Database.CurrentTransaction;
        // With REPEATABLE READ, ordinary reads after a lock could still return old rows.
        if (current?.GetDbTransaction().IsolationLevel != IsolationLevel.ReadCommitted)
            throw new InvalidOperationException("Food partners are locked only inside a READ COMMITTED transaction.");
        if (transaction != current.TransactionId) (transaction, last) = (current.TransactionId, default);
        if (level < last) throw new InvalidOperationException($"Wrong lock order: {level} after {last}.");
        last = level;
    }
}
