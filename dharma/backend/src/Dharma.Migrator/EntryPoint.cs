using System.Reflection;

namespace Dharma.Migrator;

internal static class EntryPoint
{
    private static async Task<int> Main(string[] args)
    {
        // The EF tools load this assembly and run its entry point while they look for a host. That must not start a command.
        if (Assembly.GetEntryAssembly() != typeof(EntryPoint).Assembly) return MigrationCommand.Refused;
        return await new MigrationCommand(Console.Out, Console.Error, Environment.GetEnvironmentVariable).RunAsync(args);
    }
}
