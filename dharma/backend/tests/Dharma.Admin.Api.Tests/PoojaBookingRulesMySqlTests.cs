using Dharma.Booking.Application;
using Dharma.Booking.Domain;
using Dharma.Pandit.Application;
using Dharma.Pandit.Domain;
using static Dharma.Admin.Api.Tests.BookingHost;

namespace Dharma.Admin.Api.Tests;

/// <summary>Bookings on real MySQL without any race: who is asked, who may do what, what is copied, and what is never written down.</summary>
public sealed class PoojaBookingRulesMySqlTests(FoodFixture fixture) : IClassFixture<FoodFixture>
{
    private static Task<PoojaBooking> DeclineAsync(BookingHost host, Bookable pandit, PoojaBooking seen) => host.PanditAsync(service => service.DeclineAsync(pandit.Self.UserId, pandit.Id, seen.Id, "Invented private reason", BookingETag.Of(seen)));

    /// <summary>B11: the fewest ceremonies in the 30 days around the date, then whoever was asked longest ago, then the smaller id.</summary>
    [Fact]
    public async Task TheWorkIsSharedFairly()
    {
        await using var host = await CreateAsync(fixture);
        var (pooja, code, pandits) = await host.WorldAsync(pandits: 3);
        var ids = pandits.Select(pandit => pandit.Id).OrderBy(id => id.ToString(), StringComparer.Ordinal).ToArray();
        async Task<Guid> AskAsync(int days) => (await host.RequestAsync(await host.Food.AddUserAsync(), pooja, code, At(10, days: days))).Active.Single().PanditId;
        // Nobody has anything yet: by id. Then those who have less, and among them whoever was asked longest ago.
        Assert.Equal(ids, new[] { await AskAsync(20), await AskAsync(21), await AskAsync(22) });
        Assert.Equal(ids[0], await AskAsync(23));
        Assert.Equal(ids[1], await AskAsync(24));
        // More than 15 days away nothing of this counts, only who was asked longest ago.
        Assert.Equal(ids[2], await AskAsync(50));
        Assert.Equal(ids[0], await AskAsync(70));
        // The window ends before the 15th day after: of the third one only day 22 counts, and not day 50. The others have two ceremonies each.
        Assert.Equal(ids[2], await AskAsync(35));
        await host.AssertConsistentAsync();
    }

    /// <summary>B2: nobody is asked twice, the deadline stays, and without anybody else the request ends.</summary>
    [Fact]
    public async Task WhoDeclines_IsFollowedByTheNextOne_UntilNobodyIsLeft()
    {
        await using var host = await CreateAsync(fixture);
        var (pooja, code, pandits) = await host.WorldAsync(pandits: 3);
        var booking = await host.RequestAsync(await host.Food.AddUserAsync(), pooja, code, At(10));
        var (deadline, asked) = (booking.DeadlineUtc, new List<Guid>());
        while (booking.State == BookingState.Requested)
        {
            asked.Add(booking.Active.Single().PanditId);
            booking = await DeclineAsync(host, pandits.Single(pandit => pandit.Id == asked[^1]), booking);
            Assert.Equal(deadline, booking.DeadlineUtc);
        }
        Assert.Equal((BookingState.Declined, 4L), (booking.State, booking.Version));
        Assert.Equal(pandits.Select(pandit => pandit.Id).Order(), asked.Order());
        await host.AssertConsistentAsync();
    }

    /// <summary>A booking of somebody else does not exist, for customers and for Pandits. Nobody learns which of the two it is.</summary>
    [Fact]
    public async Task Strangers_FindNothing()
    {
        await using var host = await CreateAsync(fixture);
        var (pooja, code, pandits) = await host.WorldAsync();
        var booking = await host.RequestAsync(await host.Food.AddUserAsync(), pooja, code, At(10));
        var (stranger, other, tag) = (await host.Food.AddUserAsync(), await host.ReadyAsync(NewCode(), pooja.Id), BookingETag.Of(booking));
        var pandit = pandits[0];
        Func<Task>[] calls =
        [
            () => host.CustomerAsync(service => service.CancelAsync(stranger, booking.Id, "x", tag)), () => host.CustomerAsync(service => service.CancelAsync(stranger, Guid.NewGuid(), "x", tag)),
            () => host.CustomerAsync(service => service.RequestMoveAsync(stranger, booking.Id, At(14), NewKey(), tag)),
            // Another Pandit, a wrong account for the right Pandit, the right account for another Pandit, and an unknown one.
            () => host.PanditAsync(service => service.AcceptAsync(other.Self.UserId, other.Id, booking.Id, tag)), () => host.PanditAsync(service => service.AcceptAsync(other.Self.UserId, pandit.Id, booking.Id, tag)),
            () => host.PanditAsync(service => service.DeclineAsync(pandit.Self.UserId, other.Id, booking.Id, null, tag)), () => host.PanditAsync(service => service.AcceptAsync(pandit.Self.UserId, Guid.NewGuid(), booking.Id, tag)),
            () => host.PanditAsync(service => service.FinishAsync(booking.CustomerUserId, pandit.Id, booking.Id, new BookingEnd(null), tag)), () => host.PanditAsync(service => service.ReportUnavailableAsync(other.Self.UserId, other.Id, booking.Id, "x", tag)),
            () => host.PanditAsync(service => service.AnswerMoveAsync(other.Self.UserId, other.Id, booking.Id, true, tag)), () => host.AdminAsync(service => service.CancelAsync(host.Admin, Guid.NewGuid(), "x", tag))
        ];
        foreach (var call in calls) await RefusedAsync(BookingException.NotFoundCode, 404, call);
        // Accounts that were switched off.
        await host.Food.DeactivateAsync(booking.CustomerUserId);
        await RefusedAsync("account_inactive", 403, () => host.CustomerAsync(service => service.CancelAsync(booking.CustomerUserId, booking.Id, "x", tag)));
        await host.Food.DeactivateAsync(pandit.Self.UserId);
        await RefusedAsync(BookingException.NotFoundCode, 404, () => host.AcceptAsync(pandit, booking));
        // Missing and old versions.
        foreach (var (value, code2, status) in new[] { (null, "if_match_required", 428), ("\"b1-7\"", "version_mismatch", 412), ("\"s1-1\"", "version_mismatch", 412) }) await RefusedAsync(code2, status, () => host.AdminAsync(service => service.CancelAsync(host.Admin, booking.Id, "x", value)));
        Assert.Equal(1, (await host.ReadAsync(booking.Id)).Version);
    }

    [Fact]
    public async Task WhatIsInvalid_IsRefusedBeforeAnythingIsStored()
    {
        await using var host = await CreateAsync(fixture);
        var (pooja, code, _) = await host.WorldAsync();
        var customer = await host.Food.AddUserAsync();
        var good = RequestFor(pooja, code, At(10));
        Task RequestAsync(BookingRequest request, string? key = null) => host.CustomerAsync(service => service.RequestAsync(customer, request, key ?? NewKey()));
        (BookingRequest Request, string Field)[] invalid =
        [
            (good with { PostalCode = "41100" }, "postalCode"), (good with { PostalCode = "011001" }, "postalCode"), (good with { City = " " }, "city"), (good with { ChargeIds = [Guid.NewGuid()] }, "chargeIds"),
            (good with { Contact = Contact with { Name = "" } }, "contact.name"), (good with { Contact = Contact with { Phone = "9900000001" } }, "contact.phone"), (good with { Contact = Contact with { AddressLine1 = "x\u0000y" } }, "contact.addressLine1"),
            (good with { Contact = Contact with { State = new string('x', 101) } }, "contact.state"), (good with { Contact = Contact with { Instructions = new string('x', 1001) } }, "contact.instructions")
        ];
        foreach (var (request, field) in invalid) Assert.Equal(field, (await RefusedAsync("booking_request_invalid", 400, () => RequestAsync(request))).Field);
        foreach (var key in new[] { "", "short", new string('k', 101), "with spaces in it here" }) await RefusedAsync("idempotency_key_invalid", 400, () => RequestAsync(good, key));
        await RefusedAsync("pooja_not_found", 404, () => RequestAsync(good with { PoojaId = Guid.NewGuid() }));
        await RefusedAsync("pooja_changed", 409, () => RequestAsync(good with { RevisionId = Guid.NewGuid() }));
        // Not on the half hour, too soon, too far away, and where nobody comes.
        foreach (var start in new[] { At(10, 15), DateTimeOffset.UtcNow.AddHours(23), At(10, days: 85), At(7) }) await RefusedAsync(BookingException.TimeNotAvailable, 409, () => RequestAsync(good with { StartsAt = start }));
        await RefusedAsync(BookingException.TimeNotAvailable, 409, () => RequestAsync(good with { PostalCode = NewCode() }));
        Assert.Equal("0", (await host.Food.RowsAsync($"SELECT COUNT(*) FROM `pooja_bookings` WHERE `CustomerUserId` = '{customer}'"))[0][0]);
    }

    /// <summary>The booking keeps what the customer saw; contact data and typed reasons are in their own places and nowhere else.</summary>
    [Fact]
    public async Task ABookingCopiesTheOffer_AndPersonalDataStayWhereTheyBelong()
    {
        await using var host = await CreateAsync(fixture);
        var pooja = await host.PoojaAsync(charges: [new PoojaCharge("Flowers", "For the altar", 5_000), new PoojaCharge("Prasad", "For ten guests", 7_500)], samagri: [new PoojaSamagriItem("Rice", "Washed", 1.5m, "kg", true, SamagriSupplier.Customer, null)]);
        var code = NewCode();
        var pandits = new[] { await host.ReadyAsync(code, pooja.Id), await host.ReadyAsync(code, pooja.Id) };
        var contact = new BookingContact("Zebedee Invented", "+919900012345", "77 Peacock Lane", "Flat Quokka", "Maharashtra", "Beware of the iguana");
        var customer = await host.Food.AddUserAsync();
        var charge = pooja.Live!.Content.Charges.Single(item => item.Name == "Prasad");
        var booking = await host.CustomerAsync(service => service.RequestAsync(customer, new BookingRequest(pooja.Id, pooja.Live.Id, [charge.Id], At(10), code, " Pune ", contact), NewKey()));
        Assert.Equal((217_500L, "Pune", pooja.Live.Id), (booking.Terms.PriceMinor, booking.City, booking.Terms.RevisionId));
        Assert.Equal(["Prasad|7500"], (await host.Food.RowsAsync($"SELECT CONCAT_WS('|', `Name`, `AmountMinor`) FROM `pooja_booking_charges` WHERE `BookingId` = '{booking.Id}'")).Select(row => row[0]));
        Assert.Equal(["Rice|Washed|1.500|kg|1|customer"], (await host.Food.RowsAsync($"SELECT CONCAT_WS('|', `Name`, `Description`, `Quantity`, `Unit`, `IsMandatory`, `SuppliedBy`) FROM `pooja_booking_samagri` WHERE `BookingId` = '{booking.Id}'")).Select(row => row[0]));

        Bookable Who() => pandits.Single(pandit => pandit.Id == booking.Active.Single().PanditId);
        booking = await DeclineAsync(host, Who(), booking);
        booking = await host.AcceptAsync(Who(), booking);
        booking = await host.PanditAsync(service => service.ReportUnavailableAsync(Who().Self.UserId, Who().Id, booking.Id, "Invented private illness", BookingETag.Of(booking)));
        booking = await host.AdminAsync(service => service.CancelAsync(host.Admin, booking.Id, "Invented private refusal", BookingETag.Of(booking)));
        string[] secrets = [contact.Name, contact.Phone, contact.AddressLine1, contact.AddressLine2!, contact.Instructions!, "Invented private"];
        // All text of all tables of this database, except the contact data and, for the reasons, the booking and its assignments.
        foreach (var column in await host.Food.RowsAsync("SELECT `TABLE_NAME`, `COLUMN_NAME` FROM information_schema.COLUMNS WHERE `TABLE_SCHEMA` = DATABASE() AND `DATA_TYPE` IN ('varchar', 'longtext', 'text', 'json')"))
        {
            var allowed = column[0] == "pooja_booking_contacts" ? secrets : (column[0], column[1]) is ("pooja_bookings", "EndReason") or ("pooja_booking_assignments", "Reason") ? ["Invented private"] : [];
            foreach (var secret in secrets.Except(allowed)) Assert.True((await host.Food.RowsAsync($"SELECT COUNT(*) FROM `{column[0]}` WHERE `{column[1]}` LIKE '%{secret}%'"))[0][0] == "0", $"{secret} is in {column[0]}.{column[1]}");
        }
        Assert.Equal(["pooja_booking.cancel Succeeded"], await host.Food.AuditAsync(booking.Id));
        Assert.DoesNotContain("iguana", new BookingRequest(pooja.Id, pooja.Live.Id, [], At(10), code, "Pune", contact).ToString(), StringComparison.Ordinal);
        // No message is planned for anybody.
        Assert.Equal("0", (await host.Food.RowsAsync("SELECT COUNT(*) FROM `outbox_messages` WHERE `EventType` LIKE 'pooja_booking.%' AND `NextAttemptAtUtc` IS NOT NULL"))[0][0]);
        await host.AssertConsistentAsync();
    }
}
