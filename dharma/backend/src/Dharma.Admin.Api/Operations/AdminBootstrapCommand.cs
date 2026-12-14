using Dharma.Identity.Application;

namespace Dharma.Admin.Api.Operations;

/// <summary>
/// One-off operator command that creates the first platform administrator:
/// <code>
/// dotnet Dharma.Admin.Api.dll bootstrap-admin --phone +919876543210 [--name "Ops Admin"]
/// </code>
/// The phone can come from <c>DHARMA_BOOTSTRAP_ADMIN_PHONE</c> instead of <c>--phone</c>, which
/// suits a one-off ECS task. The command uses the environment's normal configuration (database,
/// Redis, secrets), runs <see cref="AdminBootstrapService"/>, prints the outcome and exits; the web
/// server is never started. Exit codes: 0 created or already done, 1 invalid input or busy,
/// 2 refused.
/// </summary>
public sealed record AdminBootstrapCommand(string? Phone, string? DisplayName)
{
    public const string Name = "bootstrap-admin";
    public const string PhoneEnvironmentVariable = "DHARMA_BOOTSTRAP_ADMIN_PHONE";

    /// <summary>Returns the command when <paramref name="args"/> starts with <c>bootstrap-admin</c>; otherwise null.</summary>
    public static AdminBootstrapCommand? TryParse(string[] args)
    {
        if (args.Length == 0 || !string.Equals(args[0], Name, StringComparison.Ordinal)) return null;

        string? phone = null;
        string? name = null;
        for (var i = 1; i < args.Length; i++)
        {
            var value = i + 1 < args.Length ? args[i + 1] : null;
            switch (args[i])
            {
                case "--phone": phone = value; i++; break;
                case "--name": name = value; i++; break;
                default: throw new ArgumentException($"Unknown argument '{args[i]}'. Usage: {Name} --phone <E.164 phone> [--name <display name>]");
            }
        }

        return new AdminBootstrapCommand(phone ?? Environment.GetEnvironmentVariable(PhoneEnvironmentVariable), name);
    }

    public async Task<int> RunAsync(IServiceProvider services, TextWriter output, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var bootstrap = scope.ServiceProvider.GetRequiredService<AdminBootstrapService>();
        var result = await bootstrap.BootstrapAsync(Phone, DisplayName, cancellationToken);

        // The phone number is not echoed: command output usually ends up in deployment logs.
        await output.WriteLineAsync($"[{Name}] {result.Outcome}: {result.Message}" + (result.UserId is { } id ? $" User id: {id}." : string.Empty));
        return result.Outcome switch
        {
            AdminBootstrapOutcome.Created or AdminBootstrapOutcome.AlreadyBootstrapped => 0,
            AdminBootstrapOutcome.InvalidInput or AdminBootstrapOutcome.Busy => 1,
            _ => 2
        };
    }
}
