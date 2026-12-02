using System;
using SqlBulkSyncFunction.Helpers;
using SqlBulkSyncFunction.Models.Job;
using SqlBulkSyncFunction.Models.Schema;
using Xunit;

namespace SqlBulkSyncFunction.Tests;

public class SourceQueryTriggerStatementTests
{
    private const string Query = "SELECT t.[Id], t.[Description] FROM #ChangeSet AS cs INNER JOIN source.[Test] AS t ON t.[Id] = cs.[Id]";
    private const string MappingQuery = "SELECT t.[Id] FROM #TriggerChangeSet AS tc INNER JOIN source.[Test] AS t ON t.[CategoryId] = tc.[CategoryId]";
    private const string CandidateQuery = "SELECT [Id] FROM target.[Test] WHERE [Created] < '2020-01-01'";

    private static SourceQueryTrigger Trigger(string query = MappingQuery)
        => new(
            "Category",
            "source.[Category]",
            query,
            [TestData.Column("CategoryId", "nvarchar(20)", false, true, false, "Finnish_Swedish_CI_AS")]
            );

    private static SyncJobTable Table(bool trigger = true, string candidateQuery = null)
        => TestData.Table(sourceQuery: Query) with
        {
            SourceQueryTriggers = trigger ? [new SyncJobTableSourceQueryTrigger("Category", "source.[Category]", MappingQuery)] : null,
            TargetCandidateQuery = candidateQuery
        };

    private static TableSchema Schema(SyncJobTable table, long targetVersion, SourceQueryTrigger[] triggers)
        => new(
            table,
            TestData.IdentityKeyColumns(),
            TestData.Version(targetVersion + 1),
            TestData.Version(targetVersion),
            500,
            false,
            [],
            false,
            [TestData.IdentityKeyColumns()[0]],
            triggers
            );

    private static string Lf(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    [Fact]
    public void HeaderWithoutTriggersOrCandidatesIsUnchanged()
    {
        Column[] key = [TestData.IdentityKeyColumns()[0]];

        var expected = SqlStatementExtensions.GetChangeSetHeader("source.[Test]", key, ChangeSetMode.Changes, 42, false);

        Assert.Equal(expected, SqlStatementExtensions.GetChangeSetHeader("source.[Test]", key, ChangeSetMode.Changes, 42, false, [], false));
        Assert.Equal(expected, SqlStatementExtensions.GetChangeSetHeader("source.[Test]", key, ChangeSetMode.Changes, 42, false, null, false));
    }

    [Theory]
    [InlineData(ChangeSetMode.Empty)]
    [InlineData(ChangeSetMode.All)]
    public void TriggersAndCandidatesOnlyApplyToChangesMode(ChangeSetMode mode)
    {
        Column[] key = [TestData.IdentityKeyColumns()[0]];

        Assert.Equal(
            SqlStatementExtensions.GetChangeSetHeader("source.[Test]", key, mode, 42, false),
            SqlStatementExtensions.GetChangeSetHeader("source.[Test]", key, mode, 42, false, [Trigger()], true)
            );
    }

    /// <summary>Header with the trigger's sp_executesql literal unescaped, for readable assertions.</summary>
    private static string Unescaped(string header) => Lf(header).Replace("''", "'", StringComparison.Ordinal);

    [Fact]
    public void TriggersRunInOwnScopeWithEscapedQuotes()
    {
        var header = SqlStatementExtensions.GetChangeSetHeader(
            "source.[Test]",
            [TestData.IdentityKeyColumns()[0]],
            ChangeSetMode.Changes,
            42,
            false,
            [Trigger("SELECT t.[Id] FROM #TriggerChangeSet AS tc INNER JOIN source.[Test] AS t ON t.[Code] = N'x'"), Trigger() with { Id = "Second" }]
            );

        Assert.Contains("-- Trigger Category: source.[Category]\r\nEXEC sys.sp_executesql N'DROP TABLE IF EXISTS #TriggerChangeSet;", header, StringComparison.Ordinal);
        Assert.Contains("-- Trigger Second: source.[Category]\r\nEXEC sys.sp_executesql N'", header, StringComparison.Ordinal);
        Assert.Contains("t.[Code] = N''x''", header, StringComparison.Ordinal);
        Assert.Contains("N''T''", header, StringComparison.Ordinal);
        Assert.EndsWith("DROP TABLE #TriggerChangeSet;';", header, StringComparison.Ordinal);
    }

    [Fact]
    public void TriggerHeaderMapsChangedTriggerKeysOnlyWhenTriggerChanged()
    {
        var header = Unescaped(SqlStatementExtensions.GetChangeSetHeader(
            "source.[Test]",
            [TestData.IdentityKeyColumns()[0]],
            ChangeSetMode.Changes,
            42,
            false,
            [Trigger(MappingQuery + " ;  \r\n")]
            ));

        Assert.Contains("-- Trigger Category: source.[Category]", header, StringComparison.Ordinal);
        Assert.Contains("CREATE TABLE #TriggerChangeSet(", header, StringComparison.Ordinal);
        Assert.Contains("[CategoryId] nvarchar(20) COLLATE Finnish_Swedish_CI_AS NOT NULL", header, StringComparison.Ordinal);
        Assert.Contains("PRIMARY KEY CLUSTERED ([CategoryId])", header, StringComparison.Ordinal);
        Assert.Contains("FROM CHANGETABLE(CHANGES source.[Category], 42) AS ct;", header, StringComparison.Ordinal);
        Assert.Contains("IF @@ROWCOUNT > 0\nINSERT INTO #ChangeSet ([Id], [SYS_CHANGE_OPERATION])", header, StringComparison.Ordinal);
        Assert.Contains("SELECT  DISTINCT q.[Id]\n", header, StringComparison.Ordinal);
        Assert.Contains("SELECT  m.[Id],", header, StringComparison.Ordinal);
        Assert.Contains("N'T'", header, StringComparison.Ordinal);
        Assert.Contains(MappingQuery + "\n    ) AS q\n        ) AS m", header, StringComparison.Ordinal);
        Assert.Contains("m.[Id] IS NOT NULL", header, StringComparison.Ordinal);
        Assert.Contains("WHERE cs.[Id] = m.[Id]", header, StringComparison.Ordinal);
        Assert.EndsWith("DROP TABLE #TriggerChangeSet;';", header, StringComparison.Ordinal);

        // Own changes are inserted before trigger keys, so NOT EXISTS keeps the own operation.
        Assert.True(
            header.IndexOf("WHERE ct.SYS_CHANGE_OPERATION <> N'D';", StringComparison.Ordinal)
                < header.IndexOf("-- Trigger Category", StringComparison.Ordinal)
            );
    }

    [Fact]
    public void MappingSelectIsTheStatementEmbeddedAtRuntime()
    {
        var trigger = Trigger(MappingQuery + ";\r\n");
        Column[] key = [TestData.IdentityKeyColumns()[0]];

        var mapping = SqlStatementExtensions.GetTriggerMappingSelectStatement(trigger, key);

        Assert.Equal(
            "SELECT  DISTINCT q.[Id]\n    FROM (\n" + MappingQuery + "\n    ) AS q",
            Lf(mapping)
            );
        Assert.Contains(mapping, SqlStatementExtensions.GetTriggerChangeSetStatement(trigger, key, 42), StringComparison.Ordinal);
    }

    [Fact]
    public void TriggerHeaderSupportsCompositeKeys()
    {
        var header = Lf(SqlStatementExtensions.GetChangeSetHeader(
            "source.[Test]",
            TestData.CompositeKeyColumns()[..2],
            ChangeSetMode.Changes,
            0,
            false,
            [Trigger()]
            ));

        Assert.Contains("SELECT  DISTINCT q.[A], q.[B]\n", header, StringComparison.Ordinal);
        Assert.Contains("m.[A] IS NOT NULL AND m.[B] IS NOT NULL", header, StringComparison.Ordinal);
        Assert.Contains("WHERE cs.[A] = m.[A] AND cs.[B] = m.[B]", header, StringComparison.Ordinal);
    }

    [Fact]
    public void CandidateHeaderAddsTargetCandidatesAfterTriggers()
    {
        var header = Unescaped(SqlStatementExtensions.GetChangeSetHeader(
            "source.[Test]",
            [TestData.IdentityKeyColumns()[0]],
            ChangeSetMode.Changes,
            42,
            false,
            [Trigger()],
            includeTargetCandidates: true
            ));

        Assert.Contains("FROM #TargetCandidates AS tc", header, StringComparison.Ordinal);
        Assert.Contains("N'C'", header, StringComparison.Ordinal);
        Assert.Contains("WHERE cs.[Id] = tc.[Id]", header, StringComparison.Ordinal);
        Assert.True(header.IndexOf("N'T'", StringComparison.Ordinal) < header.IndexOf("N'C'", StringComparison.Ordinal));
    }

    [Fact]
    public void CreateTargetCandidatesIgnoresDuplicateKeys()
    {
        var statement = SqlStatementExtensions.GetCreateTargetCandidatesStatement(TestData.CompositeKeyColumns()[..2]);

        Assert.StartsWith("DROP TABLE IF EXISTS #TargetCandidates;", statement, StringComparison.Ordinal);
        Assert.Contains("[B] nvarchar(10) COLLATE Finnish_Swedish_CI_AS NOT NULL", statement, StringComparison.Ordinal);
        Assert.Contains("PRIMARY KEY CLUSTERED ([A], [B]) WITH (IGNORE_DUP_KEY = ON)", statement, StringComparison.Ordinal);
    }

    [Fact]
    public void ExtendedNewOrUpdatedKeepsChangeSetForDeletedSelect()
    {
        var schema = Schema(Table(), 42, [Trigger()]);

        Assert.True(schema.HasExtendedChangeSet);
        Assert.False(schema.UseTargetCandidates);
        Assert.Null(schema.CreateTargetCandidatesStatement);

        var newOrUpdated = schema.SourceNewOrUpdatedSelectStatement;
        Assert.Contains("-- Trigger Category", newOrUpdated, StringComparison.Ordinal);
        Assert.EndsWith(Query + "\r\n;", newOrUpdated, StringComparison.Ordinal);
        Assert.DoesNotContain("DROP TABLE IF EXISTS #ChangeSet;", newOrUpdated[newOrUpdated.IndexOf(Query, StringComparison.Ordinal)..], StringComparison.Ordinal);
    }

    [Fact]
    public void ExtendedDeletedSelectsAllChangeSetKeysAndOwnDeletesThenDropsTempTables()
    {
        var schema = Schema(Table(), 42, [Trigger()]);

        var deleted = Lf(schema.SourceDeletedSelectStatement);
        Assert.Contains("SELECT  cs.[Id] AS [Id]\n    FROM #ChangeSet AS cs\nUNION\nSELECT  ct.[Id] AS [Id]", deleted, StringComparison.Ordinal);
        Assert.Contains("FROM CHANGETABLE(CHANGES source.[Test], 42) AS ct", deleted, StringComparison.Ordinal);
        Assert.Contains("WHERE ct.SYS_CHANGE_OPERATION = N'D'", deleted, StringComparison.Ordinal);
        Assert.EndsWith(Lf(SqlStatementExtensions.ExtendedChangeSetFooter), deleted, StringComparison.Ordinal);
    }

    [Fact]
    public void ExtendedTablesKeepDeleteMergeAndSeedStatements()
    {
        var plain = TestData.Schema(TestData.Table(sourceQuery: Query), TestData.IdentityKeyColumns(), 42);
        var extended = Schema(Table(candidateQuery: CandidateQuery), 42, [Trigger()]);

        Assert.Equal(Mask(plain.DeleteStatement), Mask(extended.DeleteStatement));
        Assert.Equal(Mask(plain.MergeNewOrUpdateStatement), Mask(extended.MergeNewOrUpdateStatement));
        Assert.Equal(plain.SourceSelectAllStatement, extended.SourceSelectAllStatement);

        static string Mask(string statement) => statement.Replace(DateTime.UtcNow.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture), "<DATE>", StringComparison.Ordinal);
    }

    [Fact]
    public void TargetCandidatesOnlyUseExtendedChangeSet()
    {
        var schema = Schema(Table(trigger: false, candidateQuery: CandidateQuery), 42, null);

        Assert.True(schema.HasExtendedChangeSet);
        Assert.True(schema.UseTargetCandidates);
        Assert.Equal(CandidateQuery, schema.TargetCandidateQuery);
        Assert.Contains("PRIMARY KEY CLUSTERED ([Id]) WITH (IGNORE_DUP_KEY = ON)", schema.CreateTargetCandidatesStatement, StringComparison.Ordinal);
        Assert.Contains("FROM #TargetCandidates AS tc", schema.SourceNewOrUpdatedSelectStatement, StringComparison.Ordinal);
        Assert.DoesNotContain("#TriggerChangeSet", schema.SourceNewOrUpdatedSelectStatement, StringComparison.Ordinal);
    }

    [Fact]
    public void FirstSyncIgnoresTriggersAndCandidates()
    {
        var plain = TestData.Schema(TestData.Table(sourceQuery: Query), TestData.IdentityKeyColumns(), -1);
        var extended = Schema(Table(candidateQuery: CandidateQuery), -1, [Trigger()]);

        Assert.False(extended.HasExtendedChangeSet);
        Assert.False(extended.UseTargetCandidates);
        Assert.Equal(plain.SourceNewOrUpdatedSelectStatement, extended.SourceNewOrUpdatedSelectStatement);
        Assert.Equal(plain.SourceDeletedSelectStatement, extended.SourceDeletedSelectStatement);
    }

    [Fact]
    public void TablesWithoutSourceQueryIgnoreTriggersAndCandidates()
    {
        var table = TestData.Table() with
        {
            SourceQueryTriggers = [new SyncJobTableSourceQueryTrigger("Category", "source.[Category]", MappingQuery)],
            TargetCandidateQuery = CandidateQuery
        };

        var schema = Schema(table, 42, [Trigger()]);

        Assert.False(schema.HasExtendedChangeSet);
        Assert.Empty(schema.SourceQueryTriggers);
        Assert.Null(schema.TargetCandidateQuery);
    }
}
