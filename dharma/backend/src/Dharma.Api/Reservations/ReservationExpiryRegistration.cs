using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Dharma.Api.Reservations;

public static class ReservationExpiryRegistration
{
    public const string HealthCheckName = "reservation-expiry";

    /// <summary>
    /// The worker with its settings and health check, for the customer API only. Invalid settings stop the host from starting. The check belongs
    /// to <c>/health/ready</c>; <c>/health/live</c> runs no checks, because a restart would not help.
    /// </summary>
    public static IServiceCollection AddReservationExpiry(this IServiceCollection services)
    {
        services.AddOptions<ReservationExpiryOptions>()
            .Configure<IHostEnvironment>((options, environment) => options.Enabled = ReservationExpiryOptions.IsEnabledByDefault(environment))
            .BindConfiguration(ReservationExpiryOptions.Section)
            .Validate(options => options.IntervalSeconds is >= 1 and <= ReservationExpiryOptions.MaxIntervalSeconds,
                $"ReservationExpiry:IntervalSeconds must be from 1 to {ReservationExpiryOptions.MaxIntervalSeconds}.")
            .Validate(options => options.PageSize is >= 1 and <= ReservationExpiryOptions.MaxPageSize,
                $"ReservationExpiry:PageSize must be from 1 to {ReservationExpiryOptions.MaxPageSize}.")
            .Validate(options => options.MaxOrdersPerRun is >= 1 and <= ReservationExpiryOptions.MaxOrders,
                $"ReservationExpiry:MaxOrdersPerRun must be from 1 to {ReservationExpiryOptions.MaxOrders}.")
            .Validate<IConfiguration>((options, configuration) => !options.Enabled || !string.IsNullOrWhiteSpace(configuration.GetConnectionString("Default")),
                "ReservationExpiry:Enabled needs ConnectionStrings:Default.")
            .ValidateOnStart();
        services.AddSingleton<ReservationExpiryHealthState>();
        services.AddHostedService<ReservationExpiryWorker>();
        services.AddHealthChecks().AddCheck<ReservationExpiryHealthCheck>(HealthCheckName, HealthStatus.Degraded);
        return services;
    }
}
