using System.Text;
using Dharma.Identity.Application;

namespace Dharma.Admin.Api.Operations;

/// <summary>
/// One-off operator command that gives an existing administrator a username and password, or rotates
/// the password:
/// <code>
/// dotnet Dharma.Admin.Api.dll admin-credentials assign (--phone +919876543210 | --user-id &lt;guid&gt;) --username ops.admin [--password-stdin]
/// dotnet Dharma.Admin.Api.dll admin-credentials rotate --username ops.admin [--password-stdin]
/// </code>
/// The password is never a command-line argument (process lists and shell history would keep it).
/// It is typed twice at a hidden prompt, or, with <c>--password-stdin</c>, read as the first line of
/// standard input, for example piped from a secret manager. It is never printed. The command uses the
/// environment's normal configuration, runs <see cref="AdminCredentialService"/>, prints the outcome
/// and exits; the web server is never started. Exit codes: 0 done, 1 invalid input or busy, 2 refused.
/// </summary>
public sealed record AdminCredentialsCommand(string Action, string? Phone, Guid? UserId, string? Username, bool PasswordFromStdin)
{
    public const string Name = "admin-credentials";
    public const string Assign = "assign";
    public const string Rotate = "rotate";

    private const string Usage =
        "Usage: admin-credentials assign (--phone <E.164 phone> | --user-id <id>) --username <name> [--password-stdin]\n" +
        "       admin-credentials rotate --username <name> [--password-stdin]";

    /// <summary>Returns the command when <paramref name="args"/> starts with <c>admin-credentials</c>; otherwise null.</summary>
    public static AdminCredentialsCommand? TryParse(string[] args)
    {
        if (args.Length == 0 || !string.Equals(args[0], Name, StringComparison.Ordinal)) return null;
        if (args.Length < 2 || args[1] is not (Assign or Rotate)) throw new ArgumentException(Usage);

        string? phone = null, username = null;
        Guid? userId = null;
        var fromStdin = false;
        for (var i = 2; i < args.Length; i++)
        {
            var value = i + 1 < args.Length ? args[i + 1] : null;
            switch (args[i])
            {
                case "--phone": phone = value; i++; break;
                case "--user-id":
                    userId = Guid.TryParse(value, out var id) ? id : throw new ArgumentException($"'{value}' is not a user id. {Usage}");
                    i++;
                    break;
                case "--username": username = value; i++; break;
                case "--password-stdin": fromStdin = true; break;
                // Refused. No argument is echoed here: a mistyped one may hold the password.
                case var password when password.StartsWith("--password", StringComparison.Ordinal) || password == "-p":
                    throw new ArgumentException("Passwords are never accepted as arguments. Omit it to be prompted, or use --password-stdin.");
                default: throw new ArgumentException($"Unknown argument at position {i + 1}. {Usage}");
            }
        }

        if (args[1] == Rotate && (phone is not null || userId is not null))
            throw new ArgumentException($"'rotate' identifies the administrator by --username only. {Usage}");
        return new AdminCredentialsCommand(args[1], phone, userId, username, fromStdin);
    }

    public async Task<int> RunAsync(IServiceProvider services, IPasswordInput input, TextWriter output, CancellationToken cancellationToken = default)
    {
        var password = PasswordFromStdin ? input.ReadFirstLine() : input.ReadHiddenTwice();
        if (password is null)
        {
            await output.WriteLineAsync($"[{Name}] InvalidInput: no password was given, or the two entries did not match. Nothing was changed.");
            return 1;
        }

        await using var scope = services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<AdminCredentialService>();
        var result = Action == Assign
            ? await service.AssignAsync(Phone, UserId, Username, password, cancellationToken)
            : await service.RotatePasswordAsync(Username, password, cancellationToken);

        // Neither the password nor the phone number is echoed: command output usually ends up in deployment logs.
        await output.WriteLineAsync($"[{Name}] {result.Outcome}: {result.Message}" + (result.UserId is { } id ? $" User id: {id}." : string.Empty));
        return result.Outcome switch
        {
            AdminCredentialOutcome.Assigned or AdminCredentialOutcome.Rotated => 0,
            AdminCredentialOutcome.InvalidInput or AdminCredentialOutcome.Busy => 1,
            _ => 2
        };
    }
}

/// <summary>Where the credentials command reads the password from. Never from arguments or environment variables.</summary>
public interface IPasswordInput
{
    /// <summary>The first line of standard input, without its line break; null when empty.</summary>
    string? ReadFirstLine();

    /// <summary>Two hidden entries at the terminal; null when they differ, are empty, or there is no terminal.</summary>
    string? ReadHiddenTwice();
}

public sealed class ConsolePasswordInput(TextWriter prompt) : IPasswordInput
{
    public string? ReadFirstLine()
    {
        var line = Console.In.ReadLine();
        return string.IsNullOrEmpty(line) ? null : line;
    }

    public string? ReadHiddenTwice()
    {
        if (Console.IsInputRedirected)
        {
            prompt.WriteLine($"[{AdminCredentialsCommand.Name}] Standard input is not a terminal. Use --password-stdin to read the password from it.");
            return null;
        }

        var first = ReadHidden("New password: ");
        var second = ReadHidden("Repeat the password: ");
        return string.IsNullOrEmpty(first) || !string.Equals(first, second, StringComparison.Ordinal) ? null : first;
    }

    // Nothing is echoed, not even '*', so the length is not shown either.
    private string ReadHidden(string label)
    {
        prompt.Write(label);
        var value = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) break;
            if (key.Key == ConsoleKey.Backspace) { if (value.Length > 0) value.Length--; continue; }
            if (key.KeyChar != '\0') value.Append(key.KeyChar);
        }
        prompt.WriteLine();
        return value.ToString();
    }
}
