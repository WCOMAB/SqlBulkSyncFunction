using Xunit;

namespace SqlBulkSyncFunction.Tests;

/// <summary>
/// Guards plain <c>SourceQueryTables</c> tables (no triggers / target candidates): every pre-built statement must match
/// the golden files, which were generated from <c>main</c> before triggers and target candidates were added.
/// </summary>
public class SourceQueryPathGoldenTests
{
    private const string Query = "SELECT t.[Id], t.[A], t.[B] FROM #ChangeSet AS cs INNER JOIN source.[Test] AS t ON t.[Id] = cs.[Id]";
    private const string SeedQuery = "SELECT t.[Id], t.[A], t.[B] FROM source.[Test] AS t";

    [Fact]
    public void SourceQueryStatementsMatchGoldenFile()
        => GoldenSnapshot.Verify(
            GoldenSnapshot.Dump(
                flags => TestData.Table(flags.Item1, flags.Item2, flags.Item3, flags.Item4, sourceQuery: Query),
                GoldenSnapshot.OptInOnlyProperties
                ),
            "SourceQueryPath"
            );

    [Fact]
    public void SeedSourceQueryStatementsMatchGoldenFile()
        => GoldenSnapshot.Verify(
            GoldenSnapshot.Dump(
                flags => TestData.Table(flags.Item1, flags.Item2, flags.Item3, flags.Item4, sourceQuery: Query, seedSourceQuery: SeedQuery),
                GoldenSnapshot.OptInOnlyProperties
                ),
            "SeedSourceQueryPath"
            );
}
