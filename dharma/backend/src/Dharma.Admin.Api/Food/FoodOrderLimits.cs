using System.Globalization;
using System.Threading.RateLimiting;
using Dharma.Api.Hosting;
using Microsoft.AspNetCore.RateLimiting;

namespace Dharma.Admin.Api.Food;

/// <summary>
/// A limit for each signed-in user on the endpoints of food orders, which the portal asks again and again. It counts users and not addresses, so it needs no trusted proxy. Each server counts on its own.
/// </summary>
public static class FoodOrderLimits
{
    public const string Policy = "food-orders";
    private const int DefaultPerMinute = 300;

    public static IServiceCollection AddFoodOrderLimits(this IServiceCollection services, IConfiguration configuration)
    {
        var perMinute = configuration.GetValue("FoodOrders:RequestsPerMinute", DefaultPerMinute);
        if (perMinute < 1) throw new InvalidOperationException("FoodOrders:RequestsPerMinute must be at least 1.");
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(Policy, http => RateLimitPartition.GetSlidingWindowLimiter(http.User.GetUserId(),
                _ => new SlidingWindowRateLimiterOptions { PermitLimit = perMinute, Window = TimeSpan.FromMinutes(1), SegmentsPerWindow = 6, QueueLimit = 0 }));
            options.OnRejected = async (context, cancellationToken) =>
            {
                var http = context.HttpContext;
                http.Response.Headers.RetryAfter = 10.ToString(CultureInfo.InvariantCulture);
                http.Response.Headers.CacheControl = "no-store";
                await Results.Problem(new Microsoft.AspNetCore.Mvc.ProblemDetails
                {
                    Status = StatusCodes.Status429TooManyRequests, Title = "Too many requests", Detail = "Please wait a moment and try again.", Type = "https://api.dharma.local/problems/too_many_requests",
                    Instance = http.Request.Path, Extensions = { ["code"] = "too_many_requests", ["traceId"] = http.TraceIdentifier }
                }).ExecuteAsync(http);
            };
        });
        return services;
    }
}
