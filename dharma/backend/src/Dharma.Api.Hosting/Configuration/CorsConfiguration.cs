namespace Dharma.Api.Hosting.Configuration;

/// <summary>
/// Browser origins allowed to call the API, from <c>Cors:AllowedOrigins</c> in the environment's
/// configuration (appsettings.{Environment}.json, environment variables such as
/// <c>Cors__AllowedOrigins__0</c>, or the deployment's secret/parameter store).
/// <list type="bullet">
/// <item>Every origin is listed explicitly. Wildcards are refused at startup.</item>
/// <item>Credentials (cookies) are not allowed: clients authenticate with bearer tokens.</item>
/// <item>Outside Development and Test, only https origins are accepted.</item>
/// <item>An empty list allows no cross-origin browser calls.</item>
/// </list>
/// </summary>
public static class CorsConfiguration
{
    public const string PolicyName = "ClientOrigins";
    public const string SectionKey = "Cors:AllowedOrigins";

    public static IServiceCollection AddDharmaCors(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        var origins = ReadAllowedOrigins(configuration, environment);
        return services.AddCors(options => options.AddPolicy(PolicyName, policy =>
            policy.WithOrigins([.. origins])
                  .AllowAnyHeader()
                  .AllowAnyMethod()
                  .WithExposedHeaders("X-Correlation-ID", "Retry-After")));
    }

    /// <summary>Reads, validates and normalizes the configured origins. Throws on any invalid entry.</summary>
    public static IReadOnlyList<string> ReadAllowedOrigins(IConfiguration configuration, IHostEnvironment environment)
    {
        var configured = configuration.GetSection(SectionKey).Get<string[]>() ?? [];
        var allowHttp = environment.IsDevelopment() || environment.IsEnvironment("Test");
        var origins = new List<string>();

        foreach (var raw in configured)
        {
            var value = raw?.Trim();
            if (string.IsNullOrEmpty(value)) continue;

            if (value.Contains('*', StringComparison.Ordinal))
                throw Invalid(value, "wildcards are not allowed");

            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
                || !string.IsNullOrEmpty(uri.UserInfo)
                || uri.AbsolutePath != "/"
                || !string.IsNullOrEmpty(uri.Query)
                || !string.IsNullOrEmpty(uri.Fragment))
                throw Invalid(value, "use scheme://host[:port] with no path, query or credentials");

            if (uri.Scheme == Uri.UriSchemeHttp && !allowHttp)
                throw Invalid(value, $"only https origins are allowed in the {environment.EnvironmentName} environment");

            var origin = uri.GetLeftPart(UriPartial.Authority);
            if (!origins.Contains(origin, StringComparer.OrdinalIgnoreCase)) origins.Add(origin);
        }

        return origins;
    }

    private static InvalidOperationException Invalid(string value, string reason) =>
        new($"Invalid {SectionKey} entry '{value}': {reason}.");
}
