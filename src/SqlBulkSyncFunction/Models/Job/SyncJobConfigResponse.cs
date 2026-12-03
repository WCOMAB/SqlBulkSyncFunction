using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace SqlBulkSyncFunction.Models.Job;

/// <summary>
/// Response DTO for a single table entry in sync job config.
/// </summary>
/// <param name="Source">Source table name.</param>
/// <param name="Target">Target table name.</param>
/// <param name="DisableTargetIdentityInsert">Whether target identity insert is disabled for this table.</param>
/// <param name="DisableConstraintCheck">Whether constraint checking is disabled during merge operations for this table.</param>
/// <param name="DeleteInsteadOfTruncate">Whether DELETE is used instead of TRUNCATE when clearing target during seed.</param>
/// <param name="ReseedTargetIdentityAfterClear">Whether DBCC CHECKIDENT runs after clearing the target during seed.</param>
/// <param name="SourceQuery">Opt-in custom source query; omitted from JSON when not configured.</param>
/// <param name="SeedSourceQuery">Opt-in custom seed / full-load query; omitted from JSON when not configured.</param>
/// <param name="SourceQueryTriggers">Opt-in trigger tables; omitted from JSON when not configured.</param>
/// <param name="TargetCandidateQuery">Opt-in target candidate query; omitted from JSON when not configured.</param>
/// <param name="SourceQueryBlob">Blob-stored source query reference; omitted from JSON when not configured.</param>
/// <param name="SeedSourceQueryBlob">Blob-stored seed query reference; omitted from JSON when not configured.</param>
/// <param name="TargetCandidateQueryBlob">Blob-stored target candidate query reference; omitted from JSON when not configured.</param>
public record SyncJobConfigTableDto(
    [property: JsonPropertyName("source")] string Source,
    [property: JsonPropertyName("target")] string Target,
    [property: JsonPropertyName("disableTargetIdentityInsert")] bool DisableTargetIdentityInsert,
    [property: JsonPropertyName("disableConstraintCheck")] bool DisableConstraintCheck,
    [property: JsonPropertyName("deleteInsteadOfTruncate")] bool DeleteInsteadOfTruncate,
    [property: JsonPropertyName("reseedTargetIdentityAfterClear")] bool ReseedTargetIdentityAfterClear,
    [property: JsonPropertyName("sourceQuery"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string SourceQuery = null,
    [property: JsonPropertyName("seedSourceQuery"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string SeedSourceQuery = null,
    [property: JsonPropertyName("sourceQueryTriggers"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Dictionary<string, SyncJobConfigTableTriggerDto> SourceQueryTriggers = null,
    [property: JsonPropertyName("targetCandidateQuery"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string TargetCandidateQuery = null,
    [property: JsonPropertyName("sourceQueryBlob"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SyncJobConfigQueryBlobDto SourceQueryBlob = null,
    [property: JsonPropertyName("seedSourceQueryBlob"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SyncJobConfigQueryBlobDto SeedSourceQueryBlob = null,
    [property: JsonPropertyName("targetCandidateQueryBlob"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SyncJobConfigQueryBlobDto TargetCandidateQueryBlob = null
);

/// <summary>
/// Response DTO for a source query trigger table.
/// </summary>
/// <param name="Table">Resolved trigger source table; null when unresolved.</param>
/// <param name="Query">Mapping query reading <c>#TriggerChangeSet</c>.</param>
/// <param name="QueryBlob">Blob-stored mapping query reference; omitted from JSON when not configured.</param>
public record SyncJobConfigTableTriggerDto(
    [property: JsonPropertyName("table")] string Table,
    [property: JsonPropertyName("query")] string Query,
    [property: JsonPropertyName("queryBlob"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SyncJobConfigQueryBlobDto QueryBlob = null
);

/// <summary>
/// Response DTO for a blob-stored query reference (the blob content is not read by the config endpoint).
/// </summary>
/// <param name="Path">Blob name within the <c>syncjobconfig</c> container.</param>
/// <param name="Sha512">Configured SHA-512 hash of the blob's raw bytes.</param>
public record SyncJobConfigQueryBlobDto(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("sha512")] string Sha512
)
{
    /// <summary>Maps a blob reference; <c>null</c> stays <c>null</c>.</summary>
    public static SyncJobConfigQueryBlobDto From(SyncJobQueryBlob blob)
        => blob is null ? null : new(blob.Path, blob.Sha512);
}

/// <summary>
/// Response DTO for sync job config API.
/// </summary>
/// <param name="Id">Job identifier.</param>
/// <param name="Area">Job area.</param>
/// <param name="BatchSize">Optional batch size for sync operations.</param>
/// <param name="UseSnapshotIsolationSeed">Whether seed bulk copy uses Snapshot isolation on the source.</param>
/// <param name="UseApplicationIntentReadOnlySeed">Whether seed bulk copy reads source with ApplicationIntent=ReadOnly.</param>
/// <param name="FullSync">Interval full-sync config when opted in; null for change-tracking jobs.</param>
/// <param name="Manual">Whether the job is manual.</param>
/// <param name="Schedules">Schedule configuration.</param>
/// <param name="Tables">Table mappings (key -> table config).</param>
public record SyncJobConfigResponse(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("area")] string Area,
    [property: JsonPropertyName("batchSize")] int? BatchSize,
    [property: JsonPropertyName("useSnapshotIsolationSeed")] bool UseSnapshotIsolationSeed,
    [property: JsonPropertyName("useApplicationIntentReadOnlySeed")] bool UseApplicationIntentReadOnlySeed,
    [property: JsonPropertyName("fullSync")] SyncJobFullSyncConfigDto FullSync,
    [property: JsonPropertyName("manual")] bool? Manual,
    [property: JsonPropertyName("schedules")] Dictionary<string, bool> Schedules,
    [property: JsonPropertyName("tables")] Dictionary<string, SyncJobConfigTableDto> Tables
);

/// <summary>
/// Response DTO for job-level interval full-sync configuration.
/// </summary>
/// <param name="IntervalMilliseconds">Minimum milliseconds between syncs.</param>
/// <param name="UseSnapshotIsolation">Whether full-sync source reads use Snapshot isolation.</param>
/// <param name="UseApplicationIntentReadOnly">Whether full-sync source reads use ApplicationIntent=ReadOnly.</param>
public record SyncJobFullSyncConfigDto(
    [property: JsonPropertyName("intervalMilliseconds")] long IntervalMilliseconds,
    [property: JsonPropertyName("useSnapshotIsolation")] bool UseSnapshotIsolation,
    [property: JsonPropertyName("useApplicationIntentReadOnly")] bool UseApplicationIntentReadOnly
);
