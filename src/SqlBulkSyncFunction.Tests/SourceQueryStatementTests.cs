using System;
using SqlBulkSyncFunction.Helpers;
using SqlBulkSyncFunction.Models.Schema;
using Xunit;

namespace SqlBulkSyncFunction.Tests;

public class SourceQueryStatementTests
{
    private const string Query = "SELECT t.[Id], t.[Description] FROM #ChangeSet AS cs INNER JOIN source.[Test] AS t ON t.[Id] = cs.[Id] WHERE t.[IsDeleted] = 0";
    private const string SeedQuery = "SELECT [Id], [Description] FROM source.[Test] WHERE [IsDeleted] = 0";

    [Fact]
    public void ChangeSetHeaderEmptyCreatesTableWithoutInsert()
    {
        var header = SqlStatementExtensions.GetChangeSetHeader("source.[Test]", [TestData.IdentityKeyColumns()[0]], ChangeSetMode.Empty, -1, false);

        Assert.StartsWith("DROP TABLE IF EXISTS #ChangeSet;", header, StringComparison.Ordinal);
        Assert.Contains("CREATE TABLE #ChangeSet(", header, StringComparison.Ordinal);
        Assert.Contains("[SYS_CHANGE_OPERATION] nchar(1) NOT NULL", header, StringComparison.Ordinal);
        Assert.Contains("PRIMARY KEY CLUSTERED ([Id])", header, StringComparison.Ordinal);
        Assert.DoesNotContain("INSERT", header, StringComparison.Ordinal);
    }

    [Fact]
    public void ChangeSetHeaderChangesReadsNonDeletedChangesFromVersion()
    {
        var header = SqlStatementExtensions.GetChangeSetHeader("source.[Test]", [TestData.IdentityKeyColumns()[0]], ChangeSetMode.Changes, 42, false);

        Assert.Contains("INSERT INTO #ChangeSet ([Id], [SYS_CHANGE_OPERATION])", header, StringComparison.Ordinal);
        Assert.Contains("FROM CHANGETABLE(CHANGES source.[Test], 42) AS ct", header, StringComparison.Ordinal);
        Assert.Contains("WHERE ct.SYS_CHANGE_OPERATION <> N'D';", header, StringComparison.Ordinal);
        Assert.Contains("ct.SYS_CHANGE_OPERATION", header, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void ChangeSetHeaderAllReadsAllKeysHonoringSnapshot(bool useSnapshotIsolation, bool expectNoLock)
    {
        var header = SqlStatementExtensions.GetChangeSetHeader("source.[Test]", [TestData.IdentityKeyColumns()[0]], ChangeSetMode.All, -1, useSnapshotIsolation);

        Assert.Contains("N'I'", header, StringComparison.Ordinal);
        Assert.DoesNotContain("CHANGETABLE", header, StringComparison.Ordinal);
        Assert.Equal(expectNoLock, header.Contains("FROM source.[Test] WITH(NOLOCK);", StringComparison.Ordinal));
        Assert.Equal(!expectNoLock, header.Contains("FROM source.[Test];", StringComparison.Ordinal));
    }

    [Fact]
    public void ChangeSetHeaderCompositeKeyKeepsTypesAndCollation()
    {
        var header = SqlStatementExtensions.GetChangeSetHeader("source.[Test]", TestData.CompositeKeyColumns()[..2], ChangeSetMode.Changes, 0, false);

        Assert.Contains("[A] int  NOT NULL", header, StringComparison.Ordinal);
        Assert.Contains("[B] nvarchar(10) COLLATE Finnish_Swedish_CI_AS NOT NULL", header, StringComparison.Ordinal);
        Assert.Contains("PRIMARY KEY CLUSTERED ([A], [B])", header, StringComparison.Ordinal);
        Assert.Contains("SELECT  ct.[A], ct.[B],", header, StringComparison.Ordinal);
    }

    [Fact]
    public void ChangeSetHeaderWithoutPrimaryKeyThrows()
        => Assert.Throws<InvalidOperationException>(
            () => SqlStatementExtensions.GetChangeSetHeader("source.[Test]", [], ChangeSetMode.All, -1, false)
            );

    [Fact]
    public void WrapSourceQueryOrdersHeaderQueryFooterAndTerminatesHeader()
    {
        const string header = "HEADER;";
        const string cteQuery = "WITH x AS (SELECT 1 AS [Id]) SELECT [Id] FROM x";

        var wrapped = SqlStatementExtensions.WrapSourceQuery(header, cteQuery);

        var headerIndex = wrapped.IndexOf(header, StringComparison.Ordinal);
        var queryIndex = wrapped.IndexOf(cteQuery, StringComparison.Ordinal);
        var footerIndex = wrapped.IndexOf(SqlStatementExtensions.ChangeSetFooter, StringComparison.Ordinal);

        Assert.Equal(0, headerIndex);
        Assert.True(headerIndex < queryIndex && queryIndex < footerIndex);
        // Statement before a leading WITH must be terminated, and the query is terminated before the footer.
        Assert.EndsWith(";", wrapped[..queryIndex].TrimEnd(), StringComparison.Ordinal);
        Assert.StartsWith(";", wrapped[(queryIndex + cteQuery.Length)..].TrimStart(), StringComparison.Ordinal);
        Assert.EndsWith(SqlStatementExtensions.ChangeSetFooter, wrapped, StringComparison.Ordinal);
    }

    [Fact]
    public void IncrementalSchemaUsesChangeSetQueryAndAllChangedKeysForDeletes()
    {
        var schema = TestData.Schema(TestData.Table(sourceQuery: Query), TestData.IdentityKeyColumns(), 42);

        Assert.True(schema.HasSourceQuery);
        Assert.Contains("FROM CHANGETABLE(CHANGES source.[Test], 42) AS ct", schema.SourceNewOrUpdatedSelectStatement, StringComparison.Ordinal);
        Assert.Contains(Query, schema.SourceNewOrUpdatedSelectStatement, StringComparison.Ordinal);

        // Every changed key (all operations), so rows filtered out by the query are deleted too.
        Assert.Contains("FROM CHANGETABLE(CHANGES source.[Test], 42) AS ct", schema.SourceDeletedSelectStatement, StringComparison.Ordinal);
        Assert.DoesNotContain("SYS_CHANGE_OPERATION", schema.SourceDeletedSelectStatement, StringComparison.Ordinal);
        Assert.Contains("ct.[Id] AS [Id]", schema.SourceDeletedSelectStatement, StringComparison.Ordinal);
    }

    [Fact]
    public void DeleteStatementSkipsKeysPresentInNewOrUpdated()
    {
        var schema = TestData.Schema(TestData.Table(sourceQuery: Query), TestData.IdentityKeyColumns(), 42);

        Assert.Contains($"FROM {schema.SyncDeletedTableName} source", schema.DeleteStatement, StringComparison.Ordinal);
        Assert.Contains("INNER JOIN target.[Test] target ON    target.[Id] = source.[Id]", schema.DeleteStatement, StringComparison.Ordinal);
        Assert.Contains("WHERE NOT EXISTS (", schema.DeleteStatement, StringComparison.Ordinal);
        Assert.Contains($"FROM {schema.SyncNewOrUpdatedTableName} newOrUpdated", schema.DeleteStatement, StringComparison.Ordinal);
        Assert.Contains("newOrUpdated.[Id] = source.[Id]", schema.DeleteStatement, StringComparison.Ordinal);
        Assert.Contains("SELECT @@ROWCOUNT AS [RowCount]", schema.DeleteStatement, StringComparison.Ordinal);
    }

    [Fact]
    public void FirstSyncUsesAllKeysChangeSetAndEmptyDeletes()
    {
        var schema = TestData.Schema(TestData.Table(sourceQuery: Query), TestData.IdentityKeyColumns(), -1);

        Assert.Equal(schema.SourceSelectAllStatement, schema.SourceNewOrUpdatedSelectStatement);
        Assert.Contains("FROM source.[Test] WITH(NOLOCK);", schema.SourceSelectAllStatement, StringComparison.Ordinal);
        Assert.Contains(Query, schema.SourceSelectAllStatement, StringComparison.Ordinal);
        Assert.Contains("SELECT  TOP 0 [Id]", schema.SourceDeletedSelectStatement, StringComparison.Ordinal);
    }

    [Fact]
    public void SeedSourceQueryIsUsedAsIsForSelectAll()
    {
        var schema = TestData.Schema(TestData.Table(sourceQuery: Query, seedSourceQuery: SeedQuery), TestData.IdentityKeyColumns(), 42);

        Assert.Equal(SeedQuery, schema.SourceSelectAllStatement);
        Assert.Contains(Query, schema.SourceNewOrUpdatedSelectStatement, StringComparison.Ordinal);
    }

    [Fact]
    public void SeedSourceQueryIsUsedForFirstSync()
    {
        var schema = TestData.Schema(TestData.Table(sourceQuery: Query, seedSourceQuery: SeedQuery), TestData.IdentityKeyColumns(), -1);

        Assert.Equal(SeedQuery, schema.SourceNewOrUpdatedSelectStatement);
        Assert.DoesNotContain("#ChangeSet", schema.SourceSelectAllStatement, StringComparison.Ordinal);
    }

    [Fact]
    public void SnapshotSeedOmitsNoLockInChangeSetHeader()
    {
        var schema = TestData.Schema(TestData.Table(sourceQuery: Query), TestData.IdentityKeyColumns(), 42, useSnapshotIsolationSeed: true);

        Assert.DoesNotContain("NOLOCK", schema.SourceSelectAllStatement, StringComparison.Ordinal);
    }

    [Fact]
    public void DefaultTableHasNoSourceQuery()
    {
        var schema = TestData.Schema(TestData.Table(), TestData.IdentityKeyColumns(), 42);

        Assert.False(schema.HasSourceQuery);
        Assert.Null(schema.SourceQuery);
        Assert.Null(schema.SeedSourceQuery);
        Assert.DoesNotContain("#ChangeSet", schema.SourceNewOrUpdatedSelectStatement, StringComparison.Ordinal);
    }
}
