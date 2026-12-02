using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using SqlBulkSyncFunction.Models.Schema;
using Xunit;

namespace SqlBulkSyncFunction.Tests;

/// <summary>
/// Guards the "existing configurations generate identical SQL" guarantee: every pre-built statement on
/// <see cref="TableSchema"/> for tables without <c>SourceQueryTables</c> must match the golden file, which was
/// generated from <c>main</c> before the source query feature was added.
/// </summary>
public partial class DefaultPathGoldenTests
{
    private static readonly string[] ExcludedProperties = [nameof(TableSchema.SourceQuery), nameof(TableSchema.SeedSourceQuery)];

    [Fact]
    public void DefaultPathStatementsMatchGoldenFile()
    {
        var actual = Normalize(BuildDefaultPathDump());
        var goldenPath = GetGoldenPath();

        if (!File.Exists(goldenPath))
        {
            File.WriteAllText(goldenPath, actual);
            Assert.Fail($"Golden file created at {goldenPath}; verify and re-run.");
        }

        var expected = Normalize(File.ReadAllText(goldenPath));
        Assert.Equal(expected, actual);
    }

    private static string BuildDefaultPathDump()
    {
        var columnSets = new[]
        {
            TestData.IdentityKeyColumns(),
            TestData.CompositeKeyColumns(),
            TestData.KeyOnlyColumns()
        };

        var statementProperties = typeof(TableSchema)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.PropertyType == typeof(string) && !ExcludedProperties.Contains(property.Name))
            .OrderBy(property => property.Name, StringComparer.Ordinal)
            .ToArray();

        var dump = new StringBuilder();

        foreach (var columns in columnSets)
        foreach (var version in new long[] { -1, 0, 42 })
        foreach (var snapshot in new[] { false, true })
        foreach (var flags in new[] { (false, false, false, false), (true, true, true, true) })
        foreach (var deleteInsteadOfTruncate in new[] { false, true })
        {
            var schema = TestData.Schema(
                TestData.Table(flags.Item1, flags.Item2, flags.Item3, flags.Item4),
                columns,
                version,
                snapshot,
                deleteInsteadOfTruncate
                );

            _ = dump.Append(FormattableString.Invariant($"===== cols={columns.Length} ver={version} snap={snapshot} flags={flags} del={deleteInsteadOfTruncate}")).Append('\n');

            foreach (var property in statementProperties)
            {
                _ = dump.Append("--- ").Append(property.Name).Append('\n');
                _ = dump.Append(Mask((string)property.GetValue(schema))).Append('\n');
            }
        }

        return dump.ToString();
    }

    private static string Mask(string statement)
        => statement is null
            ? "<null>"
            : StagingDateRegex().Replace(GuidRegex().Replace(statement, "<GUID>"), "_<DATE>_");

    /// <summary>
    /// Line endings in raw string literals follow the source file checkout (CRLF on Windows, LF on Linux), so compare normalized.
    /// </summary>
    private static string Normalize(string text)
        => text.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n');

    private static string GetGoldenPath([CallerFilePath] string sourceFilePath = "")
        => Path.Combine(Path.GetDirectoryName(sourceFilePath)!, "Snapshots", "DefaultPath.verified.txt");

    [GeneratedRegex("[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}")]
    private static partial Regex GuidRegex();

    [GeneratedRegex(@"_\d{8}_")]
    private static partial Regex StagingDateRegex();
}
