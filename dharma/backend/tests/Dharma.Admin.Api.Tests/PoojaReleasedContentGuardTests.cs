using Dharma.Infrastructure.Persistence;
using Dharma.Pandit.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Dharma.Admin.Api.Tests;

/// <summary>The last line of defence in the application: DharmaDbContext refuses to save a change of a released revision. No database is used.</summary>
public sealed class PoojaReleasedContentGuardTests
{
    [Theory]
    [InlineData(PoojaRevisionStatus.Released, false)]
    [InlineData(PoojaRevisionStatus.Draft, true)]
    [InlineData(PoojaRevisionStatus.Approved, true)]
    public void TheDatabaseContext_RefusesEveryChangeOfAReleasedRevision(PoojaRevisionStatus status, bool allowed)
    {
        var id = Guid.NewGuid();
        PoojaRevisionRecord Revision() => new() { Id = id, PoojaId = Guid.NewGuid(), Number = 1, Status = status };
        var changes = new Action<DharmaDbContext>[]
        {
            db => db.Attach(Revision()).Entity.BasePriceMinor = 5,
            db => { db.Attach(Revision()); db.Add(new PoojaChargeRecord { Id = Guid.NewGuid(), RevisionId = id }); },
            db => { db.Attach(Revision()); db.Attach(new PoojaChargeRecord { Id = Guid.NewGuid(), RevisionId = id }).Entity.AmountMinor = 5; },
            db => { db.Attach(Revision()); db.Remove(new PoojaSamagriItemRecord { Id = Guid.NewGuid(), RevisionId = id }); }
        };
        foreach (var change in changes)
        {
            using var db = CreateContext();
            change(db);
            if (allowed) db.SaveChanges();
            else Assert.Contains("released", Assert.Throws<InvalidOperationException>(() => db.SaveChanges()).Message, StringComparison.Ordinal);
        }
        // Not even a draft is deleted, and a part without its revision cannot be checked, so it is refused.
        using var deleting = CreateContext();
        deleting.Remove(Revision());
        Assert.Throws<InvalidOperationException>(() => deleting.SaveChanges());
        using var alone = CreateContext();
        alone.Add(new PoojaSamagriItemRecord { Id = Guid.NewGuid(), RevisionId = id });
        Assert.Throws<InvalidOperationException>(() => alone.SaveChanges());
    }

    /// <summary>Releasing itself is a change of a revision that was not released before.</summary>
    [Fact]
    public void ReleasingAnApprovedRevision_IsAllowed()
    {
        using var db = CreateContext();
        db.Attach(new PoojaRevisionRecord { Id = Guid.NewGuid(), Number = 1, Status = PoojaRevisionStatus.Approved }).Entity.Status = PoojaRevisionStatus.Released;
        db.SaveChanges();
    }

    private static DharmaDbContext CreateContext() => new(new DbContextOptionsBuilder<DharmaDbContext>().UseMySql("Server=127.0.0.1;Port=1;", new MySqlServerVersion(new Version(8, 4, 0))).AddInterceptors(new StopBeforeTheDatabase()).Options);

    private sealed class StopBeforeTheDatabase : SaveChangesInterceptor
    {
        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result) => InterceptionResult<int>.SuppressWithResult(1);
    }
}
