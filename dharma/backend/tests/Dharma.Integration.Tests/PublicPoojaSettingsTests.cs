using Dharma.Api.Poojas;
using Microsoft.Extensions.Configuration;

namespace Dharma.Integration.Tests;

/// <summary>What the settings of the public Poojas mean, without a host. A mistake never opens anything.</summary>
public sealed class PublicPoojaSettingsTests
{
    private static IConfiguration Settings(params (string Key, string? Value)[] values) => new ConfigurationBuilder().AddInMemoryCollection(values.Select(value => KeyValuePair.Create(value.Key, value.Value))).Build();

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("false", false)]
    [InlineData("on", false)]
    [InlineData("1", false)]
    [InlineData("true;", false)]
    [InlineData("true", true)]
    [InlineData("True", true)]
    public void OnlyTrueTurnsTheTimesOn(string? value, bool expected) => Assert.Equal(expected, PanditAvailabilitySwitch.From(Settings((PanditAvailabilitySwitch.Setting, value))).IsOn);

    /// <summary>The files that are delivered: on for Development, and not mentioned for any other environment.</summary>
    [Fact]
    public void TheDeliveredSettingsTurnItOnForDevelopmentOnly()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "Dharma.sln"))) folder = folder.Parent;
        var files = Directory.GetFiles(Path.Combine(folder!.FullName, "src", "Dharma.Api"), "appsettings*.json");
        Assert.Contains(files, file => file.EndsWith("appsettings.json", StringComparison.Ordinal));
        foreach (var file in files)
            Assert.Equal((Path.GetFileName(file), file.EndsWith(".Development.json", StringComparison.Ordinal)), (Path.GetFileName(file), PanditAvailabilitySwitch.From(new ConfigurationBuilder().AddJsonFile(file).Build()).IsOn));
    }

    [Fact]
    public void TheLimitsHaveDefaults()
    {
        var limits = PublicPoojaLimits.From(Settings());
        Assert.Equal(30, limits.BookingRequestsPerHour);
        Assert.Equal((120, 60, 3000, 30, 20, 40, 0), (limits.CatalogueRequestsPerMinute, limits.AvailabilityRequestsPerMinute, limits.AvailabilityDaysPerHour, limits.PostalCodesPerHour, limits.ConcurrentAvailabilityRequests, limits.WaitingAvailabilityRequests, limits.TrustedProxies.Count));
    }

    [Theory]
    [InlineData("CatalogueRequestsPerMinute", "0")]
    [InlineData("AvailabilityRequestsPerMinute", "-1")]
    [InlineData("AvailabilityDaysPerHour", "30")]
    [InlineData("BookingRequestsPerHour", "0")]
    [InlineData("PostalCodesPerHour", "0")]
    [InlineData("PostalCodesPerHour", "many")]
    [InlineData("ConcurrentAvailabilityRequests", "0")]
    [InlineData("WaitingAvailabilityRequests", "-1")]
    [InlineData("TrustedProxies:0", "0.0.0.0/0")]
    [InlineData("TrustedProxies:0", "::/0")]
    [InlineData("TrustedProxies:0", "proxy")]
    [InlineData("TrustedProxies:0", "10.0.0.1/8")]
    public void AWrongLimitStopsTheHost(string name, string value) => Assert.Throws<InvalidOperationException>(() => PublicPoojaLimits.From(Settings(($"{PublicPoojaLimits.Section}:{name}", value))));
}
