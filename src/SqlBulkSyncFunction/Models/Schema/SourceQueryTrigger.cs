namespace SqlBulkSyncFunction.Models.Schema;

/// <summary>
/// Validated trigger table for a custom source query table.
/// </summary>
/// <param name="Id">Trigger key in configuration.</param>
/// <param name="SourceTableName">Trigger source table name.</param>
/// <param name="Query">Mapping query reading <c>#TriggerChangeSet</c>.</param>
/// <param name="PrimaryKeyColumns">Trigger table primary key columns (used to build <c>#TriggerChangeSet</c>).</param>
public record SourceQueryTrigger(
    string Id,
    string SourceTableName,
    string Query,
    Column[] PrimaryKeyColumns
    );
