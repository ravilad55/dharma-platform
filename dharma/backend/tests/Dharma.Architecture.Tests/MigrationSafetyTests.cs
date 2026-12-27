using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;

namespace Dharma.Architecture.Tests;

/// <summary>Only the dharma-migrate program applies migrations, and nothing chooses a database by itself.</summary>
public sealed partial class MigrationSafetyTests
{
    private static readonly string Source = Path.Combine(DependencyRulesTests.BackendRoot(), "src");

    [Fact]
    public void OnlyTheMigratorCanChangeASchema()
    {
        var callers = Files("*.cs").Where(file => SchemaChange().IsMatch(File.ReadAllText(file))).Select(file => Path.GetRelativePath(Source, file)).ToArray();
        callers.Should().OnlyContain(file => file.StartsWith($"Dharma.Migrator{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
        callers.Should().NotBeEmpty("otherwise this test looks for the wrong calls");
    }

    [Fact]
    public void OnlyTheMigratorCallsTheSeeders()
    {
        Files("*.cs").Where(file => SeederCall().IsMatch(File.ReadAllText(file))).Select(file => Path.GetRelativePath(Source, file))
            .Should().OnlyContain(file => file.StartsWith($"Dharma.Migrator{Path.DirectorySeparatorChar}", StringComparison.Ordinal)).And.NotBeEmpty();
    }

    [Fact]
    public void NothingReferencesOrStartsTheMigrator()
    {
        foreach (var project in Files("*.csproj").Where(file => !file.EndsWith("Dharma.Migrator.csproj", StringComparison.Ordinal)))
            DependencyRulesTests.References(project).Should().NotContain(reference => reference.Contains("Dharma.Migrator", StringComparison.OrdinalIgnoreCase), project);
        foreach (var file in Files("*.cs").Where(file => !file.Contains("Dharma.Migrator", StringComparison.Ordinal)))
            File.ReadAllText(file).Should().NotContain("Process.Start", $"{file} must not start another program");
    }

    [Theory]
    [InlineData("Dharma.Api")]
    [InlineData("Dharma.Admin.Api")]
    public void TheEfToolsCannotStartFromAnApi(string host)
    {
        // The tools refuse a startup project without this package. From an API they would read its connection string.
        XDocument.Load(Path.Combine(Source, host, $"{host}.csproj")).Descendants("PackageReference")
            .Select(package => (string?)package.Attribute("Include")).Should().NotContain("Microsoft.EntityFrameworkCore.Design");
    }

    [Fact]
    public void NoSourceFileContainsDatabaseCredentials()
    {
        foreach (var file in Files("*.cs"))
            Password().IsMatch(File.ReadAllText(file)).Should().BeFalse($"{file} must not contain a connection string with a password");
    }

    [Fact]
    public void MigrationsAreTheSameEveryTime()
    {
        // The SQL of a migration is reviewed and compared by its hash.
        foreach (var file in Files("*.cs").Where(file => file.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
            Unrepeatable().IsMatch(File.ReadAllText(file)).Should().BeFalse($"{file} must not use the clock or random values");
    }

    private static string[] Files(string pattern) =>
        [.. Directory.EnumerateFiles(Source, pattern, SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))];

    [GeneratedRegex(@"\bMigrate(Async)?\s*\(|\bEnsure(Created|Deleted)(Async)?\s*\(|\bIMigrator\b|\bIRelationalDatabaseCreator\b")]
    private static partial Regex SchemaChange();

    [GeneratedRegex(@"\.SeedDevelopment\w+Async\s*\(")]
    private static partial Regex SeederCall();

    [GeneratedRegex(@"""[^""\r\n]*\b(Password|Pwd)=[^;""{]+", RegexOptions.IgnoreCase)]
    private static partial Regex Password();

    [GeneratedRegex(@"\b(UtcNow|Now|Today|NewGuid|Random)\b")]
    private static partial Regex Unrepeatable();
}
