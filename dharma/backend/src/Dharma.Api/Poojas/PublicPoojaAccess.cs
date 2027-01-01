using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;
using Dharma.Api.Hosting;
using Dharma.Pandit.Domain;
using Dharma.SharedKernel.Abstractions;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Dharma.Api.Poojas;

/// <summary>Whether customers can ask for free times. Needs the catalogue to be on as well.</summary>
public sealed record PanditAvailabilitySwitch(bool IsOn)
{
    public const string Setting = "PanditAvailability:Enabled";

    /// <summary>Only the word true turns it on, in every environment. Missing, empty or mistyped means off, and the host still starts.</summary>
    public static PanditAvailabilitySwitch From(IConfiguration configuration) => new(bool.TryParse(configuration[Setting], out var isOn) && isOn);
}

/// <summary>Settings below <c>PublicPoojas</c>. Each caller has these budgets, whichever instance answers.</summary>
public sealed record PublicPoojaLimits
{
    public const string Section = "PublicPoojas";

    public int CatalogueRequestsPerMinute { get; init; } = 120;
    public int AvailabilityRequestsPerMinute { get; init; } = 60;
    /// <summary>A request for 31 days costs as much as 31 requests for one day.</summary>
    public int AvailabilityDaysPerHour { get; init; } = 3000;
    /// <summary>Different ones. Asking again for the same one is free.</summary>
    public int PostalCodesPerHour { get; init; } = 30;
    /// <summary>New bookings and wishes for another time of one account, also refused ones. Without it, somebody could hold and release the time of Pandits without end.</summary>
    public int BookingRequestsPerHour { get; init; } = 30;
    /// <summary>Per instance, for everybody together: protects the database from many callers at once.</summary>
    public int ConcurrentAvailabilityRequests { get; init; } = 20;
    public int WaitingAvailabilityRequests { get; init; } = 40;
    /// <summary>Networks such as <c>10.0.0.0/16</c> whose <c>X-Forwarded-For</c> is believed. None: the address of the connection counts.</summary>
    public IReadOnlyList<string> TrustedProxies { get; init; } = [];

    /// <summary>A wrong number must not turn into no limit, so the host does not start with it.</summary>
    public static PublicPoojaLimits From(IConfiguration configuration)
    {
        var limits = configuration.GetSection(Section).Get<PublicPoojaLimits>() ?? new PublicPoojaLimits();
        if (limits.CatalogueRequestsPerMinute < 1 || limits.AvailabilityRequestsPerMinute < 1 || limits.PostalCodesPerHour < 1 || limits.BookingRequestsPerHour < 1 || limits.ConcurrentAvailabilityRequests < 1 || limits.WaitingAvailabilityRequests < 0)
            throw new InvalidOperationException($"The limits in {Section} must be at least 1, and WaitingAvailabilityRequests at least 0.");
        if (limits.AvailabilityDaysPerHour < PanditAvailability.MaxDaysPerRequest) throw new InvalidOperationException($"{Section}:AvailabilityDaysPerHour must be at least {PanditAvailability.MaxDaysPerRequest}, the longest request.");
        foreach (var network in limits.TrustedProxies) _ = ParseNetwork(network);
        return limits;
    }

    internal static Microsoft.AspNetCore.HttpOverrides.IPNetwork ParseNetwork(string text) =>
        System.Net.IPNetwork.TryParse(text, out var network) && network.PrefixLength > 0 ? new(network.BaseAddress, network.PrefixLength)
            : throw new InvalidOperationException($"{Section}:TrustedProxies needs networks such as 10.0.0.0/16. All addresses together are not a network to trust.");
}

/// <summary>Asked by every public endpoint of Poojas before it reads anything. There is no public answer without a counted request.</summary>
public sealed class PublicPoojaGuard(IRequestBudgets budgets, PublicPoojaLimits limits, ILogger<PublicPoojaGuard> logger)
{
    private const string Title = "Pooja request could not be completed";
    private const int RetryAfterFailureSeconds = 10;
    private static readonly Action<ILogger, Exception?> LogCannotCount = LoggerMessage.Define(LogLevel.Error, new EventId(3401, "PublicRequestsNotCounted"), "Public requests for Poojas are refused, because they cannot be counted.");

    public Task<IActionResult?> RefuseCatalogueAsync(ControllerBase controller) => RefuseAsync(controller, [new("catalogue", limits.CatalogueRequestsPerMinute, TimeSpan.FromMinutes(1))]);

    public Task<IActionResult?> RefuseAvailabilityAsync(ControllerBase controller, string postalCode, int days) => RefuseAsync(controller,
    [
        new("availability", limits.AvailabilityRequestsPerMinute, TimeSpan.FromMinutes(1)),
        new("days", limits.AvailabilityDaysPerHour, TimeSpan.FromHours(1), days),
        new("codes", limits.PostalCodesPerHour, TimeSpan.FromHours(1), DistinctValue: postalCode)
    ]);

    /// <summary>For signed-in customers only, so the account is counted and not the address.</summary>
    public Task<IActionResult?> RefuseBookingAsync(ControllerBase controller) => RefuseAsync(controller, [new("bookings", limits.BookingRequestsPerHour, TimeSpan.FromHours(1))]);

    /// <summary>Null if the request may go on.</summary>
    private async Task<IActionResult?> RefuseAsync(ControllerBase controller, IReadOnlyList<RequestBudget> wanted)
    {
        var http = controller.HttpContext;
        try
        {
            if (await budgets.SpendAsync(CallerOf(http), wanted, http.RequestAborted) is not { } wait) return null;
            return Refusal(controller, StatusCodes.Status429TooManyRequests, "too_many_requests", "Too many requests. Please try again later.", Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)));
        }
        catch (RequestBudgetsUnavailableException failure)
        {
            // Only the first one in each pause has a cause, so an outage does not fill the log.
            if (failure.InnerException is not null) LogCannotCount(logger, failure.InnerException);
            return Refusal(controller, StatusCodes.Status503ServiceUnavailable, "temporarily_unavailable", "This is not available at the moment. Please try again shortly.", RetryAfterFailureSeconds);
        }
    }

    private static ObjectResult Refusal(ControllerBase controller, int status, string code, string detail, int seconds)
    {
        controller.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        controller.Response.Headers.CacheControl = "no-store";
        return controller.Problem(code, status, Title, detail);
    }

    /// <summary>The account of a valid token, otherwise the address. Nothing else that a client says about itself counts.</summary>
    internal static string CallerOf(HttpContext http)
    {
        if (http.User.Identity?.IsAuthenticated == true && http.User.GetUserId() is var user && user != Guid.Empty) return $"user:{user:N}";
        if (http.Connection.RemoteIpAddress is not { } address) return "address:unknown";
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        // One connection to the internet usually has a whole /64 of IPv6.
        return address.AddressFamily == AddressFamily.InterNetworkV6 ? $"address:{new IPAddress([.. address.GetAddressBytes().Take(8), .. new byte[8]])}/64" : $"address:{address}";
    }
}

public static class PublicPoojaHttp
{
    public const string ConcurrencyPolicy = "pooja-availability";
    private const string PublicPath = "/api/v1/poojas";

    public static IServiceCollection AddPublicPoojas(this IServiceCollection services, IConfiguration configuration)
    {
        var limits = PublicPoojaLimits.From(configuration);
        services.AddSingleton(limits);
        services.AddSingleton(PanditAvailabilitySwitch.From(configuration));
        services.AddSingleton<PublicPoojaGuard>();
        // The limiter and its answer are those of the food catalogue; this only adds a policy.
        services.Configure<RateLimiterOptions>(options => options.AddConcurrencyLimiter(ConcurrencyPolicy, limiter =>
        {
            limiter.PermitLimit = limits.ConcurrentAvailabilityRequests;
            limiter.QueueLimit = limits.WaitingAvailabilityRequests;
            limiter.QueueProcessingOrder = QueueProcessingOrder.OldestFirst;
        }));
        return services;
    }

    /// <summary>Finds the address of the client behind trusted proxies, for the public Poojas only: the sign-in and everything else work as before.</summary>
    public static WebApplication UsePublicPoojas(this WebApplication app)
    {
        var limits = app.Services.GetRequiredService<PublicPoojaLimits>();
        if (limits.TrustedProxies.Count == 0) return app;
        // From the last address backwards, as long as each one is trusted. What a client wrote into the header itself stands before that.
        var options = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor, ForwardLimit = null };
        options.KnownNetworks.Clear();
        options.KnownProxies.Clear();
        foreach (var network in limits.TrustedProxies) options.KnownNetworks.Add(PublicPoojaLimits.ParseNetwork(network));
        app.UseWhen(context => context.Request.Path.StartsWithSegments(PublicPath), branch => branch.UseForwardedHeaders(options));
        return app;
    }
}
