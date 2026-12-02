using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using SqlBulkSyncFunction.Models.Job;
using SqlBulkSyncFunction.Models.Schema;
using Xunit;

namespace SqlBulkSyncFunction.Tests;

/// <summary>
/// Dumps every pre-built string statement on <see cref="TableSchema"/> across a scenario matrix and compares it
/// with a verified snapshot (copied to the output directory by the test project).
/// </summary>
internal static partial class GoldenSnapshot
{
    /// <summary>
    /// String properties added by later opt-in features; always <c>null</c> unless those features are configured,
    /// so they are excluded to keep snapshots generated before them comparable.
    /// </summary>
    public static readonly string[] OptInOnlyProperties = ["TargetCandidateQuery", "CreateTargetCandidatesStatement"];

    public static string Dump(Func<(bool, bool, bool, bool), SyncJobTable> tableFactory, string[] excludedProperties)
    {
        var columnSets = new[]
        {
            TestData.IdentityKeyColumns(),
            TestData.CompositeKeyColumns(),
            TestData.KeyOnlyColumns()
        };

        var statementProperties = typeof(TableSchema)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.PropertyType == typeof(string) && !excludedProperties.Contains(property.Name))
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
                tableFactory(flags),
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

    /// <summary>
    /// Compares <paramref name="actual"/> with <c>Snapshots/{name}.verified.txt</c>; when missing, writes
    /// <c>{name}.received.txt</c> to the output directory and fails.
    /// </summary>
    public static void Verify(string actual, string name)
    {
        var normalized = Normalize(actual);
        var snapshotDirectory = Path.Combine(AppContext.BaseDirectory, "Snapshots");
        var verifiedPath = Path.Combine(snapshotDirectory, name + ".verified.txt");

        if (!File.Exists(verifiedPath))
        {
            _ = Directory.CreateDirectory(snapshotDirectory);
            var receivedPath = Path.Combine(snapshotDirectory, name + ".received.txt");
            File.WriteAllText(receivedPath, normalized);
            Assert.Fail($"Golden file not found at {verifiedPath}; received written to {receivedPath}.");
        }

        Assert.Equal(Normalize(File.ReadAllText(verifiedPath)), normalized);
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

    [GeneratedRegex("[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}")]
    private static partial Regex GuidRegex();

    [GeneratedRegex(@"_\d{8}_")]
    private static partial Regex StagingDateRegex();
}
