using System.Data;
using System.Text.Json;
using Dharma.Infrastructure.Persistence;
using Dharma.Restaurant.Application;
using Dharma.Restaurant.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;

namespace Dharma.Admin.Api.Tests;

/// <summary>Applications, outlets, licences, hours and access through the real services on MySQL: what is stored, refused and audited.</summary>
public sealed class FoodPartnerServiceMySqlTests(FoodFixture fixture) : IClassFixture<FoodFixture>
{
    [Fact]
    public async Task ABusiness_IsAppliedForWithItsOwner_Approved_Suspended_Reinstated_AndEveryStepIsAudited()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (applied, owner) = await host.ApplyAsync();
        var id = applied.Business.Id;
        Assert.Equal((BusinessStatus.PendingApproval, "b1-1", FoodMemberRole.Owner, true), (applied.Business.Status, applied.ETag, owner.Role, owner.IsActive));

        var approved = await host.Business(service => service.ApproveAsync(host.Admin, id, applied.ETag));
        await FoodHost.RefusedAsync("version_mismatch", 412, () => host.Business(service => service.SuspendAsync(host.Admin, id, applied.ETag)));
        await FoodHost.RefusedAsync("precondition_required", 428, () => host.Business(service => service.SuspendAsync(host.Admin, id, null)));
        await FoodHost.RefusedAsync("if_match_invalid", 400, () => host.Business(service => service.SuspendAsync(host.Admin, id, "o1-2")));
        await FoodHost.RefusedAsync("business_status_conflict", 409, () => host.Business(service => service.ArchiveAsync(host.Admin, id, ArchiveReason.BusinessClosed, null, approved.ETag)));
        var suspended = await host.Business(service => service.SuspendAsync(host.Admin, id, approved.ETag));
        var reinstated = await host.Business(service => service.ReinstateAsync(host.Admin, id, $"\"{suspended.ETag}\""));
        var changed = await host.Business(service => service.UpdateProfileAsync(host.Admin, id, new FoodBusinessProfile("+91 20-1234 9999"), reinstated.ETag));
        Assert.Equal((5L, "+912012349999", null, null), (changed.Version, changed.Profile.ContactPhone, changed.Profile.ContactEmail, changed.Profile.Gstin));
        Assert.Equal(changed, await host.Business(service => service.GetAsync(id)));

        var organization = (await host.Business(service => service.GetOrganizationAsync(id)))!;
        var renamed = await host.Business(service => service.RenameAsync(host.Admin, id, " New Legal LLP ", "नया नाम", FoodETag.Organization(organization.Version)));
        Assert.Equal(("New Legal LLP", "नया नाम", 2L), (renamed.LegalName, renamed.DisplayName, renamed.Version));
        Assert.Equal(renamed, await host.Business(service => service.GetOrganizationAsync(id)));

        Assert.Equal(
            ["food.business.create Succeeded", "food.business.approve Succeeded", "food.business.suspend Denied version_mismatch", "food.business.archive Denied business_status_conflict",
             "food.business.suspend Succeeded", "food.business.reinstate Succeeded", "food.business.update Succeeded", "food.business.rename Succeeded"], await host.AuditAsync(id));
    }

    [Fact]
    public async Task ARejection_StaysForever_AlsoWhenArchived_AndANewApplicationRefersToIt()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (applied, owner) = await host.ApplyAsync();
        var id = applied.Business.Id;
        FoodApplication Again(Guid previous) => new("Annapurna Foods LLP", "Annapurna", FoodHost.Contact, owner.UserId, previous);

        await FoodHost.RefusedAsync("previous_application_not_rejected", 409, () => host.Business(service => service.CreateAsync(host.Admin, Again(id))));
        await FoodHost.RefusedAsync("business_not_found", 404, () => host.Business(service => service.CreateAsync(host.Admin, Again(Guid.NewGuid()))));
        await FoodHost.RefusedAsync("internal_note_required", 400, () => host.Business(service => service.RejectAsync(host.Admin, id, RejectionReason.Other, " ", applied.ETag)));
        var rejected = await host.Business(service => service.RejectAsync(host.Admin, id, RejectionReason.Other, " No separate kitchen ", applied.ETag));
        Assert.Equal(("other", "No separate kitchen", host.Admin.UserId), (rejected.Business.Rejection!.Code, rejected.Business.Rejection.Note, rejected.Business.Rejection.RejectedByUserId));
        await FoodHost.RefusedAsync("business_status_conflict", 409, () => host.Business(service => service.ApproveAsync(host.Admin, id, rejected.ETag)));
        await FoodHost.RefusedAsync("business_status_conflict", 409, () => host.AddOutletAsync(id));
        await FoodHost.RefusedAsync("archive_reason_conflict", 409, () => host.Business(service => service.ArchiveAsync(host.Admin, id, ArchiveReason.Withdrawn, null, rejected.ETag)));
        var archived = await host.Business(service => service.ArchiveAsync(host.Admin, id, ArchiveReason.Rejected, "Closed file", rejected.ETag));

        var stored = (await host.Business(service => service.GetAsync(id)))!;
        Assert.Equal(archived, stored);
        Assert.Equal((BusinessStatus.Rejected, rejected.Business.Rejection, "Closed file"), (stored.Business.Status, stored.Business.Rejection, stored.Business.Archived!.Note));
        await FoodHost.RefusedAsync("business_archived", 409, () => host.Business(service => service.UpdateProfileAsync(host.Admin, id, FoodHost.Contact, archived.ETag)));
        await FoodHost.RefusedAsync("business_archived", 409, () => host.AddMemberAsync(id, FoodMemberRole.Manager));

        var again = await host.Business(service => service.CreateAsync(host.Admin, Again(id)));
        Assert.Equal((id, BusinessStatus.PendingApproval, null), (again.Business.PreviousApplicationId, again.Business.Status, again.Business.Rejection));
        Assert.Equal(again, await host.Business(service => service.GetAsync(again.Business.Id)));
        Assert.Equal(stored, await host.Business(service => service.GetAsync(id)));
        // The note is internal: only the business holds it, never the audit trail.
        Assert.Empty(await host.RowsAsync("SELECT `Id` FROM `admin_audit_events` WHERE `Changes` LIKE '%separate kitchen%'"));
    }

    [Fact]
    public async Task WithoutAnActiveOwnerOrAdministrator_NothingIsCreatedOrApproved()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var before = await CountAsync(host);
        FoodApplication For(Guid owner) => new("A", "B", FoodHost.Contact, owner);
        var active = await host.AddUserAsync();
        var formerAdministrator = FoodHost.ActorOf(await host.AddUserAsync(active: false));
        await FoodHost.RefusedAsync("user_not_found", 404, () => host.Business(service => service.CreateAsync(host.Admin, For(Guid.NewGuid()))));
        var inactive = await host.AddUserAsync(active: false);
        await FoodHost.RefusedAsync("user_inactive", 409, () => host.Business(service => service.CreateAsync(host.Admin, For(inactive))));
        await FoodHost.RefusedAsync("actor_inactive", 403, () => host.Business(service => service.CreateAsync(formerAdministrator, For(active))));
        await FoodHost.RefusedAsync("food_request_invalid", 400, () => host.Business(service => service.CreateAsync(host.Admin, For(active) with { LegalName = " " })));
        Assert.Equal(before, await CountAsync(host));

        var (applied, owner) = await host.ApplyAsync(active);
        await host.DeactivateAsync(owner.UserId);
        await FoodHost.RefusedAsync("business_owner_required", 409, () => host.Business(service => service.ApproveAsync(host.Admin, applied.Business.Id, applied.ETag)));
        await FoodHost.RefusedAsync("actor_inactive", 403, () => host.Business(service => service.RejectAsync(formerAdministrator, applied.Business.Id, RejectionReason.NotEligible, null, applied.ETag)));
        Assert.Equal(applied, await host.Business(service => service.GetAsync(applied.Business.Id)));

        static async Task<string> CountAsync(FoodHost host) =>
            string.Join(',', (await host.RowsAsync("SELECT (SELECT COUNT(*) FROM `partner_organizations`), (SELECT COUNT(*) FROM `food_businesses`), (SELECT COUNT(*) FROM `partner_memberships`)"))[0]);
    }

    [Fact]
    public async Task AnOutlet_IsLoadedExactlyAsItWasSaved()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (_, _, opened) = await host.OpenAsync();
        await AssertStoredAsync(opened);
        Assert.Equal(OutletStatus.Active, opened.Operation.Outlet);

        // Sunday is 0 and Saturday 6; several periods, one over midnight into the next week, and a whole day.
        OpeningPeriod[] week =
        [
            new(DayOfWeek.Sunday, new TimeOnly(8, 0), new TimeOnly(11, 30)), new(DayOfWeek.Sunday, new TimeOnly(18, 0), new TimeOnly(23, 0)),
            new(DayOfWeek.Wednesday, TimeOnly.MinValue, TimeOnly.MinValue), new(DayOfWeek.Saturday, new TimeOnly(20, 0), new TimeOnly(2, 0))
        ];
        var outlet = await host.Outlets(service => service.SetHoursAsync(host.AsAdmin, opened.Id, week, opened.ETag));
        Assert.Equal(week, outlet.Operation.Hours!.Periods);
        await AssertStoredAsync(outlet);
        Assert.Equal([["0", "08:00:00"], ["0", "18:00:00"], ["3", "00:00:00"], ["6", "20:00:00"]],
            await host.RowsAsync($"SELECT CAST(`DayOfWeek` AS CHAR), TIME_FORMAT(`OpensAt`, '%H:%i:%s') FROM `food_outlet_hours` WHERE `OutletId` = '{outlet.Id}' ORDER BY 1, 2"));

        // The same periods again: the old rows are deleted before the new ones are inserted.
        outlet = await host.Outlets(service => service.SetHoursAsync(host.AsAdmin, opened.Id, week, outlet.ETag));
        await FoodHost.RefusedAsync("opening_periods_overlap", 400, () => host.Outlets(service =>
            service.SetHoursAsync(host.AsAdmin, opened.Id, [.. week, new OpeningPeriod(DayOfWeek.Sunday, new TimeOnly(1, 0), new TimeOnly(3, 0))], outlet.ETag)));
        await FoodHost.RefusedAsync("outlet_not_configured", 409, () => host.Outlets(service => service.SetHoursAsync(host.AsAdmin, opened.Id, [], outlet.ETag)));
        await AssertStoredAsync(outlet);

        // Another zone: the clock times stay.
        outlet = await host.Outlets(service => service.UpdateAsync(host.Admin, opened.Id, new FoodOutletProfile("Dubai", "+97141234567", "1 Al Fahidi", "Dubai", "DU", "00000", "ae"), "Asia/Dubai", outlet.ETag));
        Assert.Equal(("Asia/Dubai", "AE"), (outlet.Operation.Hours!.TimeZoneId, outlet.Profile.Country));
        Assert.Equal(week, outlet.Operation.Hours.Periods);
        await AssertStoredAsync(outlet);
        await FoodHost.RefusedAsync("time_zone_unknown", 400, () => host.Outlets(service => service.UpdateAsync(host.Admin, opened.Id, FoodHost.Address, "India Standard Time", outlet.ETag)));

        async Task AssertStoredAsync(FoodOutletDetails expected) =>
            Assert.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(await host.Outlets(service => service.GetAsync(host.AsAdmin, expected.Id))));
    }

    [Fact]
    public async Task ALicence_CountsUntilTheLastSecondOfItsLastDayWhereTheOutletIs_AndARenewalReplacesItOnlyWhenAccepted()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (_, _, outlet) = await host.OpenAsync();
        host.Clock.Now = At("2027-06-01T00:00:00Z");
        outlet = await host.Outlets(service => service.SubmitLicenceAsync(host.Admin, outlet.Id, "20012345678901", new DateOnly(2027, 6, 30), outlet.ETag));
        Assert.Equal("10012345678901", (await LoadAsync()).Operation.Licence.Verified!.Licence.Number);
        await FoodHost.RefusedAsync("licence_number_invalid", 400, () => host.Outlets(service => service.SubmitLicenceAsync(host.Admin, outlet.Id, "123", new DateOnly(2027, 6, 30), outlet.ETag)));
        outlet = await host.Outlets(service => service.AcceptLicenceAsync(host.Admin, outlet.Id, outlet.ETag));
        await FoodHost.RefusedAsync("licence_not_submitted", 409, () => host.Outlets(service => service.AcceptLicenceAsync(host.Admin, outlet.Id, outlet.ETag)));

        // 30 June ends in India at 18:30 UTC.
        var stored = (await LoadAsync()).Operation;
        Assert.Equal(("accepted", "licence_expired"), (Decide(stored, "2027-06-30T18:29:59.999999Z"), Decide(stored, "2027-06-30T18:30:00Z")));

        outlet = await host.Outlets(service => service.SubmitLicenceAsync(host.Admin, outlet.Id, "30012345678901", new DateOnly(2028, 6, 30), outlet.ETag));
        outlet = await host.Outlets(service => service.RefuseLicenceAsync(host.Admin, outlet.Id, LicenceRefusalReason.NotFound, outlet.ETag));
        var licence = (await LoadAsync()).Operation.Licence;
        Assert.Equal(("20012345678901", null, "licence_not_found"), (licence.Verified!.Licence.Number, licence.Submitted, licence.LastRefusal!.Code));
        outlet = await host.Outlets(service => service.SubmitLicenceAsync(host.Admin, outlet.Id, "30012345678901", new DateOnly(2027, 5, 31), outlet.ETag));
        Assert.Null((await LoadAsync()).Operation.Licence.LastRefusal);
        await FoodHost.RefusedAsync("licence_expired", 409, () => host.Outlets(service => service.AcceptLicenceAsync(host.Admin, outlet.Id, outlet.ETag)));

        async Task<FoodOutletDetails> LoadAsync() => (await host.Outlets(service => service.GetAsync(host.AsAdmin, outlet.Id)))!;
    }

    [Fact]
    public async Task Closures_MayOverlap_AndACancelledOneIsKept()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (_, _, outlet) = await host.OpenAsync();
        host.Clock.Now = At("2027-01-01T00:00:00Z");
        Task<FoodOutletDetails> CloseAsync(string from, string until) => host.Outlets(service => service.AddClosureAsync(host.AsAdmin, outlet.Id, At(from), At(until), "Holiday", outlet.ETag));

        outlet = await CloseAsync("2027-01-10T00:00:00+05:30", "2027-01-12T00:00:00+05:30");
        outlet = await CloseAsync("2027-01-11T00:00:00+05:30", "2027-01-13T00:00:00+05:30");
        Assert.Equal([At("2027-01-09T18:30:00Z"), At("2027-01-10T18:30:00Z")], outlet.Closures.Select(closure => closure.StartsAtUtc));
        await FoodHost.RefusedAsync("closure_invalid", 400, () => CloseAsync("2027-01-11T00:00:00Z", "2027-01-11T00:00:00Z"));
        await FoodHost.RefusedAsync("closure_ended", 409, () => CloseAsync("2026-12-30T00:00:00Z", "2027-01-01T00:00:00Z"));

        // One cancelled: the outlet stays closed while the other one applies.
        var first = outlet.Closures[0].Id;
        outlet = await host.Outlets(service => service.CancelClosureAsync(host.AsAdmin, outlet.Id, first, outlet.ETag));
        await FoodHost.RefusedAsync("closure_cancelled", 409, () => host.Outlets(service => service.CancelClosureAsync(host.AsAdmin, outlet.Id, first, outlet.ETag)));
        await FoodHost.RefusedAsync("closure_not_found", 404, () => host.Outlets(service => service.CancelClosureAsync(host.AsAdmin, outlet.Id, Guid.NewGuid(), outlet.ETag)));
        var stored = (await host.Outlets(service => service.GetAsync(host.AsAdmin, outlet.Id)))!;
        Assert.Equal(outlet.Closures, stored.Closures);
        Assert.Equal(("accepted", "temporarily_closed", "accepted"),
            (Decide(stored.Operation, "2027-01-10T12:00:00Z"), Decide(stored.Operation, "2027-01-11T12:00:00Z"), Decide(stored.Operation, "2027-01-12T18:30:00Z")));
        Assert.Equal([["1"], ["0"]], await host.RowsAsync($"SELECT CAST(`CancelledAtUtc` IS NOT NULL AS CHAR) FROM `food_outlet_closures` WHERE `OutletId` = '{outlet.Id}' ORDER BY `StartsAtUtc`"));

        host.Clock.Now = At("2027-01-12T18:30:00Z");
        Assert.Empty((await host.Outlets(service => service.GetAsync(host.AsAdmin, outlet.Id)))!.Closures);
        await FoodHost.RefusedAsync("closure_ended", 409, () => host.Outlets(service => service.CancelClosureAsync(host.AsAdmin, outlet.Id, stored.Closures[0].Id, outlet.ETag)));
    }

    [Fact]
    public async Task AnOutlet_FollowsItsLifecycle_AndABusinessIsArchivedOnlyAfterItsOutlets()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (applied, _) = await host.ApplyAsync();
        var draft = await host.AddOutletAsync(applied.Business.Id, OutletKind.CloudKitchen);
        await FoodHost.RefusedAsync("business_not_approved", 409, () => host.Outlets(service => service.ActivateAsync(host.Admin, draft.Id, draft.ETag)));
        await FoodHost.RefusedAsync("cloud_kitchen_dine_in", 400, () => host.Outlets(service => service.SetServicesAsync(host.Admin, draft.Id, true, false, true, draft.ETag)));
        await FoodHost.RefusedAsync("business_has_outlets", 409, () => host.Business(service => service.ArchiveAsync(host.Admin, applied.Business.Id, ArchiveReason.Withdrawn, null, applied.ETag)));
        var put = await host.Outlets(service => service.ArchiveAsync(host.Admin, draft.Id, ArchiveReason.Other, "Never opened", draft.ETag));
        await FoodHost.RefusedAsync("outlet_archived", 409, () => host.Outlets(service => service.SetServicesAsync(host.Admin, draft.Id, false, true, false, put.ETag)));
        var archived = await host.Business(service => service.ArchiveAsync(host.Admin, applied.Business.Id, ArchiveReason.Withdrawn, null, applied.ETag));
        Assert.Equal(BusinessStatus.PendingApproval, archived.Business.Status);
        await FoodHost.RefusedAsync("business_archived", 409, () => host.AddOutletAsync(applied.Business.Id));

        var (business, _, open) = await host.OpenAsync();
        await FoodHost.RefusedAsync("outlet_status_conflict", 409, () => host.Outlets(service => service.ArchiveAsync(host.Admin, open.Id, ArchiveReason.BusinessClosed, null, open.ETag)));
        // The approval is stored once, with the business: its outlets follow at once and are not written.
        await host.Business(service => service.SuspendAsync(host.Admin, business.Business.Id, business.ETag));
        var suspended = (await host.Outlets(service => service.GetAsync(host.AsAdmin, open.Id)))!;
        Assert.Equal((open.Version, OutletStatus.Active, "business_suspended"), (suspended.Version, suspended.Operation.Outlet, Decide(suspended.Operation, "2027-01-01T00:00:00Z")));
        var closed = await host.Outlets(service => service.DeactivateAsync(host.Admin, open.Id, open.ETag));
        await FoodHost.RefusedAsync("business_suspended", 409, () => host.Outlets(service => service.ActivateAsync(host.Admin, open.Id, closed.ETag)));
    }

    [Fact]
    public async Task AMember_ReachesOnlyTheOwnBusiness_AndOnlyAssignedOutlets_AndARevocationWorksAtOnce()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (_, ownerOfA, outletA) = await host.OpenAsync();
        var (businessB, ownerOfB, outletB) = await host.OpenAsync();
        var businessA = outletA.BusinessId;
        var second = await host.AddOutletAsync(businessA);
        var manager = await host.AddMemberAsync(businessA, FoodMemberRole.Manager, outletA.Id);
        var unassigned = await host.AddMemberAsync(businessA, FoodMemberRole.Manager);
        var kitchen = await host.AddMemberAsync(businessA, FoodMemberRole.KitchenStaff, outletA.Id);
        var stranger = await host.AddUserAsync();

        Assert.True(await SeesAsync(ownerOfA.UserId, outletA) && await SeesAsync(ownerOfA.UserId, second) && await SeesAsync(manager.UserId, outletA) && await SeesAsync(kitchen.UserId, outletA));
        // Another business, another outlet, no assignment, no membership: always the same answer, for reading and for changing.
        foreach (var (user, outlet) in new[] { (ownerOfB.UserId, outletA), (ownerOfA.UserId, outletB), (manager.UserId, second), (manager.UserId, outletB), (unassigned.UserId, outletA), (stranger, outletA) })
        {
            Assert.False(await SeesAsync(user, outlet));
            var caller = FoodHost.CallerOf(user);
            await FoodHost.RefusedAsync("outlet_not_found", 404, () => host.Outlets(service => service.PauseAsync(caller, outlet.Id, null, outlet.Pause.ETag)));
            await FoodHost.RefusedAsync("outlet_not_found", 404, () => host.Outlets(service => service.SetHoursAsync(caller, outlet.Id, FoodHost.AllWeek, outlet.ETag)));
            await FoodHost.RefusedAsync("outlet_not_found", 404, () => host.Outlets(service => service.AddClosureAsync(caller, outlet.Id, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(1), null, outlet.ETag)));
        }
        Assert.Equal((outletA.Version, outletA.Pause), await VersionsAsync(outletA));

        // Kitchen staff may pause but not change the hours; a manager may do both.
        await FoodHost.RefusedAsync("permission_denied", 403, () => host.Outlets(service => service.SetHoursAsync(FoodHost.CallerOf(kitchen.UserId), outletA.Id, FoodHost.AllWeek, outletA.ETag)));
        var pause = await host.Outlets(service => service.PauseAsync(FoodHost.CallerOf(kitchen.UserId), outletA.Id, null, outletA.Pause.ETag));
        var changed = await host.Outlets(service => service.SetHoursAsync(FoodHost.CallerOf(manager.UserId), outletA.Id, FoodHost.AllWeek, outletA.ETag));

        // Assignments across businesses are refused, for a new member and for an existing one, and look like an unknown outlet.
        await FoodHost.RefusedAsync("outlet_not_found", 404, () => host.AddMemberAsync(businessA, FoodMemberRole.Manager, outletA.Id, outletB.Id));
        await FoodHost.RefusedAsync("outlet_not_found", 404, () => host.Members(service => service.AssignOutletsAsync(host.Admin, businessA, manager.Id, [outletB.Id], manager.ETag)));
        await FoodHost.RefusedAsync("outlet_not_found", 404, () => host.Members(service => service.AssignOutletsAsync(host.Admin, businessA, manager.Id, [Guid.NewGuid()], manager.ETag)));
        await FoodHost.RefusedAsync("food_request_invalid", 400, () => host.Members(service => service.AssignOutletsAsync(host.Admin, businessA, manager.Id, [Guid.Empty], manager.ETag)));
        // A membership is addressed together with its business.
        await FoodHost.RefusedAsync("member_not_found", 404, () => host.Members(service => service.RevokeAsync(host.Admin, businessB.Business.Id, manager.Id, manager.ETag)));

        await host.Members(service => service.RevokeAsync(host.Admin, businessA, manager.Id, manager.ETag));
        Assert.False(await SeesAsync(manager.UserId, outletA));
        await FoodHost.RefusedAsync("outlet_not_found", 404, () => host.Outlets(service => service.ResumeAsync(FoodHost.CallerOf(manager.UserId), outletA.Id, pause.ETag)));
        await FoodHost.RefusedAsync("outlet_not_found", 404, () => host.Outlets(service => service.SetHoursAsync(FoodHost.CallerOf(manager.UserId), outletA.Id, FoodHost.AllWeek, changed.ETag)));
        // An owner has no assignments that a revocation could delete, so here the membership alone decides.
        var secondOwner = await host.AddMemberAsync(businessA, FoodMemberRole.Owner);
        Assert.True(await SeesAsync(secondOwner.UserId, outletA));
        await host.Members(service => service.RevokeAsync(host.Admin, businessA, secondOwner.Id, secondOwner.ETag));
        Assert.False(await SeesAsync(secondOwner.UserId, outletA));
        await FoodHost.RefusedAsync("outlet_not_found", 404, () => host.Outlets(service => service.ResumeAsync(FoodHost.CallerOf(secondOwner.UserId), outletA.Id, pause.ETag)));
        // A deactivated account has no access either, without any change of its membership.
        await host.DeactivateAsync(kitchen.UserId);
        Assert.False(await SeesAsync(kitchen.UserId, outletA));
        await FoodHost.RefusedAsync("outlet_not_found", 404, () => host.Outlets(service => service.ResumeAsync(FoodHost.CallerOf(kitchen.UserId), outletA.Id, pause.ETag)));

        async Task<bool> SeesAsync(Guid user, FoodOutletDetails outlet) => await host.Outlets(service => service.GetAsync(FoodHost.CallerOf(user), outlet.Id)) is not null;
        async Task<(long, FoodPauseDetails)> VersionsAsync(FoodOutletDetails outlet)
        {
            var current = (await host.Outlets(service => service.GetAsync(host.AsAdmin, outlet.Id)))!;
            return (current.Version, current.Pause);
        }
    }

    [Fact]
    public async Task Memberships_AreUnique_AndLoseTheirOutletsWithTheRoleOrTheRevocation()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (_, owner, outlet) = await host.OpenAsync();
        var business = outlet.BusinessId;
        var member = await host.AddMemberAsync(business, FoodMemberRole.KitchenStaff, outlet.Id);
        await FoodHost.RefusedAsync("member_exists", 409, () => host.Members(service => service.AddAsync(host.Admin, business, member.UserId, FoodMemberRole.Owner)));
        await FoodHost.RefusedAsync("owner_outlets_not_allowed", 400, () => host.AddMemberAsync(business, FoodMemberRole.Owner, outlet.Id));
        await FoodHost.RefusedAsync("member_role_conflict", 409, () => host.Members(service => service.ChangeRoleAsync(host.Admin, business, member.Id, FoodMemberRole.KitchenStaff, member.ETag)));

        member = await host.Members(service => service.ChangeRoleAsync(host.Admin, business, member.Id, FoodMemberRole.Manager, member.ETag));
        Assert.Equal([outlet.Id], member.OutletIds);
        member = await host.Members(service => service.RevokeAsync(host.Admin, business, member.Id, member.ETag));
        await FoodHost.RefusedAsync("member_revoked", 409, () => host.Members(service => service.AssignOutletsAsync(host.Admin, business, member.Id, [outlet.Id], member.ETag)));
        await FoodHost.RefusedAsync("member_exists", 409, () => host.Members(service => service.AddAsync(host.Admin, business, member.UserId, FoodMemberRole.Manager)));
        member = await host.Members(service => service.RestoreAsync(host.Admin, business, member.Id, member.ETag));
        Assert.Equal((FoodMemberRole.Manager, true, 0), (member.Role, member.IsActive, member.OutletIds.Count));
        member = await host.Members(service => service.AssignOutletsAsync(host.Admin, business, member.Id, [outlet.Id, outlet.Id], member.ETag));
        member = await host.Members(service => service.ChangeRoleAsync(host.Admin, business, member.Id, FoodMemberRole.Owner, member.ETag));
        Assert.Empty(member.OutletIds);
        Assert.Empty(await host.RowsAsync($"SELECT `OutletId` FROM `food_outlet_staff` WHERE `OrganizationId` = '{business}'"));

        var stored = await host.Members(service => service.ListAsync(business));
        Assert.Equal(new[] { (owner.Id, 1L), (member.Id, 6L) }, stored.Select(row => (row.Id, row.Version)));
        // The same person may work for another business.
        var (other, _) = await host.ApplyAsync(member.UserId);
        Assert.NotEqual(business, other.Business.Id);
    }

    /// <summary>The guard answers before the statement is sent, so a wrong order can never become a rare deadlock.</summary>
    [Fact]
    public async Task LocksAreTakenInOneOrder_AndOnlyInAReadCommittedTransaction()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (business, owner, outlet) = await host.OpenAsync();
        var manager = await host.AddMemberAsync(outlet.BusinessId, FoodMemberRole.Manager);
        host.Sql.Clear();
        await host.Members(service => service.AssignOutletsAsync(host.Admin, outlet.BusinessId, manager.Id, [outlet.Id], manager.ETag));
        string[] order = ["partner_organizations FOR UPDATE", "food_businesses FOR SHARE", "partner_memberships FOR UPDATE", "partner_memberships FOR SHARE OF u", "users FOR SHARE", "food_outlets FOR SHARE"];
        Assert.Equal(order, Locks());
        host.Sql.Clear();
        await host.Outlets(service => service.PauseAsync(FoodHost.CallerOf(owner.UserId), outlet.Id, null, outlet.Pause.ETag));
        Assert.Equal(["food_businesses FOR SHARE", "partner_memberships FOR SHARE", "users FOR SHARE", "food_outlets FOR UPDATE"], Locks());

        await using var scope = host.Services.CreateAsyncScope();
        var (members, store, boundary) = (scope.ServiceProvider.GetRequiredService<IPartnerMembers>(), scope.ServiceProvider.GetRequiredService<IFoodStore>(), scope.ServiceProvider.GetRequiredService<ITransactionBoundary>());
        Func<CancellationToken, Task>[] levels =
        [
            ct => members.LockOrganizationAsync(outlet.BusinessId, ct), ct => store.LockBusinessAsync(outlet.BusinessId, forChange: true, ct),
            ct => members.LockActiveMemberAsync(outlet.BusinessId, Guid.NewGuid(), ct), ct => members.LockAccountAsync(owner.UserId, ct),
            ct => store.LockOutletAsync(outlet.Id, business.Business, DateTimeOffset.UtcNow, ct)
        ];
        await Assert.ThrowsAsync<InvalidOperationException>(() => levels[0](default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => boundary.ExecuteAsync(levels[0], new TransactionSettings(IsolationLevel.RepeatableRead, 5)));
        for (var first = 0; first < levels.Length; first++)
            for (var then = 0; then < levels.Length; then++)
            {
                async Task BothAsync(CancellationToken ct) { await levels[first](ct); await levels[then](ct); }
                var attempt = () => boundary.ExecuteAsync(BothAsync, EfFoodTransactions.Settings);
                if (then >= first) await attempt();
                else Assert.StartsWith("Wrong lock order", (await Assert.ThrowsAsync<InvalidOperationException>(attempt)).Message, StringComparison.Ordinal);
            }

        string[] Locks() => [.. host.Sql.Select(sql => System.Text.RegularExpressions.Regex.Match(sql, @"FROM `(\w+)`.*(FOR (?:UPDATE|SHARE)(?: OF u)?)\s*$", System.Text.RegularExpressions.RegexOptions.Singleline))
            .Where(match => match.Success).Select(match => $"{match.Groups[1].Value} {match.Groups[2].Value}")];
    }

    [Fact]
    public async Task AnUnconfirmedCommit_IsReportedAsUnknown_AndNeverRecordedAsSuccessOrFailure()
    {
        await using var host = await FoodHost.CreateAsync(fixture);
        var (applied, _) = await host.ApplyAsync();
        host.Committing = connection =>
        {
            host.Committing = null;
            host.ExecuteAsync($"KILL {((MySqlConnection)connection).ServerThread}").GetAwaiter().GetResult();
        };
        await FoodHost.RefusedAsync("food_outcome_unknown", 503, () => host.Business(service => service.ApproveAsync(host.Admin, applied.Business.Id, applied.ETag)));
        Assert.Contains(3301, host.Log.Events);
        Assert.Equal(["food.business.create Succeeded"], await host.AuditAsync(applied.Business.Id));
        Assert.Equal(applied, await host.Business(service => service.GetAsync(applied.Business.Id)));
    }

    private static string Decide(OutletOperatingState state, string instant) => OrderAcceptance.Decide(state, FulfilmentType.Delivery, At(instant)).Code;

    private static DateTimeOffset At(string instant) => DateTimeOffset.Parse(instant, System.Globalization.CultureInfo.InvariantCulture);
}
