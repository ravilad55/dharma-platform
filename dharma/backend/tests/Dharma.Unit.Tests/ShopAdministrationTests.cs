using System.Collections.Concurrent;
using Dharma.Identity.Application;
using Dharma.Identity.Domain;
using Dharma.Identity.Infrastructure;
using Dharma.Infrastructure.Auditing;
using Dharma.PoojaSamagri.Application;
using Dharma.SharedKernel.Abstractions;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dharma.Unit.Tests;

/// <summary>
/// Shop commands over in-memory stores, with the real owner-eligibility check and role lock (a
/// semaphore here). Transaction rollback and the MySQL lock are covered by ShopAdministrationMySqlTests.
/// </summary>
public sealed class ShopAdministrationTests : IDisposable
{
    private static readonly AuditActor Admin = new(Guid.NewGuid(), Guid.NewGuid(), "corr-shop-admin");
    private static readonly TimeSpan Blocked = TimeSpan.FromMilliseconds(300);
    private static readonly string[] ReasonField = ["reason"];
    private static readonly string[] ExplanationField = ["explanation"];

    private readonly InMemoryIdentityStore identity = new();
    private readonly MemoryShops shops = new();
    private readonly InMemoryAdminAuditTrail audit = new();
    private readonly RecordingEligibility eligibility;
    private readonly ShopAdministrationService service;

    public ShopAdministrationTests()
    {
        eligibility = new RecordingEligibility(new ShopOwnerEligibilityService(identity));
        service = new ShopAdministrationService(shops, eligibility, CategoryAdministrationTests.Operation(audit));
    }

    public void Dispose() => identity.Dispose();

    // ---- create ----

    [Fact]
    public async Task CreateDharmaShop_HasNoOwner_StartsInactive_AndIsAudited()
    {
        var shop = await service.CreateAsync(Admin, new CreateShopInput("  Dharma Store  ", "dharma", City: " Pune "));

        Assert.Equal(("Dharma Store", "dharma", null, false, "Pune"), (shop.Name, shop.OperatedBy, shop.OwnerUserId, shop.IsActive, shop.City));
        Assert.Equal(EntityVersion.Of(shop.UpdatedAtUtc), shop.Version);
        var stored = shops.Row(shop.Id)!;
        Assert.Equal((ShopOperatedBy.Dharma, (Guid?)null, false), (stored.OperatedBy, stored.OwnerUserId, stored.IsActive));
        var record = Assert.Single(audit.Entries);
        Assert.Equal((ShopAdministrationService.CreateAction, "pooja_shop", shop.Id.ToString(), AdminAuditOutcome.Succeeded),
            (record.Action, record.TargetType, record.TargetId, record.Outcome));
        Assert.Null(record.Before);
        Assert.Equal("dharma", record.After!["operatedBy"]);
        Assert.Null(record.After["ownerUserId"]);
        Assert.Equal("false", record.After["isActive"]);
    }

    [Fact]
    public async Task CreatePartnerShop_WithAnEligibleOwner_StartsInactive_AndRecordsTheOwnerButNoContactDetails()
    {
        var owner = await SeedUserAsync(active: true, Role.PoojaShop);

        var shop = await service.CreateAsync(Admin, new CreateShopInput("Lakshmi Stores", "Partner", owner,
            "Family shop since 1990", "+91 98765 43210", "lakshmi@example.com", "Thane"));

        Assert.Equal(("partner", owner, false), (shop.OperatedBy, shop.OwnerUserId, shop.IsActive));
        Assert.Equal(("+91 98765 43210", "lakshmi@example.com", "Family shop since 1990"), (shop.ContactPhone, shop.ContactEmail, shop.Description));
        var record = Assert.Single(audit.Entries);
        Assert.Equal(owner.ToString(), record.After!["ownerUserId"]);
        AssertNoContactDetails(record);
    }

    [Fact]
    public async Task CreatePartnerShop_WithoutAnOwner_IsAFieldError_AndNothingIsStoredOrAudited()
    {
        var error = await Assert.ThrowsAsync<CatalogAdminException>(() => service.CreateAsync(Admin, new CreateShopInput("Shop", "partner")));

        Assert.Equal(("shop_invalid", 400), (error.Code, error.Status));
        Assert.Contains("ownerUserId", error.Errors!.Keys);
        Assert.Empty(shops.All);
        Assert.Empty(audit.Entries);
    }

    [Fact]
    public async Task CreateDharmaShop_WithAnOwner_IsAFieldError()
    {
        var owner = await SeedUserAsync(active: true, Role.PoojaShop);

        var error = await Assert.ThrowsAsync<CatalogAdminException>(() => service.CreateAsync(Admin, new CreateShopInput("Shop", "dharma", owner)));

        Assert.Equal(400, error.Status);
        Assert.Contains("ownerUserId", error.Errors!.Keys);
        Assert.Empty(shops.All);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("marketplace")]
    public async Task Create_RequiresAKnownOperatingModel(string? operatedBy)
    {
        var error = await Assert.ThrowsAsync<CatalogAdminException>(() => service.CreateAsync(Admin, new CreateShopInput("Shop", operatedBy)));

        Assert.Contains("operatedBy", error.Errors!.Keys);
    }

    [Theory]
    [InlineData("missing", "owner_not_found")]
    [InlineData("inactive", "owner_inactive")]
    [InlineData("customer", "owner_missing_role")]
    public async Task CreatePartnerShop_WithAnIneligibleOwner_IsDenied_Audited_AndReleasesTheLock(string kind, string auditReason)
    {
        var owner = kind switch
        {
            "missing" => Guid.NewGuid(),
            "inactive" => await SeedUserAsync(active: false, Role.PoojaShop),
            _ => await SeedUserAsync(active: true, Role.Customer)
        };

        var error = await Assert.ThrowsAsync<CatalogAdminException>(() => service.CreateAsync(Admin, new CreateShopInput("Shop", "partner", owner)));

        Assert.Equal(("owner_not_eligible", 409), (error.Code, error.Status));
        Assert.Contains("ownerUserId", error.Errors!.Keys);
        Assert.Empty(shops.All);
        var record = Assert.Single(audit.Entries);
        Assert.Equal((AdminAuditOutcome.Denied, auditReason), (record.Outcome, record.Reason));
        await AssertRoleLockIsFreeAsync();
    }

    // ---- update ----

    [Fact]
    public async Task Update_TrimsAndReplacesTheProfile_AuditsOnlyFieldNames_AndBumpsTheVersion()
    {
        var shop = shops.Add(Partner(await SeedUserAsync(active: true, Role.PoojaShop)) with { ContactPhone = "+91 90000 00001", City = "Thane" });

        var updated = await service.UpdateAsync(Admin, shop.Id,
            new ShopProfileInput(" Lakshmi Stores ", " New description ", "+91 90000 00002", "shop@example.com", "Thane"), Version(shop));

        Assert.Equal(("Lakshmi Stores", "New description", "+91 90000 00002", "shop@example.com"), (updated.Name, updated.Description, updated.ContactPhone, updated.ContactEmail));
        Assert.NotEqual(EntityVersion.Of(shop.UpdatedAtUtc), updated.Version);
        Assert.Equal(shop.OwnerUserId, updated.OwnerUserId);
        var record = Assert.Single(audit.Entries);
        Assert.Equal(ShopAdministrationService.UpdateAction, record.Action);
        Assert.Equal("contactEmail,contactPhone,description,name", string.Join(',', record.After!["changedFields"]!.Split(',').Order(StringComparer.Ordinal)));
        AssertNoContactDetails(record);
    }

    [Fact]
    public async Task Update_WithNoChange_WritesNothing_AndIsNotAudited()
    {
        var shop = shops.Add(Dharma() with { Description = "Desc", City = "Pune" });

        var result = await service.UpdateAsync(Admin, shop.Id, new ShopProfileInput(" Dharma Store ", "Desc ", null, " ", "Pune"), Version(shop));

        Assert.Equal(EntityVersion.Of(shop.UpdatedAtUtc), result.Version);
        Assert.Equal(shop, shops.Row(shop.Id));
        Assert.Empty(audit.Entries);
    }

    [Theory]
    [InlineData("name", "", null, null, null, null)]
    [InlineData("name", "x201", null, null, null, null)]
    [InlineData("description", "Shop", "x501", null, null, null)]
    [InlineData("contactPhone", "Shop", null, "x33", null, null)]
    [InlineData("contactPhone", "Shop", null, "call me", null, null)]
    [InlineData("contactPhone", "Shop", null, "12345", null, null)]
    [InlineData("contactPhone", "Shop", null, "+1234567890123456", null, null)]
    [InlineData("contactEmail", "Shop", null, null, "not-an-email", null)]
    [InlineData("contactEmail", "Shop", null, null, "Name <a@b.com>", null)]
    [InlineData("contactEmail", "Shop", null, null, "a@localhost", null)]
    [InlineData("contactEmail", "Shop", null, null, "x255", null)]
    [InlineData("city", "Shop", null, null, null, "x101")]
    public async Task Update_ValidatesEveryField(string field, string name, string? description, string? phone, string? email, string? city)
    {
        var shop = shops.Add(Dharma());

        var error = await Assert.ThrowsAsync<CatalogAdminException>(() => service.UpdateAsync(Admin, shop.Id,
            new ShopProfileInput(Expand(name), Expand(description), Expand(phone), Expand(email), Expand(city)), Version(shop)));

        Assert.Equal(("shop_invalid", 400), (error.Code, error.Status));
        Assert.Equal(new[] { field }, error.Errors!.Keys.ToArray());
        Assert.Equal(shop, shops.Row(shop.Id));
        Assert.Empty(audit.Entries);
    }

    [Theory]
    [InlineData("+91 98765 43210")]
    [InlineData("(022) 2345-6789")]
    [InlineData("9876543210")]
    public async Task Update_AcceptsCommonPhoneFormats(string phone)
    {
        var shop = shops.Add(Dharma());

        var updated = await service.UpdateAsync(Admin, shop.Id, new ShopProfileInput("Shop", ContactPhone: phone), Version(shop));

        Assert.Equal(phone, updated.ContactPhone);
    }

    // ---- versions ----

    [Fact]
    public async Task StaleOrMissingVersion_IsRefused_OnEveryCommand()
    {
        var owner = await SeedUserAsync(active: true, Role.PoojaShop);
        var shop = shops.Add(Dharma());
        var activeShop = shops.Add(Dharma() with { IsActive = true });
        const string stale = "\"v1-123\"";

        var stales = new[]
        {
            await Assert.ThrowsAsync<CatalogAdminException>(() => service.UpdateAsync(Admin, shop.Id, new ShopProfileInput("New"), stale)),
            await Assert.ThrowsAsync<CatalogAdminException>(() => service.ActivateAsync(Admin, shop.Id, stale)),
            await Assert.ThrowsAsync<CatalogAdminException>(() => service.DeactivateAsync(Admin, activeShop.Id, new ShopDeactivationInput("other"), stale)),
            await Assert.ThrowsAsync<CatalogAdminException>(() => service.ChangeOwnershipAsync(Admin, shop.Id, new ShopOwnershipInput("partner", owner), stale))
        };
        var missing = new[]
        {
            await Assert.ThrowsAsync<CatalogAdminException>(() => service.UpdateAsync(Admin, shop.Id, new ShopProfileInput("New"), null)),
            await Assert.ThrowsAsync<CatalogAdminException>(() => service.ActivateAsync(Admin, shop.Id, " ")),
            await Assert.ThrowsAsync<CatalogAdminException>(() => service.DeactivateAsync(Admin, activeShop.Id, new ShopDeactivationInput("other"), null)),
            await Assert.ThrowsAsync<CatalogAdminException>(() => service.ChangeOwnershipAsync(Admin, shop.Id, new ShopOwnershipInput("partner", owner), null))
        };

        Assert.All(stales, error => Assert.Equal(("version_mismatch", 412), (error.Code, error.Status)));
        Assert.All(missing, error => Assert.Equal(("precondition_required", 428), (error.Code, error.Status)));
        Assert.Equal((shop, activeShop), (shops.Row(shop.Id), shops.Row(activeShop.Id)));
        Assert.Equal(4, audit.Entries.Count); // the stale attempts only; a missing If-Match is not audited
        Assert.All(audit.Entries, record => Assert.Equal((AdminAuditOutcome.Denied, "version_mismatch"), (record.Outcome, record.Reason)));
        Assert.Equal(0, eligibility.Calls); // the version is checked before the owner
        await AssertRoleLockIsFreeAsync();
    }

    [Fact]
    public async Task AChangeCommittedBetweenReadAndSave_IsReportedAs412_AndAuditedAsDenied()
    {
        var shop = shops.Add(Dharma());
        shops.BeforeUpdate = () => shops.Replace(shop with { UpdatedAtUtc = shop.UpdatedAtUtc.AddSeconds(1) }); // a concurrent writer

        var error = await Assert.ThrowsAsync<CatalogAdminException>(() => service.UpdateAsync(Admin, shop.Id, new ShopProfileInput("New"), Version(shop)));

        Assert.Equal(("version_mismatch", 412), (error.Code, error.Status));
        Assert.Equal((AdminAuditOutcome.Denied, "version_mismatch"), (audit.Entries.Single().Outcome, audit.Entries.Single().Reason));
    }

    [Fact]
    public async Task UnknownShop_Is404_AndNotAudited()
    {
        var error = await Assert.ThrowsAsync<CatalogAdminException>(() => service.UpdateAsync(Admin, Guid.NewGuid(), new ShopProfileInput("New"), "\"v1-1\""));

        Assert.Equal(("shop_not_found", 404), (error.Code, error.Status));
        Assert.Empty(audit.Entries);
    }

    // ---- activate / deactivate ----

    [Fact]
    public async Task ActivateThenDeactivate_RecordAdminActivated_ThenTheChosenReason()
    {
        var owner = await SeedUserAsync(active: true, Role.PoojaShop);
        var shop = shops.Add(Partner(owner));

        var active = await service.ActivateAsync(Admin, shop.Id, Version(shop));
        var inactive = await service.DeactivateAsync(Admin, shop.Id, new ShopDeactivationInput(" Policy_Violation "), active.Version);

        Assert.True(active.IsActive);
        Assert.False(inactive.IsActive);
        Assert.False(shops.Row(shop.Id)!.IsActive);
        var records = audit.Entries;
        Assert.Equal((ShopAdministrationService.ActivateAction, ShopRules.AdminActivatedReason, "false", "true"),
            (records[0].Action, records[0].Reason, records[0].Before!["isActive"], records[0].After!["isActive"]));
        Assert.Equal((ShopAdministrationService.DeactivateAction, "policy_violation", AdminAuditOutcome.Succeeded),
            (records[1].Action, records[1].Reason, records[1].Outcome));
        Assert.False(records[1].After!.ContainsKey(ShopAdministrationService.ExplanationAuditKey)); // none given
        Assert.Equal(new[] { owner }, eligibility.Checked); // the activation checked the owner; the deactivation did not
        await AssertRoleLockIsFreeAsync();
    }

    [Fact]
    public async Task ActivatingADharmaShop_ChecksNoOwner()
    {
        var shop = shops.Add(Dharma());

        var result = await service.ActivateAsync(Admin, shop.Id, Version(shop));

        Assert.True(result.IsActive);
        Assert.Equal(0, eligibility.Calls);
        Assert.Equal(ShopRules.AdminActivatedReason, audit.Entries.Single().Reason);
    }

    [Theory]
    [InlineData("inactive", "owner_inactive", "The owner's account is deactivated.")]
    [InlineData("customer", "owner_missing_role", "The owner does not have the POOJA_SHOP role. Grant it first.")]
    [InlineData("missing", "owner_not_found", "The owner no longer exists.")]
    public async Task ActivatingAPartnerShop_WhoseOwnerIsNotEligible_IsDenied_Audited_AndTheShopStaysInactive(string kind, string auditReason, string message)
    {
        var owner = kind switch
        {
            "inactive" => await SeedUserAsync(active: false, Role.PoojaShop),
            "customer" => await SeedUserAsync(active: true, Role.Customer),
            _ => Guid.NewGuid()
        };
        var shop = shops.Add(Partner(owner));

        var error = await Assert.ThrowsAsync<CatalogAdminException>(() => service.ActivateAsync(Admin, shop.Id, Version(shop)));

        Assert.Equal(("owner_not_eligible", 409), (error.Code, error.Status));
        Assert.Equal(new[] { message }, error.Errors!["ownerUserId"]);
        Assert.Equal(shop, shops.Row(shop.Id));
        var record = Assert.Single(audit.Entries);
        Assert.Equal((ShopAdministrationService.ActivateAction, AdminAuditOutcome.Denied, auditReason), (record.Action, record.Outcome, record.Reason));
        await AssertRoleLockIsFreeAsync();
    }

    [Fact]
    public async Task ActivatingAnActiveShop_ChecksNothing_WritesNothing_AndIsNotAudited()
    {
        // Even when the owner has been deactivated since: nothing changes, so nothing is decided.
        var shop = shops.Add(Partner(await SeedUserAsync(active: false, Role.PoojaShop)) with { IsActive = true });

        var result = await service.ActivateAsync(Admin, shop.Id, Version(shop));

        Assert.Equal((true, EntityVersion.Of(shop.UpdatedAtUtc)), (result.IsActive, result.Version));
        Assert.Equal(0, eligibility.Calls);
        Assert.Empty(audit.Entries);
    }

    [Fact]
    public async Task DeactivatingAnInactiveShop_WritesNothing_AndIsNotAudited()
    {
        var shop = shops.Add(Dharma());

        var result = await service.DeactivateAsync(Admin, shop.Id, new ShopDeactivationInput("other", "Already closed"), Version(shop));

        Assert.Equal((false, EntityVersion.Of(shop.UpdatedAtUtc)), (result.IsActive, result.Version));
        Assert.Empty(audit.Entries);
    }

    [Fact]
    public async Task Deactivation_NeverChecksTheOwner()
    {
        // An owner who is deactivated and has no POOJA_SHOP: the shop can still be taken offline.
        var shop = shops.Add(Partner(await SeedUserAsync(active: false, Role.Customer)) with { IsActive = true });

        var result = await service.DeactivateAsync(Admin, shop.Id, new ShopDeactivationInput("quality_issue"), Version(shop));

        Assert.False(result.IsActive);
        Assert.Equal(0, eligibility.Calls);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("admin_activated")] // the activation reason is not a deactivation reason
    [InlineData("verification_completed")] // nor are the activation codes proposed in Step 3
    [InlineData("Owner asked us to close it")] // free text is never a reason code
    public async Task Deactivation_RequiresAKnownReasonCode(string? reason)
    {
        var shop = shops.Add(Dharma() with { IsActive = true });

        var error = await Assert.ThrowsAsync<CatalogAdminException>(() =>
            service.DeactivateAsync(Admin, shop.Id, new ShopDeactivationInput(reason), Version(shop)));

        Assert.Equal(("shop_invalid", 400), (error.Code, error.Status));
        Assert.Equal(ReasonField, error.Errors!.Keys.ToArray());
        Assert.Contains("other, owner_request, policy_violation, quality_issue, temporarily_closed, verification_pending", Assert.Single(error.Errors["reason"]), StringComparison.Ordinal);
        Assert.Equal(shop, shops.Row(shop.Id));
        Assert.Empty(audit.Entries);
    }

    [Fact]
    public async Task Deactivation_KeepsTheTrimmedExplanation_InTheAuditRecordOnly()
    {
        var shop = shops.Add(Dharma() with { IsActive = true });
        const string explanation = "  Repeated complaints about expired kumkum.\nClosed until new stock arrives on 15.01.2027.  ";

        var result = await service.DeactivateAsync(Admin, shop.Id, new ShopDeactivationInput("quality_issue", explanation), Version(shop));

        Assert.False(result.IsActive);
        var record = Assert.Single(audit.Entries);
        Assert.Equal("quality_issue", record.Reason);
        Assert.Equal(explanation.Trim(), record.After![ShopAdministrationService.ExplanationAuditKey]);
        Assert.False(record.Before!.ContainsKey(ShopAdministrationService.ExplanationAuditKey));
        Assert.DoesNotContain(explanation.Trim(), result.ToString(), StringComparison.Ordinal); // not part of the shop
    }

    [Theory]
    [InlineData("Owner can be reached on +91 98765 43210")]
    [InlineData("Call 9876543210 before reopening")]
    [InlineData("Landline (022) 2345-6789")]
    [InlineData("+91-98765-43210")]
    [InlineData("संपर्क ९८७६५४३२१० पर करें")] // Devanagari digits
    [InlineData("Ask owner@example.com for the invoice")]
    // Dates are not phone numbers, but a phone number cannot hide behind one either.
    [InlineData("Call 98765 43210 after 2027-01-15")]
    [InlineData("Owner: 98765 2027-01-15 43210")] // the digits on both sides of the date count together
    [InlineData("National helpline 1800-11-4000")] // grouped like a date, but not one
    [InlineData("Ref 2027-13-45")] // there is no month 13: eight digits, not a date
    [InlineData("Closed 15-01-27 10:30")] // a two-digit year is not recognised as a date: eight digits
    [InlineData("Order 1234567 closed 2027-01-15")] // a long number is still refused next to a date
    [InlineData("Bell\u0007character")]
    [InlineData("words501")] // longer than an audit value holds
    // The audit trail would store each of these as [REDACTED], losing the whole explanation.
    [InlineData("Notice at https://example.com/notices/2026/shop_closures_december")] // 39-character run
    [InlineData("Ref ABCDEFGHIJKLMNOPQRSTUVWXYZ123456")] // 32-character run
    [InlineData("The bearer of the licence has left")]
    public async Task Deactivation_RefusesAnExplanation_ThatIsTooLong_CouldCarryContactDetails_OrWouldBeRedacted(string explanation)
    {
        var shop = shops.Add(Dharma() with { IsActive = true });

        var error = await Assert.ThrowsAsync<CatalogAdminException>(() =>
            service.DeactivateAsync(Admin, shop.Id, new ShopDeactivationInput("other", Words(explanation)), Version(shop)));

        Assert.Equal(("shop_invalid", 400), (error.Code, error.Status));
        Assert.Equal(ExplanationField, error.Errors!.Keys.ToArray());
        Assert.Equal(shop, shops.Row(shop.Id));
        Assert.Empty(audit.Entries);
    }

    [Theory]
    [InlineData("Closed from 15.12.2026 to 15/01/2027")] // dates written with dots or slashes
    // Calendar dates written with hyphens are not phone numbers.
    [InlineData("Closed until 2027-01-15")]
    [InlineData("Closed 2027-01-15 - 2027-02-01 for renovation")] // two dates joined by a hyphen
    [InlineData("Inspection on 2027-01-15 10:30 found expired stock")]
    [InlineData("Closed from 15-01-2027 to 1-2-2027")] // day first
    [InlineData("Notice dated 01-15-2027")] // month first
    [InlineData("बंद २०२७-०१-१५ तक")] // Devanagari digits
    [InlineData("Order DRM-1234 had 3 missing items; refund of 1,50,000 pending")]
    [InlineData("स्टॉक खत्म, 2 हफ्ते बंद")]
    [InlineData("Line one\r\n\tLine two")]
    [InlineData("Notice at https://example.com/notices")] // a short link is kept
    [InlineData("Ref ABCDEFGHIJKLMNOPQRSTUVWXYZ12345")] // 31 characters in a row are kept
    [InlineData("words500")] // exactly as long as an audit value holds
    public async Task Deactivation_AcceptsOrdinaryExplanations_UpToTheAuditValueLimit(string explanation)
    {
        var shop = shops.Add(Dharma() with { IsActive = true });

        await service.DeactivateAsync(Admin, shop.Id, new ShopDeactivationInput("other", Words(explanation)), Version(shop));

        Assert.Equal(Words(explanation)!.Trim(), Assert.Single(audit.Entries).After![ShopAdministrationService.ExplanationAuditKey]);
    }

    [Fact]
    public async Task TheRoleLock_IsHeldUntilTheActivationCompletes_SoARoleRemovalWaits()
    {
        var admin = await SeedUserAsync(active: true, Role.Admin);
        var owner = await SeedUserAsync(active: true, Role.PoojaShop);
        var shop = shops.Add(Partner(owner));
        var staging = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        shops.BeforeUpdate = async () => { staging.SetResult(); await release.Task; };
        var roles = new RoleManagementService(identity, new ShopAccessService(shops, new UserSummaryQuery(identity)), new InMemoryAdminAuditTrail(),
            new NoOpTransactionBoundary(), TimeProvider.System, NullLogger<RoleManagementService>.Instance);

        var activation = service.ActivateAsync(Admin, shop.Id, Version(shop));
        await staging.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var removal = roles.RemoveRoleAsync(new AuditActor(admin, Guid.NewGuid(), "unit-activation-race"), owner, RoleCodes.PoojaShop, RoleManagementService.VersionOf([RoleCodes.PoojaShop]));
        await Task.Delay(Blocked);
        Assert.False(removal.IsCompleted, "The removal must wait for the lock held by the activation.");

        release.SetResult();
        Assert.True((await activation.WaitAsync(TimeSpan.FromSeconds(5))).IsActive);
        var refused = await Assert.ThrowsAsync<RoleManagementException>(() => removal.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal("owns_shops", refused.Code);
    }

    // ---- ownership ----

    [Fact]
    public async Task PartnerTransfer_ChangesOnlyTheOwner_AndIsAudited()
    {
        var oldOwner = await SeedUserAsync(active: true, Role.PoojaShop);
        var newOwner = await SeedUserAsync(active: true, Role.PoojaShop);
        var shop = shops.Add(Partner(oldOwner) with { IsActive = true, ContactPhone = "+91 90000 00003" });

        var result = await service.ChangeOwnershipAsync(Admin, shop.Id, new ShopOwnershipInput("partner", newOwner), Version(shop));

        Assert.Equal(("partner", newOwner), (result.OperatedBy, result.OwnerUserId));
        Assert.Equal(shop with { OwnerUserId = newOwner, UpdatedAtUtc = shops.Row(shop.Id)!.UpdatedAtUtc }, shops.Row(shop.Id));
        var record = Assert.Single(audit.Entries);
        Assert.Equal((ShopAdministrationService.OwnershipAction, "partner_transfer"), (record.Action, record.After!["change"]));
        Assert.Equal((oldOwner.ToString(), newOwner.ToString()), (record.Before!["ownerUserId"], record.After["ownerUserId"]));
        AssertNoContactDetails(record);
        await AssertRoleLockIsFreeAsync();
    }

    [Fact]
    public async Task DharmaToPartner_AssignsTheOwnerInTheSameAuditedChange()
    {
        var owner = await SeedUserAsync(active: true, Role.PoojaShop);
        var shop = shops.Add(Dharma());

        var result = await service.ChangeOwnershipAsync(Admin, shop.Id, new ShopOwnershipInput("partner", owner), Version(shop));

        Assert.Equal(("partner", owner), (result.OperatedBy, result.OwnerUserId));
        var record = Assert.Single(audit.Entries);
        Assert.Equal(("dharma", "partner", "dharma_to_partner"), (record.Before!["operatedBy"], record.After!["operatedBy"], record.After["change"]));
        Assert.Null(record.Before["ownerUserId"]);
    }

    [Fact]
    public async Task PartnerToDharma_ClearsTheOwner_WithoutAnyRoleCheck()
    {
        // Even an owner who has since been deactivated can be taken off their shop.
        var owner = await SeedUserAsync(active: false, Role.PoojaShop);
        var shop = shops.Add(Partner(owner));

        var result = await service.ChangeOwnershipAsync(Admin, shop.Id, new ShopOwnershipInput("dharma"), Version(shop));

        Assert.Equal(("dharma", (Guid?)null), (result.OperatedBy, result.OwnerUserId));
        var record = Assert.Single(audit.Entries);
        Assert.Equal((owner.ToString(), null, "partner_to_dharma"), (record.Before!["ownerUserId"], record.After!["ownerUserId"], record.After["change"]));
    }

    [Fact]
    public async Task ADharmaShopCannotGetAnOwnerWithoutBecomingAPartnerShop()
    {
        var owner = await SeedUserAsync(active: true, Role.PoojaShop);
        var shop = shops.Add(Dharma());

        var error = await Assert.ThrowsAsync<CatalogAdminException>(() =>
            service.ChangeOwnershipAsync(Admin, shop.Id, new ShopOwnershipInput("dharma", owner), Version(shop)));
        var noOwner = await Assert.ThrowsAsync<CatalogAdminException>(() =>
            service.ChangeOwnershipAsync(Admin, shop.Id, new ShopOwnershipInput("partner"), Version(shop)));

        Assert.Contains("ownerUserId", error.Errors!.Keys);
        Assert.Contains("ownerUserId", noOwner.Errors!.Keys);
        Assert.Equal(shop, shops.Row(shop.Id));
    }

    [Theory]
    [InlineData("inactive", "owner_inactive")]
    [InlineData("customer", "owner_missing_role")]
    [InlineData("missing", "owner_not_found")]
    public async Task Transfer_ToAnIneligibleOwner_IsDenied_LeavesTheShopUnchanged(string kind, string auditReason)
    {
        var shop = shops.Add(Partner(await SeedUserAsync(active: true, Role.PoojaShop)));
        var target = kind switch
        {
            "inactive" => await SeedUserAsync(active: false, Role.PoojaShop),
            "customer" => await SeedUserAsync(active: true, Role.Customer),
            _ => Guid.NewGuid()
        };

        var error = await Assert.ThrowsAsync<CatalogAdminException>(() =>
            service.ChangeOwnershipAsync(Admin, shop.Id, new ShopOwnershipInput("partner", target), Version(shop)));

        Assert.Equal(("owner_not_eligible", 409), (error.Code, error.Status));
        Assert.Equal(shop, shops.Row(shop.Id));
        Assert.Equal((AdminAuditOutcome.Denied, auditReason), (audit.Entries.Single().Outcome, audit.Entries.Single().Reason));
        await AssertRoleLockIsFreeAsync();
    }

    [Fact]
    public async Task OwnershipChange_ToTheSameOwner_IsANoOp_WithoutARoleCheck()
    {
        // The current owner was deactivated after taking the shop; re-submitting the same owner changes nothing.
        var owner = await SeedUserAsync(active: false, Role.PoojaShop);
        var shop = shops.Add(Partner(owner));

        var result = await service.ChangeOwnershipAsync(Admin, shop.Id, new ShopOwnershipInput("partner", owner), Version(shop));

        Assert.Equal(EntityVersion.Of(shop.UpdatedAtUtc), result.Version);
        Assert.Empty(audit.Entries);
    }

    [Fact]
    public async Task TheRoleLock_IsHeldUntilTheOwnershipChangeCompletes_SoARoleRemovalWaitsAndIsRefused()
    {
        var admin = await SeedUserAsync(active: true, Role.Admin);
        var newOwner = await SeedUserAsync(active: true, Role.PoojaShop);
        var shop = shops.Add(Dharma());
        var staging = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        shops.BeforeUpdate = async () => { staging.SetResult(); await release.Task; };
        var roles = new RoleManagementService(identity, new ShopAccessService(shops, new UserSummaryQuery(identity)), new InMemoryAdminAuditTrail(),
            new NoOpTransactionBoundary(), TimeProvider.System, NullLogger<RoleManagementService>.Instance);

        var change = service.ChangeOwnershipAsync(Admin, shop.Id, new ShopOwnershipInput("partner", newOwner), Version(shop));
        await staging.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var removal = roles.RemoveRoleAsync(new AuditActor(admin, Guid.NewGuid(), "unit-race"), newOwner, RoleCodes.PoojaShop, RoleManagementService.VersionOf([RoleCodes.PoojaShop]));
        await Task.Delay(Blocked);
        Assert.False(removal.IsCompleted, "The removal must wait for the lock held by the ownership change.");

        release.SetResult();
        await change.WaitAsync(TimeSpan.FromSeconds(5));
        var refused = await Assert.ThrowsAsync<RoleManagementException>(() => removal.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal("owns_shops", refused.Code);
        Assert.Equal(newOwner, shops.Row(shop.Id)!.OwnerUserId);
    }

    [Fact]
    public async Task AFailedWrite_IsAuditedAsFailed_AndReleasesTheRoleLock()
    {
        var owner = await SeedUserAsync(active: true, Role.PoojaShop);
        var shop = shops.Add(Dharma());
        shops.BeforeUpdate = () => throw new TimeoutException("database timeout");

        await Assert.ThrowsAsync<TimeoutException>(() => service.ChangeOwnershipAsync(Admin, shop.Id, new ShopOwnershipInput("partner", owner), Version(shop)));

        Assert.Equal(shop, shops.Row(shop.Id));
        var record = Assert.Single(audit.Entries); // the in-memory trail keeps nothing staged for a failed write here
        Assert.Equal((AdminAuditOutcome.Failed, "unexpected_error"), (record.Outcome, record.Reason));
        await AssertRoleLockIsFreeAsync();
    }

    // ---- helpers ----

    private static string Version(ShopSnapshot shop) => $"\"{EntityVersion.Of(shop.UpdatedAtUtc)}\"";

    private static ShopSnapshot Dharma()
    {
        var now = EntityVersion.Truncate(DateTimeOffset.UtcNow.AddMinutes(-5));
        return new ShopSnapshot(Guid.NewGuid(), null, "Dharma Store", false, now, now, ShopOperatedBy.Dharma);
    }

    private static ShopSnapshot Partner(Guid owner) => Dharma() with { OperatedBy = ShopOperatedBy.Partner, OwnerUserId = owner, Name = "Partner Store" };

    private static string? Expand(string? value) =>
        value is not null && value.Length > 1 && value[0] == 'x' && int.TryParse(value[1..], out var length) ? new string('a', length) : value;

    /// <summary>
    /// "words&lt;n&gt;" becomes n characters of ordinary words (never 32 letters in a row, which the audit
    /// trail would redact as a possible secret); anything else is returned unchanged.
    /// </summary>
    private static string? Words(string? value) =>
        value is not null && value.StartsWith("words", StringComparison.Ordinal) && int.TryParse(value[5..], out var length)
            ? string.Concat(Enumerable.Repeat("pooja ", length / 6 + 1))[..length]
            : value;

    private static void AssertNoContactDetails(AdminAuditEntry record)
    {
        foreach (var values in new[] { record.Before, record.After })
        {
            if (values is null) continue;
            Assert.DoesNotContain(values.Keys, key => key is "contactPhone" or "contactEmail" or "description");
            Assert.DoesNotContain(values.Values, value => value is not null && (value.Contains('@') || value.Contains("+91", StringComparison.Ordinal)));
        }
    }

    private async Task AssertRoleLockIsFreeAsync()
    {
        var acquired = identity.LockRoleAssignmentsAsync(default);
        await using var handle = await acquired.WaitAsync(TimeSpan.FromSeconds(2));
    }

    private async Task<Guid> SeedUserAsync(bool active, params Role[] roles)
    {
        var user = new User { Phone = new PhoneNumber($"+9198{Random.Shared.Next(10000000, 99999999)}"), IsActive = active };
        await identity.SaveUserAsync(user, default);
        foreach (var role in roles)
        {
            await identity.SaveRoleAsync(role, default);
            await identity.SaveUserRoleAsync(new UserRole { UserId = user.Id, RoleId = role.Id }, default);
        }
        return user.Id;
    }

    /// <summary>The real owner check (with its role lock), recording whose eligibility was checked.</summary>
    private sealed class RecordingEligibility(IShopOwnerEligibilityCheck inner) : IShopOwnerEligibilityCheck
    {
        private readonly ConcurrentQueue<Guid> checkedUsers = new();

        public Guid[] Checked => checkedUsers.ToArray();
        public int Calls => checkedUsers.Count;

        public Task<ShopOwnerCheck> LockAndCheckAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            checkedUsers.Enqueue(userId);
            return inner.LockAndCheckAsync(userId, cancellationToken);
        }
    }

    /// <summary>Shop rows in memory. Like MySQL, a staged update is refused when the version no longer matches.</summary>
    private sealed class MemoryShops : IShopStore
    {
        private readonly ConcurrentDictionary<Guid, ShopSnapshot> rows = new();

        public Func<Task>? BeforeUpdate { get; set; }
        public IReadOnlyCollection<ShopSnapshot> All => rows.Values.ToArray();
        public ShopSnapshot? Row(Guid id) => rows.GetValueOrDefault(id);
        public ShopSnapshot Add(ShopSnapshot shop) => rows[shop.Id] = shop;
        public Task Replace(ShopSnapshot shop) { rows[shop.Id] = shop; return Task.CompletedTask; }

        public Task<ShopSnapshot?> GetShopAsync(Guid shopId, CancellationToken cancellationToken = default) => Task.FromResult(rows.GetValueOrDefault(shopId));

        public Task<PagedResult<ShopOverview>> ListShopsAsync(ShopListQuery query, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ShopOverview?> GetShopOverviewAsync(Guid shopId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<ShopSnapshot>> ListShopsOwnedByAsync(Guid ownerUserId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ShopSnapshot>>(rows.Values.Where(shop => shop.OwnerUserId == ownerUserId).ToArray());

        public Task StageShopCreateAsync(ShopSnapshot shop, CancellationToken cancellationToken = default)
        {
            if (!rows.TryAdd(shop.Id, shop)) throw new DuplicateKeyException("Duplicate shop id.");
            return Task.CompletedTask;
        }

        public async Task StageShopUpdateAsync(ShopSnapshot original, ShopSnapshot updated, CancellationToken cancellationToken = default)
        {
            if (BeforeUpdate is { } hook) await hook();
            if (!rows.TryGetValue(original.Id, out var current) || current.UpdatedAtUtc != original.UpdatedAtUtc)
                throw new ConcurrencyConflictException("Stale shop.");
            rows[original.Id] = updated;
        }
    }
}
