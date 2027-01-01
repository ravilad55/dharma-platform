using Dharma.Booking.Application;
using Dharma.Booking.Domain;

namespace Dharma.Unit.Tests;

/// <summary>The words and times of the booking endpoints.</summary>
public sealed class PoojaBookingCodesTests
{
    private static readonly DateTimeOffset Now = new(2027, 3, 1, 4, 30, 0, TimeSpan.Zero);
    private static readonly string?[] WrongWords = [null, "", "1", "Confirmed", "NotHeld", "not held", "requested,confirmed"];

    [Fact]
    public void EveryStateHasItsWord_AndAnOverdueRequestIsExpiredBeforeTheWorkerRuns()
    {
        Assert.Equal("requested confirmed declined expired cancelled completed not_held", string.Join(' ', Enum.GetValues<BookingState>().Select(state => BookingCodes.Of(state, Now.AddSeconds(1), Now))));
        Assert.Equal("expired confirmed declined expired cancelled completed not_held", string.Join(' ', Enum.GetValues<BookingState>().Select(state => BookingCodes.Of(state, Now, Now))));
        var steps = Enum.GetValues<BookingStepKind>().Select(BookingCodes.Of).ToArray();
        Assert.Equal(steps.Length, steps.Distinct().Count());
        Assert.Contains("unavailability_reported", steps);
    }

    [Fact]
    public void OnlyTheExactWordIsRead()
    {
        Assert.All(Enum.GetValues<BookingState>(), state => Assert.Equal(state, BookingCodes.Require<BookingState>(BookingCodes.Of(state, Now.AddDays(1), Now), "status")));
        Assert.All(WrongWords, wrong => Assert.Equal("status", Assert.Throws<BookingException>(() => BookingCodes.Require<BookingState>(wrong, "status")).Field));
    }

    [Theory]
    [InlineData("2027-03-01T10:00:00+05:30")]
    [InlineData("2027-03-01T10:00+05:30")]
    [InlineData("2027-03-01T04:30:00Z")]
    [InlineData("2027-03-01T04:30:00.000Z")]
    public void ATimeWithAnOffsetIsRead(string text) => Assert.Equal(Now.UtcDateTime, BookingTimes.Require(text, "startsAt").UtcDateTime);

    /// <summary>Without an offset it would be the time of the server.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("2027-03-01")]
    [InlineData("2027-03-01T10:00:00")]
    [InlineData("2027-02-30T10:00:00+05:30")]
    [InlineData("2027-03-01T10:00:00+25:00")]
    [InlineData("01.03.2027 10:00 +05:30")]
    public void EveryOtherTimeIsRefused(string? text) => Assert.Equal("startsAt", Assert.Throws<BookingException>(() => BookingTimes.Require(text, "startsAt")).Field);

    [Theory]
    [InlineData(null, null, "outcome")]
    [InlineData("cancelled", null, "outcome")]
    [InlineData("completed", "customer", "absent")]
    [InlineData("not_held", null, "absent")]
    [InlineData("not_held", "nobody", "absent")]
    public void AnEndThatIsNotClearIsRefused(string? outcome, string? absent, string field) => Assert.Equal(field, Assert.Throws<BookingException>(() => BookingCodes.RequireEnd(outcome, absent)).Field);

    [Fact]
    public void AnEndIsCompletedAlone_OrNotHeldWithWhoWasAbsent()
    {
        Assert.Null(BookingCodes.RequireEnd("completed", null).Absence);
        Assert.All(Enum.GetValues<BookingAbsence>(), absence => Assert.Equal(absence, BookingCodes.RequireEnd("not_held", BookingCodes.Of(absence)).Absence));
    }

    [Fact]
    public void ContactDataAreNeverPrinted()
    {
        var text = new BookingRequest(Guid.Empty, Guid.Empty, [], Now, "411001", "Pune", new BookingContact("Invented Name", "+919900000001", "Street", null, "Invented State", "Ring")).ToString();
        foreach (var word in new[] { "Invented", "+9199", "Street", "Ring" }) Assert.DoesNotContain(word, text, StringComparison.Ordinal);
    }
}
