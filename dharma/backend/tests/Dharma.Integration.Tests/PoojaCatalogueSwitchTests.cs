using Dharma.Infrastructure;
using Dharma.Pandit.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting.Internal;

namespace Dharma.Integration.Tests;

/// <summary>Customers get the Pooja catalogue only where nobody is a real customer, unless somebody turns it on.</summary>
public sealed class PoojaCatalogueSwitchTests
{
    [Theory]
    [InlineData("Development", null, true)]
    [InlineData("Test", null, true)]
    [InlineData("Staging", null, false)]
    [InlineData("Production", null, false)]
    [InlineData("Production", "true", true)]
    [InlineData("Development", "false", false)]
    public async Task TheCatalogueIsOff_OutsideDevelopmentAndTest_UnlessConfigured(string environment, string? configured, bool expected)
    {
        // Neither server exists: the switch is read without them.
        var settings = new Dictionary<string, string?> { ["ConnectionStrings:Default"] = "Server=unused.invalid;Database=unused;User=unused;Password=unused;", ["Redis:ConnectionString"] = "unused.invalid:6379" };
        if (configured is not null) settings["PoojaCatalogue:Enabled"] = configured;
        var services = new ServiceCollection();
        services.AddDharmaInfrastructure(new ConfigurationBuilder().AddInMemoryCollection(settings).Build(), new HostingEnvironment { EnvironmentName = environment });
        await using var provider = services.BuildServiceProvider();
        Assert.Equal(expected, provider.GetRequiredService<PoojaCatalogueSwitch>().IsOn);
    }
}
