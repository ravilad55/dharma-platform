using System.Diagnostics;
using Dharma.Restaurant.Application;
using Dharma.Restaurant.Domain;
using Microsoft.EntityFrameworkCore;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// O1 to O11 of the design: whatever happens at the same time, no change of members takes the last owner who can sign in away. In a race, both calls
/// wait for the organisation's lock before either of them gets it.
/// </summary>
public sealed class FoodOwnershipMySqlTests(FoodFixture fixture) : IClassFixture<FoodFixture>
{
    [Fact]
    public async Task O1_TwoOwnersRevokedAtTheSameTime_OneStays()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (business, a, b) = await TwoOwnersAsync(host);
        var outcomes = await host.RaceAsync(Organization(business), () => Revoke(host, a), () => Revoke(host, b));
        Assert.Equal(["last_owner", "ok"], outcomes.Order());
        var remaining = Assert.Single(await OwnersAsync(host, business));
        var refused = remaining.Id == a.Id ? a : b;
        Assert.Equal(refused.Version, remaining.Version);
        Assert.Equal("food.member.revoke Denied last_owner", (await host.AuditAsync(refused.Id))[^1]);
    }

    [Fact]
    public async Task O2_OneOwnerRevokedWhileTheOtherIsDemoted_OneStays()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (business, a, b) = await TwoOwnersAsync(host);
        var outcomes = await host.RaceAsync(Organization(business), () => Revoke(host, a), () => Demote(host, b));
        Assert.Equal(["last_owner", "ok"], outcomes.Order());
        Assert.Single(await OwnersAsync(host, business));
    }

    [Fact]
    public async Task O3_ATransferWhileTheOtherOwnerIsRevoked_BothSucceed()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (business, a, b) = await TwoOwnersAsync(host);
        var c = await host.AddMemberAsync(business, FoodMemberRole.Manager);
        Assert.Equal(["ok", "ok"], await host.RaceAsync(Organization(business), () => Transfer(host, a, c), () => Revoke(host, b)));
        Assert.Equal(c.Id, Assert.Single(await OwnersAsync(host, business)).Id);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task O4_ATransferToAMemberWhoIsBeingRevoked_NeverLeavesTheBusinessWithoutOwner(bool transferFirst)
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (business, a) = await OneOwnerAsync(host);
        var c = await host.AddMemberAsync(business, FoodMemberRole.Manager);
        Func<Task> transfer = () => Transfer(host, a, c), revoke = () => Revoke(host, c);
        var outcomes = await host.RaceAsync(Organization(business), transferFirst ? [transfer, revoke] : [revoke, transfer]);
        var (transferred, revoked) = transferFirst ? (outcomes[0], outcomes[1]) : (outcomes[1], outcomes[0]);
        var owner = Assert.Single(await OwnersAsync(host, business));
        // Whoever comes second works with an outdated version or a revoked member.
        Assert.Contains((transferred, revoked, owner.Id), new[] { ("ok", "version_mismatch", c.Id), ("member_revoked", "ok", a.Id) });
    }

    /// <summary>One after the other, so that both orders are certainly covered.</summary>
    [Fact]
    public async Task O4_InEitherOrder()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (business, a) = await OneOwnerAsync(host);
        var c = await host.AddMemberAsync(business, FoodMemberRole.Manager);
        var revoked = await Revoke(host, c);
        await FoodHost.RefusedAsync("member_revoked", 409, () => Transfer(host, a, revoked));
        var restored = await host.Members(service => service.RestoreAsync(host.Admin, business, c.Id, revoked.ETag));
        var owner = await Transfer(host, a, restored);
        await FoodHost.RefusedAsync("version_mismatch", 412, () => Revoke(host, restored));
        await FoodHost.RefusedAsync("last_owner", 409, () => Revoke(host, owner));
        Assert.Equal(c.Id, Assert.Single(await OwnersAsync(host, business)).Id);
    }

    [Fact]
    public async Task O5_TwoTransfersFromTheSameOwner_OneSucceeds()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (business, a) = await OneOwnerAsync(host);
        var (c, d) = (await host.AddMemberAsync(business, FoodMemberRole.Manager), await host.AddMemberAsync(business, FoodMemberRole.KitchenStaff));
        var outcomes = await host.RaceAsync(Organization(business), () => Transfer(host, a, c), () => Transfer(host, a, d));
        Assert.Equal(["ok", "version_mismatch"], outcomes.Order());
        Assert.Equal(outcomes[0] == "ok" ? c.Id : d.Id, Assert.Single(await OwnersAsync(host, business)).Id);
    }

    [Fact]
    public async Task O6_TheOnlyOwner_IsNeitherDemotedNorRevoked()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (business, a) = await OneOwnerAsync(host);
        var before = await host.Members(service => service.ListAsync(business));
        await FoodHost.RefusedAsync("last_owner", 409, () => Demote(host, a));
        await FoodHost.RefusedAsync("last_owner", 409, () => Revoke(host, a));
        Assert.Equal(Text(before), Text(await host.Members(service => service.ListAsync(business))));
        Assert.Equal(["food.member.role Denied last_owner", "food.member.revoke Denied last_owner"], await host.AuditAsync(a.Id));
    }

    /// <summary>The database itself refuses one of the statements of the transfer: once the audit record, once the change of the previous owner.</summary>
    [Theory]
    [InlineData("BEFORE INSERT ON `admin_audit_events`", "NEW.`Action` = 'food.member.transfer' AND NEW.`Outcome` = 'Succeeded'")]
    [InlineData("BEFORE UPDATE ON `partner_memberships`", "OLD.`Role` = 'Owner' AND NEW.`Role` <> 'Owner'")]
    [InlineData("BEFORE UPDATE ON `partner_memberships`", "OLD.`Role` <> 'Owner' AND NEW.`Role` = 'Owner'")]
    public async Task O7_ATransferThatFailsHalfway_ChangesNothing(string when, string condition)
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (business, a) = await OneOwnerAsync(host);
        var outlet = await host.AddOutletAsync(business);
        var c = await host.AddMemberAsync(business, FoodMemberRole.Manager, outlet.Id);
        var before = await host.Members(service => service.ListAsync(business));
        await host.ExecuteAsync($"CREATE TRIGGER `food_test_fail` {when} FOR EACH ROW BEGIN IF {condition} THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'food test'; END IF; END");
        try
        {
            var error = await Assert.ThrowsAsync<DbUpdateException>(() => Transfer(host, a, c));
            Assert.Equal("food test", ShopMigrationKit.MySqlErrorOf(error).Message);
        }
        finally
        {
            await host.ExecuteAsync("DROP TRIGGER `food_test_fail`");
        }
        Assert.Equal(Text(before), Text(await host.Members(service => service.ListAsync(business))));
        Assert.Equal([$"food.member.transfer Failed unexpected_error"], await host.AuditAsync(a.Id));
        // Nothing is left behind: the same request succeeds now.
        Assert.Equal(FoodMemberRole.Owner, (await Transfer(host, a, c)).Role);
    }

    [Fact]
    public async Task O8_AnOwnerWhoCannotSignIn_DoesNotCount_AndTheirDeactivationIsNeverBlocked()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (business, a, b) = await TwoOwnersAsync(host);
        await host.DeactivateAsync(b.UserId);
        await FoodHost.RefusedAsync("last_owner", 409, () => Revoke(host, a));
        Assert.DoesNotContain(new OwnerAlert(business), await AlertsAsync());

        // Security comes first: the account of the last owner is deactivated without any obstacle. The business is then found by the administrators.
        await host.DeactivateAsync(a.UserId);
        Assert.Contains(new OwnerAlert(business), await AlertsAsync());
        await FoodHost.RefusedAsync("last_owner", 409, () => Demote(host, a));
        var c = await host.AddMemberAsync(business, FoodMemberRole.Owner);
        Assert.DoesNotContain(new OwnerAlert(business), await AlertsAsync());
        await Revoke(host, a);
        Assert.Equal(c.Id, Assert.Single(await OwnersAsync(host, business), owner => owner.AccountIsActive).Id);

        // Nobody becomes an owner with an account that cannot be used.
        var d = await host.AddMemberAsync(business, FoodMemberRole.Manager);
        await host.DeactivateAsync(d.UserId);
        await FoodHost.RefusedAsync("user_inactive", 409, () => Transfer(host, c, d));
        await FoodHost.RefusedAsync("user_inactive", 409, () => host.Members(service => service.ChangeRoleAsync(host.Admin, business, d.Id, FoodMemberRole.Owner, d.ETag)));

        Task<IReadOnlyList<OwnerAlert>> AlertsAsync() => host.Business(service => service.ListNeedingAnOwnerAsync());
    }

    /// <summary>The account is locked while ownership is decided, so a deactivation at the same moment comes either before or after the decision.</summary>
    [Fact]
    public async Task O8_ADeactivationDuringATransfer_WaitsForIt_AndTheBusinessIsThenListed()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (business, a) = await OneOwnerAsync(host);
        var c = await host.AddMemberAsync(business, FoodMemberRole.Manager);
        Task? deactivation = null;
        host.Committing = _ =>
        {
            host.Committing = null;
            deactivation = Task.Run(() => host.DeactivateAsync(c.UserId));
            host.WaitForWaitersAsync(1).GetAwaiter().GetResult();
        };
        await Transfer(host, a, c);
        await deactivation!;
        Assert.Contains(new OwnerAlert(business), await host.Business(service => service.ListNeedingAnOwnerAsync()));
    }

    [Fact]
    public async Task O9_BusinessesDoNotWaitForEachOther()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (first, a) = await OneOwnerAsync(host);
        var (second, _) = await OneOwnerAsync(host);
        var (inFirst, inSecond) = (await host.AddMemberAsync(first, FoodMemberRole.Manager), await host.AddMemberAsync(second, FoodMemberRole.Manager));
        await using var holder = await host.ConnectAsync();
        await using var transaction = await holder.BeginTransactionAsync();
        await ShopMigrationKit.ExecuteAsync(holder, transaction, Organization(first) + " FOR UPDATE");
        var waiting = Task.Run(() => Transfer(host, a, inFirst));
        await host.WaitForWaitersAsync(1);
        // Every kind of change in the second business, while the first one is locked and has a waiting change.
        var changed = await Revoke(host, inSecond);
        await host.Members(service => service.RestoreAsync(host.Admin, second, inSecond.Id, changed.ETag));
        Assert.False(waiting.IsCompleted);
        await transaction.RollbackAsync();
        await waiting;
    }

    /// <summary>
    /// The same while the first business has locked and written its memberships, just before its commit. In a database of its own, because MySQL
    /// chooses another plan for a table that has just been created: without a prescribed index it read all memberships and waited for foreign ones.
    /// </summary>
    [Fact]
    public async Task O9_AFinishedButUncommittedChange_BlocksOnlyItsOwnBusiness()
    {
        var fresh = new FoodFixture();
        try
        {
            await fresh.InitializeAsync();
            await using var host = await FoodHost.CreateAsync(fresh);
            var (_, a, b) = await TwoOwnersAsync(host);
            var (_, c, d) = await TwoOwnersAsync(host);
            var outcomes = new List<string>();
            host.Committing = _ =>
            {
                host.Committing = null;
                outcomes.Add(FoodHost.OutcomeAsync(() => Revoke(host, c)).GetAwaiter().GetResult());
            };
            await Revoke(host, a);
            host.Committing = _ =>
            {
                host.Committing = null;
                outcomes.Add(FoodHost.OutcomeAsync(() => host.AddMemberAsync(b.BusinessId, FoodMemberRole.Manager)).GetAwaiter().GetResult());
            };
            await host.AddMemberAsync(d.BusinessId, FoodMemberRole.Manager);
            Assert.Equal(["ok", "ok"], outcomes);
        }
        finally
        {
            await fresh.DisposeAsync();
        }
    }

    [Fact]
    public async Task O10_ALockThatIsHeldTooLong_IsReportedAsBusy_AndNothingChanges()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (business, a) = await OneOwnerAsync(host);
        var c = await host.AddMemberAsync(business, FoodMemberRole.Manager);
        await using var holder = await host.ConnectAsync();
        await using var transaction = await holder.BeginTransactionAsync();
        await ShopMigrationKit.ExecuteAsync(holder, transaction, Organization(business) + " FOR UPDATE");
        var watch = Stopwatch.StartNew();
        await FoodHost.RefusedAsync("food_busy", 409, () => Transfer(host, a, c));
        Assert.InRange(watch.Elapsed.TotalSeconds, 4, 20); // The limit is 5 s; MySQL's own would be 50 s.
        await transaction.RollbackAsync();
        Assert.Equal(a.Id, Assert.Single(await OwnersAsync(host, business)).Id);
        Assert.Equal(["food.member.transfer Failed food_busy"], await host.AuditAsync(a.Id));
        await Transfer(host, a, c);
    }

    [Fact]
    public async Task O11_AHundredRaces_NeverLeaveTheBusinessWithoutOwner_AndNeverDeadlock()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (business, a, b) = await TwoOwnersAsync(host);
        var random = new Random(20261227);
        for (var round = 0; round < 100; round++)
        {
            var (first, second) = random.Next(2) == 0 ? (a, b) : (b, a);
            using var start = new Barrier(2);
            Task<string> Run(FoodMemberDetails member, int delay) => Task.Run(() =>
            {
                start.SignalAndWait();
                Thread.SpinWait(delay);
                return FoodHost.OutcomeAsync(() => Revoke(host, member));
            });
            var outcomes = await Task.WhenAll(Run(first, random.Next(2000)), Run(second, random.Next(2000)));
            Assert.Equal(["last_owner", "ok"], outcomes.Order());
            var members = await host.Members(service => service.ListAsync(business));
            Assert.Single(members, member => member.IsActive);
            // Both are owners again for the next round.
            var revoked = members.Single(member => !member.IsActive);
            await host.Members(service => service.RestoreAsync(host.Admin, business, revoked.Id, revoked.ETag));
            members = await host.Members(service => service.ListAsync(business));
            (a, b) = (members.Single(member => member.Id == a.Id), members.Single(member => member.Id == b.Id));
        }
        Assert.Empty(await host.RowsAsync($"SELECT `Reason` FROM `admin_audit_events` WHERE `Outcome` = 'Failed' AND `TargetId` IN ('{a.Id}', '{b.Id}')"));
    }

    private static string Organization(Guid business) => $"SELECT `Id` FROM `partner_organizations` WHERE `Id` = '{business}'";

    private static async Task<(Guid Business, FoodMemberDetails Owner)> OneOwnerAsync(FoodHost host)
    {
        var (business, owner) = await host.ApplyAsync();
        return (business.Business.Id, owner);
    }

    private static async Task<(Guid Business, FoodMemberDetails A, FoodMemberDetails B)> TwoOwnersAsync(FoodHost host)
    {
        var (business, owner) = await OneOwnerAsync(host);
        return (business, owner, await host.AddMemberAsync(business, FoodMemberRole.Owner));
    }

    private static Task<FoodMemberDetails> Revoke(FoodHost host, FoodMemberDetails member) =>
        host.Members(service => service.RevokeAsync(host.Admin, member.BusinessId, member.Id, member.ETag));

    private static Task<FoodMemberDetails> Demote(FoodHost host, FoodMemberDetails member) =>
        host.Members(service => service.ChangeRoleAsync(host.Admin, member.BusinessId, member.Id, FoodMemberRole.Manager, member.ETag));

    private static Task<FoodMemberDetails> Transfer(FoodHost host, FoodMemberDetails owner, FoodMemberDetails to) =>
        host.Members(service => service.TransferOwnershipAsync(host.Admin, owner.BusinessId, owner.Id, to.Id, FoodMemberRole.Manager, owner.ETag));

    private static async Task<FoodMemberDetails[]> OwnersAsync(FoodHost host, Guid business) =>
        [.. (await host.Members(service => service.ListAsync(business))).Where(member => member is { IsActive: true, Role: FoodMemberRole.Owner })];

    private static string Text(IReadOnlyList<FoodMemberDetails> members) => System.Text.Json.JsonSerializer.Serialize(members);
}
