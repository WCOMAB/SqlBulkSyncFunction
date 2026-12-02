namespace SqlBulkSyncFunction.Models.Job;

/// <summary>
/// Resolved trigger table for a custom source query table.
/// </summary>
/// <param name="Id">Trigger key in configuration.</param>
/// <param name="Source">Trigger source table name; <c>null</c> when it could not be resolved (fails validation).</param>
/// <param name="Query">Mapping query reading <c>#TriggerChangeSet</c>; <c>null</c> when blank (fails validation).</param>
public record SyncJobTableSourceQueryTrigger(
    string Id,
    string Source,
    string Query
    );
