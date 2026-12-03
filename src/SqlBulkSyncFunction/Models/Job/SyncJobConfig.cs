using System.Collections.Generic;

namespace SqlBulkSyncFunction.Models.Job;

public record SyncJobConfig
{
    public SyncJobConfigDataSource Source { get; init; }
    public SyncJobConfigDataSource Target { get; init; }
    public Dictionary<string, string> Tables { get; init; } = [];
    public Dictionary<string, string> TargetTables { get; init; } = [];
    public Dictionary<string, bool> DisableTargetIdentityInsertTables { get; init; } = [];
    public Dictionary<string, bool> DisableConstraintCheckTables { get; init; } = [];
    public Dictionary<string, bool> DeleteInsteadOfTruncateTables { get; init; } = [];
    public Dictionary<string, bool> ReseedTargetIdentityAfterClearTables { get; init; } = [];
    /// <summary>Optional, per table. Custom source query reading from <c>#ChangeSet</c>; output column names map to target columns.</summary>
    public Dictionary<string, string> SourceQueryTables { get; init; } = [];
    /// <summary>Optional, per table. Custom seed / full-load source query (no <c>#ChangeSet</c>); requires <see cref="SourceQueryTables"/>.</summary>
    public Dictionary<string, string> SeedSourceQueryTables { get; init; } = [];
    /// <summary>Optional, per table and trigger key. Tables whose changes re-evaluate rows of a <see cref="SourceQueryTables"/> table; requires <see cref="SourceQueryTables"/>.</summary>
    public Dictionary<string, Dictionary<string, SyncJobConfigSourceQueryTrigger>> SourceQueryTriggerTables { get; init; } = [];
    /// <summary>Optional, per table. Query run on the target returning keys to re-evaluate at the source each incremental sync; requires <see cref="SourceQueryTables"/>.</summary>
    public Dictionary<string, string> SourceQueryTargetCandidateTables { get; init; } = [];
    /// <summary>Optional, per table. Blob-stored alternative to <see cref="SourceQueryTables"/> (path + SHA-512).</summary>
    public Dictionary<string, SyncJobConfigQueryBlob> SourceQueryBlobTables { get; init; } = [];
    /// <summary>Optional, per table. Blob-stored alternative to <see cref="SeedSourceQueryTables"/> (path + SHA-512).</summary>
    public Dictionary<string, SyncJobConfigQueryBlob> SeedSourceQueryBlobTables { get; init; } = [];
    /// <summary>Optional, per table. Blob-stored alternative to <see cref="SourceQueryTargetCandidateTables"/> (path + SHA-512).</summary>
    public Dictionary<string, SyncJobConfigQueryBlob> SourceQueryTargetCandidateBlobTables { get; init; } = [];
    public int? BatchSize { get; init; }
    public bool UseSnapshotIsolationSeed { get; init; }
    public bool UseApplicationIntentReadOnlySeed { get; init; }
    /// <summary>When non-null, job uses interval full sync instead of change tracking.</summary>
    public SyncJobFullSyncConfig FullSync { get; init; }
    public string Area { get; init; }
    public bool? Manual { get; init; }
    public Dictionary<string, bool> Schedules { get; init; } = [];
}
