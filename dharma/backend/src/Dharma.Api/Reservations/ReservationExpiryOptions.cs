using Dharma.Order.Application;

namespace Dharma.Api.Reservations;

/// <summary>Settings of the expiry worker, section <c>ReservationExpiry</c> (doc 28-B §9). Checked when the host starts.</summary>
public sealed class ReservationExpiryOptions
{
    public const string Section = "ReservationExpiry";
    public const int MaxIntervalSeconds = 3600;
    public const int MaxPageSize = 1000;
    public const int MaxOrders = 10_000;

    /// <summary>If not configured: on, except in Development and Test.</summary>
    public bool Enabled { get; set; }

    /// <summary>The pause between two runs. Up to a tenth is added at random, so that several instances do not run in step.</summary>
    public int IntervalSeconds { get; set; } = 60;

    public int PageSize { get; set; } = 100;

    /// <summary>For each of the two queries of a run.</summary>
    public int MaxOrdersPerRun { get; set; } = 500;

    public TimeSpan Interval => TimeSpan.FromSeconds(IntervalSeconds);
    public ReservationExpiryLimits Limits => new(PageSize, MaxOrdersPerRun);

    public static bool IsEnabledByDefault(IHostEnvironment environment) => !environment.IsDevelopment() && !environment.IsEnvironment("Test");
}
