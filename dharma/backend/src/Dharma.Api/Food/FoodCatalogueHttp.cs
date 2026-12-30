using System.Globalization;
using System.IO.Compression;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.ResponseCompression;

namespace Dharma.Api.Food;

/// <summary>
/// A limit on simultaneous requests and compressed answers, for the public food catalogue only. Every other endpoint works as before.
/// <para>There is no limit per address: until the trusted proxy is configured, all customers could look like one address, or a caller could invent one.</para>
/// </summary>
public static class FoodCatalogueHttp
{
    public const string LimitPolicy = "food-catalogue";
    /// <summary>The only answers that are compressed. Cart, checkout and orders are private to a customer, and so is whatever comes later unless it is named here.</summary>
    public const string PublicPath = "/api/v1/food/outlets";

    public static IServiceCollection AddFoodCatalogueHttp(this IServiceCollection services, IConfiguration configuration)
    {
        var requests = configuration.GetValue("FoodCatalogue:ConcurrentRequests", 100);
        var waiting = configuration.GetValue("FoodCatalogue:WaitingRequests", 200);
        if (requests < 1 || waiting < 0) throw new InvalidOperationException("FoodCatalogue:ConcurrentRequests must be at least 1 and FoodCatalogue:WaitingRequests at least 0.");

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddConcurrencyLimiter(LimitPolicy, limiter =>
            {
                limiter.PermitLimit = requests;
                limiter.QueueLimit = waiting;
                limiter.QueueProcessingOrder = QueueProcessingOrder.OldestFirst;
            });
            options.OnRejected = async (context, cancellationToken) =>
            {
                var http = context.HttpContext;
                http.Response.Headers.RetryAfter = 1.ToString(CultureInfo.InvariantCulture);
                http.Response.Headers.CacheControl = "no-store";
                await Results.Problem(new ProblemDetails
                {
                    Status = StatusCodes.Status429TooManyRequests, Title = "Too many requests", Detail = "Please try again shortly.", Type = "https://api.dharma.local/problems/too_many_requests",
                    Instance = http.Request.Path, Extensions = { ["code"] = "too_many_requests", ["traceId"] = http.TraceIdentifier }
                }).ExecuteAsync(http);
            };
        });
        services.AddResponseCompression(options =>
        {
            // Safe over HTTPS here: the answers are public and contain no secret that their length could give away.
            options.EnableForHttps = true;
            options.MimeTypes = ["application/json", "application/problem+json"];
        });
        services.Configure<BrotliCompressionProviderOptions>(options => options.Level = CompressionLevel.Fastest);
        services.Configure<GzipCompressionProviderOptions>(options => options.Level = CompressionLevel.Fastest);
        return services;
    }

    /// <summary>After the shared pipeline, so that a refused request still has its correlation id and CORS headers.</summary>
    public static WebApplication UseFoodCatalogueHttp(this WebApplication app)
    {
        app.UseWhen(context => context.Request.Path.StartsWithSegments(PublicPath), branch => branch.UseResponseCompression());
        app.UseRateLimiter();
        return app;
    }
}
