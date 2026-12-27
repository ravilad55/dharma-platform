namespace Dharma.Migrator;

/// <summary>Options in the form <c>--name value</c>. All of them are required; an unknown, repeated or empty one is refused.</summary>
internal sealed class CommandLine
{
    private readonly Dictionary<string, string> values = new(StringComparer.Ordinal);

    public CommandLine(IReadOnlyList<string> arguments, params string[] expected)
    {
        for (var index = 0; index < arguments.Count; index += 2)
        {
            // The argument is not repeated in the message: a connection string typed by mistake would be printed.
            var name = expected.FirstOrDefault(option => option == arguments[index])
                ?? throw new MigrationRefusedException($"Unknown option at position {index + 1}. Expected: {string.Join(", ", expected)}.");
            if (index + 1 >= arguments.Count || string.IsNullOrWhiteSpace(arguments[index + 1]) || arguments[index + 1].StartsWith("--", StringComparison.Ordinal))
                throw new MigrationRefusedException($"{name} has no value.");
            if (!values.TryAdd(name, arguments[index + 1]))
                throw new MigrationRefusedException($"{name} is given twice.");
        }

        var missing = expected.Where(option => !values.ContainsKey(option)).ToArray();
        if (missing.Length > 0)
            throw new MigrationRefusedException($"Missing: {string.Join(", ", missing)}.");
    }

    public string this[string name] => values[name];
}

/// <summary>A check failed before anything was changed. The message is safe to show.</summary>
public sealed class MigrationRefusedException(string message) : InvalidOperationException(message);
