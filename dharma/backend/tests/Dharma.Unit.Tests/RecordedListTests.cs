using System.Globalization;
using Dharma.Pandit.Application;
using Dharma.Pandit.Domain;
using Dharma.SharedKernel.Abstractions;

namespace Dharma.Unit.Tests;

/// <summary>A list in an audit record is complete, or it is not given out at all.</summary>
public sealed class RecordedListTests
{
    /// <summary>As the program records it: everything passes the cleaning of the audit, which cuts values off and limits their number.</summary>
    private static IReadOnlyDictionary<string, string?> Recorded(string name, IReadOnlyList<string> items)
    {
        var values = new Dictionary<string, string?> { ["version"] = "3", ["changedBy"] = "administrator", ["panditId"] = Guid.NewGuid().ToString() };
        RecordedList.Write(values, name, items);
        var entry = AdminAuditEntry.Create(new AuditActor(Guid.NewGuid(), Guid.NewGuid(), "test"), "pandit.schedule.service_area_changed", "pandit", Guid.NewGuid().ToString(), AdminAuditOutcome.Succeeded, DateTimeOffset.UtcNow, after: values);
        return entry.After!;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(62)]
    [InlineData(63)]
    [InlineData(ServiceArea.MaxPostalCodes)]
    public void EveryPinCode_ComesBack(int count)
    {
        string[] codes = [.. Enumerable.Range(400000, count).Select(code => code.ToString(CultureInfo.InvariantCulture))];
        Assert.Equal(codes, RecordedList.Read(Recorded("serviceArea", codes), "serviceArea"));
    }

    [Fact]
    public void TheLargestNumberOfPoojas_ComesBack()
    {
        string[] ids = [.. Enumerable.Range(0, PerformedPoojas.MaxPoojas).Select(_ => Guid.NewGuid().ToString())];
        Assert.Equal(ids, RecordedList.Read(Recorded("poojas", ids), "poojas"));
    }

    [Fact]
    public void AnIncompleteRecord_IsNotTakenForTheWholeList()
    {
        string[] codes = [.. Enumerable.Range(400000, 200).Select(code => code.ToString(CultureInfo.InvariantCulture))];
        foreach (var missing in new[] { "serviceArea.count", "serviceArea.01", "serviceArea.03", "serviceArea.04" })
        {
            var values = new Dictionary<string, string?>(Recorded("serviceArea", codes));
            Assert.True(values.Remove(missing), missing);
            Assert.Null(RecordedList.Read(values, "serviceArea"));
        }
        // As it was recorded before: a summary only.
        Assert.Null(RecordedList.Read(new Dictionary<string, string?> { ["change"] = "200 in total; added 400000 and 199 more" }, "serviceArea"));
    }

    [Fact]
    public void AnItemThatCouldNotBeReadBack_IsRefused()
    {
        foreach (var item in new[] { "", "a, b", new string('1', 501) }) Assert.Throws<ArgumentException>(() => RecordedList.Write([], "list", [item]));
    }
}
