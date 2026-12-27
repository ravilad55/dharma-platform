using System.Security.Cryptography;
using System.Text;
using Dharma.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dharma.Migrator;

/// <summary>
/// The SQL between two migrations of this build: the file that a person reviews, byte for byte the same whenever and wherever this build
/// generates it. Line endings are always LF.
/// </summary>
public sealed class MigrationScript
{
    /// <summary>The starting point of a database without tables.</summary>
    public const string Empty = "empty";

    private readonly byte[] content;

    private MigrationScript(string[] before, string[] applied, byte[] content)
    {
        Before = before;
        Applied = applied;
        this.content = content;
    }

    /// <summary>The history that the database must have before, exactly.</summary>
    public IReadOnlyList<string> Before { get; }

    /// <summary>What the script adds to it.</summary>
    public IReadOnlyList<string> Applied { get; }

    public ReadOnlyMemory<byte> Content => content;

    public string Sha256 => Hash(content);

    public static MigrationScript Generate(string from, string to)
    {
        using var context = DharmaDbContextFactory.CreateOffline();
        var all = context.Database.GetMigrations().ToArray();
        var first = from == Empty ? 0 : Position(all, from, "--from") + 1;
        var last = Position(all, to, "--to");
        if (last < first)
            throw new MigrationRefusedException("--to must be later than --from. This command does not go back.");

        var sql = context.GetService<IMigrator>().GenerateScript(from == Empty ? Migration.InitialDatabase : from, to);
        var text = $"-- dharma-migrate script\n-- from: {from}\n-- to:   {to}\n\n{sql.ReplaceLineEndings("\n")}";
        return new MigrationScript(all[..first], all[first..(last + 1)], new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text));
    }

    /// <summary>Compares the reviewed file with its recorded hash, and with the SQL that this build would run.</summary>
    public void RequireReviewed(ReadOnlySpan<byte> file, string recordedSha256)
    {
        if (!string.Equals(Hash(file), recordedSha256, StringComparison.OrdinalIgnoreCase))
            throw new MigrationRefusedException("The script file does not have the hash in --script-sha256. It was changed after the review, or it is another file.");
        if (!file.SequenceEqual(content))
            throw new MigrationRefusedException("The script file is not the SQL that this build would run. Generate and review it again.");
    }

    private static int Position(string[] all, string id, string option)
    {
        var position = Array.IndexOf(all, id);
        return position >= 0 ? position : throw new MigrationRefusedException($"{option} is not a migration of this build. Give the full id.");
    }

    private static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}
