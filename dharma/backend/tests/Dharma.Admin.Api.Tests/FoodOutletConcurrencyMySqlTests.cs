using Dharma.Restaurant.Application;
using Dharma.Restaurant.Domain;

namespace Dharma.Admin.Api.Tests;

/// <summary>
/// Pauses, hours, closures and status changes of one outlet at the same time. In a race, both calls wait for the outlet's lock before either of them
/// gets it. The pause has a version of its own, so staff and administrators do not get in each other's way.
/// </summary>
public sealed class FoodOutletConcurrencyMySqlTests(FoodFixture fixture) : IClassFixture<FoodFixture>
{
    [Fact]
    public async Task TwoPausesAtTheSameTime_OneWins_AndTheOtherSeesIt()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (_, owner, outlet) = await host.OpenAsync();
        var staff = await host.AddMemberAsync(outlet.BusinessId, FoodMemberRole.KitchenStaff, outlet.Id);
        var until = DateTimeOffset.UtcNow.AddMinutes(30);
        FoodException? refusal = null;
        async Task PauseAsync(Guid user, DateTimeOffset? end)
        {
            try { await host.Outlets(service => service.PauseAsync(FoodHost.CallerOf(user), outlet.Id, end, outlet.Pause.ETag)); }
            catch (FoodException exception) { refusal = exception; throw; }
        }

        var outcomes = await host.RaceAsync(Row(outlet), () => PauseAsync(owner.UserId, null), () => PauseAsync(staff.UserId, until));
        Assert.Equal(["ok", "version_mismatch"], outcomes.Order());
        var stored = await LoadAsync(host, outlet);
        Assert.Equal((2L, outlet.Version), (stored.Pause.Version, stored.Version));
        Assert.NotNull(stored.Pause.PausedAtUtc);
        Assert.Equal(outcomes[0] == "ok", stored.Pause.PausedUntilUtc is null);
        // The refusal carries the pause as it is now, so the second person can decide again without another request.
        Assert.Equal((412, stored.Pause), (refusal!.Status, refusal.CurrentPause));
    }

    [Fact]
    public async Task AnOutdatedPauseVersion_NeitherResumesNorShortensANewerPause()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (_, owner, outlet) = await host.OpenAsync();
        var caller = FoodHost.CallerOf(owner.UserId);
        await FoodHost.RefusedAsync("outlet_not_paused", 409, () => host.Outlets(service => service.ResumeAsync(caller, outlet.Id, outlet.Pause.ETag)));
        var first = await host.Outlets(service => service.PauseAsync(caller, outlet.Id, DateTimeOffset.UtcNow.AddMinutes(10), outlet.Pause.ETag));
        // Somebody else makes it a pause without end; the first person still looks at the ten minutes.
        var newer = await host.Outlets(service => service.PauseAsync(host.AsAdmin, outlet.Id, null, first.ETag));
        var refusal = await FoodHost.RefusedAsync("version_mismatch", 412, () => host.Outlets(service => service.ResumeAsync(caller, outlet.Id, first.ETag)));
        Assert.Equal(newer, refusal.CurrentPause);
        await FoodHost.RefusedAsync("version_mismatch", 412, () => host.Outlets(service => service.PauseAsync(caller, outlet.Id, DateTimeOffset.UtcNow.AddMinutes(5), first.ETag)));
        Assert.Equal(newer, (await LoadAsync(host, outlet)).Pause);
        // The ETag of the outlet is not one of the pause.
        await FoodHost.RefusedAsync("if_match_invalid", 400, () => host.Outlets(service => service.ResumeAsync(caller, outlet.Id, outlet.ETag)));
        await FoodHost.RefusedAsync("pause_end_invalid", 409, () => host.Outlets(service => service.PauseAsync(caller, outlet.Id, DateTimeOffset.UtcNow.AddMinutes(-1), newer.ETag)));

        var resumed = await host.Outlets(service => service.ResumeAsync(caller, outlet.Id, newer.ETag));
        Assert.Equal(new FoodPauseDetails(null, null, 4), resumed);
        Assert.Null((await LoadAsync(host, outlet)).Operation.Pause);
    }

    [Fact]
    public async Task HoursAndPauseAtTheSameTime_BothSucceed_AndKeepEachOther()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (_, owner, outlet) = await host.OpenAsync();
        OpeningPeriod[] monday = [new(DayOfWeek.Monday, new TimeOnly(9, 0), new TimeOnly(21, 0))];
        var outcomes = await host.RaceAsync(Row(outlet),
            () => host.Outlets(service => service.SetHoursAsync(host.AsAdmin, outlet.Id, monday, outlet.ETag)),
            () => host.Outlets(service => service.PauseAsync(FoodHost.CallerOf(owner.UserId), outlet.Id, null, outlet.Pause.ETag)));
        Assert.Equal(["ok", "ok"], outcomes);
        var stored = await LoadAsync(host, outlet);
        Assert.Equal((outlet.Version + 1, 2L), (stored.Version, stored.Pause.Version));
        Assert.Equal(monday, stored.Operation.Hours!.Periods);
        Assert.NotNull(stored.Pause.PausedAtUtc);
    }

    [Fact]
    public async Task TwoChangesOfTheHoursAtTheSameTime_OneWins_AndTheWeeksAreNeverMixed()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (_, _, outlet) = await host.OpenAsync();
        OpeningPeriod[] morning = [new(DayOfWeek.Monday, new TimeOnly(6, 0), new TimeOnly(11, 0)), new(DayOfWeek.Tuesday, new TimeOnly(6, 0), new TimeOnly(11, 0))];
        OpeningPeriod[] evening = [new(DayOfWeek.Monday, new TimeOnly(17, 0), new TimeOnly(22, 0))];
        var outcomes = await host.RaceAsync(Row(outlet),
            () => host.Outlets(service => service.SetHoursAsync(host.AsAdmin, outlet.Id, morning, outlet.ETag)),
            () => host.Outlets(service => service.SetHoursAsync(host.AsAdmin, outlet.Id, evening, outlet.ETag)));
        Assert.Equal(["ok", "version_mismatch"], outcomes.Order());
        Assert.Equal(outcomes[0] == "ok" ? morning : evening, (await LoadAsync(host, outlet)).Operation.Hours!.Periods);
    }

    /// <summary>Overlapping closures are allowed, but not two decisions on the same version: the second person first sees the other closure.</summary>
    [Fact]
    public async Task TwoOverlappingClosuresAtTheSameTime_AreAddedOneAfterTheOther()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (_, _, outlet) = await host.OpenAsync();
        var start = DateTimeOffset.UtcNow.AddDays(1);
        Task CloseAsync(int days, string etag) => host.Outlets(service => service.AddClosureAsync(host.AsAdmin, outlet.Id, start, start.AddDays(days), null, etag));
        var outcomes = await host.RaceAsync(Row(outlet), () => CloseAsync(2, outlet.ETag), () => CloseAsync(3, outlet.ETag));
        Assert.Equal(["ok", "version_mismatch"], outcomes.Order());
        var stored = await LoadAsync(host, outlet);
        Assert.Single(stored.Closures);
        await CloseAsync(3, stored.ETag);
        Assert.Equal(2, (await LoadAsync(host, outlet)).Closures.Count);
    }

    /// <summary>Two lists are never mixed: the stored one is exactly that of the call that won.</summary>
    [Fact]
    public async Task TwoDeliveryAreasAtTheSameTime_OneWinsAsAWhole()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (_, owner, outlet) = await host.OpenAsync();
        var manager = await host.AddMemberAsync(outlet.BusinessId, FoodMemberRole.Manager, outlet.Id);
        Task SetAsync(Guid user, string etag, params string[] codes) => host.Outlets(service => service.SetDeliveryAreaAsync(FoodHost.ActorOf(user), outlet.Id, codes, etag));
        var outcomes = await host.RaceAsync(Row(outlet), () => SetAsync(owner.UserId, outlet.ETag, "411001", "411002"), () => SetAsync(manager.UserId, outlet.ETag, "411002", "411003"));
        Assert.Equal(["ok", "version_mismatch"], outcomes.Order());
        var stored = await LoadAsync(host, outlet);
        Assert.Equal(outlet.Version + 1, stored.Version);
        Assert.Equal(outcomes[0] == "ok" ? ["411001", "411002"] : ["411002", "411003"], stored.DeliveryArea.PostalCodes);
    }

    [Fact]
    public async Task TwoStatusChangesAtTheSameTime_OneWins()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (business, _, outlet) = await host.OpenAsync();
        var outcomes = await host.RaceAsync(Row(outlet),
            () => host.Outlets(service => service.DeactivateAsync(host.Admin, outlet.Id, outlet.ETag)),
            () => host.Outlets(service => service.DeactivateAsync(host.Admin, outlet.Id, outlet.ETag)));
        Assert.Equal(["ok", "version_mismatch"], outcomes.Order());
        Assert.Equal((outlet.Version + 1, OutletStatus.Deactivated), await StatusAsync());

        var id = business.Business.Id;
        outcomes = await host.RaceAsync($"SELECT `OrganizationId` FROM `food_businesses` WHERE `OrganizationId` = '{id}'",
            () => host.Business(service => service.SuspendAsync(host.Admin, id, business.ETag)),
            () => host.Business(service => service.SuspendAsync(host.Admin, id, business.ETag)));
        Assert.Equal(["ok", "version_mismatch"], outcomes.Order());

        async Task<(long, OutletStatus)> StatusAsync()
        {
            var current = await LoadAsync(host, outlet);
            return (current.Version, current.Operation.Outlet);
        }
    }

    /// <summary>The business is locked by both, so an activation never slips in after a suspension, nor a new outlet after the archiving.</summary>
    [Fact]
    public async Task AnActivationDuringASuspension_AndANewOutletDuringTheArchiving_AreRefused()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (business, _, outlet) = await host.OpenAsync();
        var closed = await host.Outlets(service => service.DeactivateAsync(host.Admin, outlet.Id, outlet.ETag));
        var id = business.Business.Id;
        var activation = await DuringAsync(() => host.Business(service => service.SuspendAsync(host.Admin, id, business.ETag)),
            () => host.Outlets(service => service.ActivateAsync(host.Admin, outlet.Id, closed.ETag)));
        Assert.Equal("business_suspended", activation);

        await host.Outlets(service => service.ArchiveAsync(host.Admin, outlet.Id, ArchiveReason.BusinessClosed, null, closed.ETag));
        var suspended = (await host.Business(service => service.GetAsync(id)))!;
        var added = await DuringAsync(() => host.Business(service => service.ArchiveAsync(host.Admin, id, ArchiveReason.BusinessClosed, null, suspended.ETag)), () => host.AddOutletAsync(id));
        Assert.Equal("business_archived", added);

        // The second call starts when the first one has done everything but its commit.
        async Task<string> DuringAsync(Func<Task> first, Func<Task> second)
        {
            Task<string>? other = null;
            host.Committing = _ =>
            {
                host.Committing = null;
                other = Task.Run(() => FoodHost.OutcomeAsync(second));
                host.WaitForWaitersAsync(1).GetAwaiter().GetResult();
            };
            await first();
            return await other!;
        }
    }

    /// <summary>The membership is read again under the lock: a revocation that is committed first wins over a pause that was already on its way.</summary>
    [Fact]
    public async Task APauseDuringARevocation_IsRefused()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (_, _, outlet) = await host.OpenAsync();
        var staff = await host.AddMemberAsync(outlet.BusinessId, FoodMemberRole.KitchenStaff, outlet.Id);
        Task<string>? pause = null;
        host.Committing = _ =>
        {
            host.Committing = null;
            pause = Task.Run(() => FoodHost.OutcomeAsync(() => host.Outlets(service => service.PauseAsync(FoodHost.CallerOf(staff.UserId), outlet.Id, null, outlet.Pause.ETag))));
            host.WaitForWaitersAsync(1).GetAwaiter().GetResult();
        };
        await host.Members(service => service.RevokeAsync(host.Admin, outlet.BusinessId, staff.Id, staff.ETag));
        Assert.Equal("outlet_not_found", await pause!);
        Assert.Equal(outlet.Pause, (await LoadAsync(host, outlet)).Pause);
    }

    private static string Row(FoodOutletDetails outlet) => $"SELECT `Id` FROM `food_outlets` WHERE `Id` = '{outlet.Id}'";

    private static async Task<FoodOutletDetails> LoadAsync(FoodHost host, FoodOutletDetails outlet) => (await host.Outlets(service => service.GetAsync(host.AsAdmin, outlet.Id)))!;
}
