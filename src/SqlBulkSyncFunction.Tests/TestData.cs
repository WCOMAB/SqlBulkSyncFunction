using System.Linq;
using SqlBulkSyncFunction.Models.Job;
using SqlBulkSyncFunction.Models.Schema;

namespace SqlBulkSyncFunction.Tests;

/// <summary>
/// Builders for <see cref="TableSchema"/> and related models without a database.
/// </summary>
internal static class TestData
{
    public static Column Column(string name, string type, bool isIdentity, bool isPrimary, bool isNullable, string collation = null)
        => new()
        {
            Name = name,
            QuoteName = $"[{name}]",
            Type = type,
            IsIdentity = isIdentity,
            IsPrimary = isPrimary,
            IsNullable = isNullable,
            Collation = collation
        };

    /// <summary>Identity bigint key, nullable collated text, NOT NULL datetime.</summary>
    public static Column[] IdentityKeyColumns() =>
    [
        Column("Id", "bigint", true, true, false),
        Column("Description", "nvarchar(256)", false, false, true, "SQL_Latin1_General_CP1_CI_AS"),
        Column("Created", "datetime", false, false, false)
    ];

    /// <summary>Composite key (int + collated nvarchar) and one nullable value column.</summary>
    public static Column[] CompositeKeyColumns() =>
    [
        Column("A", "int", false, true, false),
        Column("B", "nvarchar(10)", false, true, false, "Finnish_Swedish_CI_AS"),
        Column("C", "int", false, false, true)
    ];

    /// <summary>Key-only table (no updatable columns).</summary>
    public static Column[] KeyOnlyColumns() =>
    [
        Column("Id", "int", false, true, false)
    ];

    public static TableVersion Version(long currentVersion)
        => new()
        {
            TableName = "x",
            CurrentVersion = currentVersion,
            MinValidVersion = 0
        };

    public static SyncJobTable Table(
        bool disableTargetIdentityInsert = false,
        bool disableConstraintCheck = false,
        bool deleteInsteadOfTruncate = false,
        bool reseedTargetIdentityAfterClear = false,
        string sourceQuery = null,
        string seedSourceQuery = null
        )
        => new(
            "Test",
            "source.[Test]",
            "target.[Test]",
            disableTargetIdentityInsert,
            disableConstraintCheck,
            deleteInsteadOfTruncate,
            reseedTargetIdentityAfterClear,
            sourceQuery,
            seedSourceQuery
            );

    public static TableSchema Schema(
        SyncJobTable table,
        Column[] columns,
        long targetVersion,
        bool useSnapshotIsolationSeed = false,
        bool useDeleteInsteadOfTruncate = false,
        Column[] sourcePrimaryKeyColumns = null
        )
        => new(
            table,
            columns,
            Version(targetVersion + 1),
            Version(targetVersion),
            500,
            useSnapshotIsolationSeed,
            ["dbo.[Ref]"],
            useDeleteInsteadOfTruncate,
            sourcePrimaryKeyColumns ?? [.. columns.Where(column => column.IsPrimary)]
            );
}
