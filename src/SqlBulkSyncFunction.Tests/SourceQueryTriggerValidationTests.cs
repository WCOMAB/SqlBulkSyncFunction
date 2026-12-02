using System;
using Microsoft.Data.SqlClient;
using SqlBulkSyncFunction.Helpers;
using SqlBulkSyncFunction.Models.Job;
using SqlBulkSyncFunction.Models.Schema;
using Xunit;

namespace SqlBulkSyncFunction.Tests;

public class SourceQueryTriggerValidationTests
{
    private const string Scope = "source.[Test] to target.[Test]";

    [Fact]
    public void PrimaryKeyColumnsPresentAreAccepted()
        => Assert.Equal(
            ["id", "Extra"],
            SchemaExtensions.EnsureContainsPrimaryKeyColumns(["id", "Extra"], [TestData.IdentityKeyColumns()[0]], Scope, "Trigger")
            );

    [Fact]
    public void MissingPrimaryKeyColumnThrows()
    {
        var ex = Assert.Throws<SourceQueryValidationException>(
            () => SchemaExtensions.EnsureContainsPrimaryKeyColumns(["A"], TestData.CompositeKeyColumns()[..2], Scope, "Trigger")
            );

        Assert.Contains("missing: B", ex.Message, StringComparison.Ordinal);
        Assert.Equal(Scope, ex.TableScope);
    }

    public static TheoryData<SyncJobTable, string> TablesRequiringSourceQuery => new()
    {
        {
            TestData.Table() with { SourceQueryTriggers = [new SyncJobTableSourceQueryTrigger("Category", "source.[Category]", "SELECT 1 AS [Id]")] },
            "SourceQueryTriggerTables"
        },
        {
            TestData.Table() with { TargetCandidateQuery = "SELECT [Id] FROM target.[Test]" },
            "SourceQueryTargetCandidateTables"
        }
    };

    [Theory]
    [MemberData(nameof(TablesRequiringSourceQuery))]
    public void TriggersAndCandidatesRequireSourceQuery(SyncJobTable table, string expected)
    {
        // Fails before any database call, so unopened connections are fine.
        using var conn = new SqlConnection();

        var ex = Assert.Throws<SourceQueryValidationException>(
            () => TableSchema.LoadSchema(conn, conn, table, 500, globalChangeTracking: true)
            );

        Assert.Contains(expected, ex.Message, StringComparison.Ordinal);
    }
}
