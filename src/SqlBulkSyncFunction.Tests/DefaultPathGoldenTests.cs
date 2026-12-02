using SqlBulkSyncFunction.Models.Schema;
using Xunit;

namespace SqlBulkSyncFunction.Tests;

/// <summary>
/// Guards the "existing configurations generate identical SQL" guarantee: every pre-built statement on
/// <see cref="TableSchema"/> for tables without <c>SourceQueryTables</c> must match the golden file, which was
/// generated from <c>main</c> before the source query feature was added.
/// </summary>
public class DefaultPathGoldenTests
{
    private static readonly string[] ExcludedProperties =
    [
        nameof(TableSchema.SourceQuery),
        nameof(TableSchema.SeedSourceQuery),
        .. GoldenSnapshot.OptInOnlyProperties
    ];

    [Fact]
    public void DefaultPathStatementsMatchGoldenFile()
        => GoldenSnapshot.Verify(
            GoldenSnapshot.Dump(flags => TestData.Table(flags.Item1, flags.Item2, flags.Item3, flags.Item4), ExcludedProperties),
            "DefaultPath"
            );
}
