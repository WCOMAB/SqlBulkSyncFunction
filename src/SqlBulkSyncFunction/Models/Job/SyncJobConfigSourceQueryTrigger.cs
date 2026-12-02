namespace SqlBulkSyncFunction.Models.Job;

/// <summary>
/// Opt-in trigger table for a custom source query table: changes in <see cref="Table"/> re-evaluate the synced table rows
/// returned by <see cref="Query"/>.
/// </summary>
public record SyncJobConfigSourceQueryTrigger
{
    /// <summary>Optional trigger source table; defaults to the <c>Tables</c> entry with the same key as the trigger.</summary>
    public string Table { get; init; }

    /// <summary>Mapping query reading <c>#TriggerChangeSet</c>, returning the synced table's source primary key column names.</summary>
    public string Query { get; init; }
}
