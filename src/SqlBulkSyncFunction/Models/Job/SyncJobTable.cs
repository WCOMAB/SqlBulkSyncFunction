namespace SqlBulkSyncFunction.Models.Job;

/// <summary>
/// Represents a table mapping for sync operations.
/// </summary>
/// <param name="Id">Identifier for the table mapping in configuration.</param>
/// <param name="Source">Source table name.</param>
/// <param name="Target">Target table name.</param>
/// <param name="DisableTargetIdentityInsert">Whether to disable identity insert on target table during sync.</param>
/// <param name="DisableConstraintCheck">Whether to disable constraint checking on target table during merge operations.</param>
/// <param name="DeleteInsteadOfTruncate">Whether to use DELETE instead of TRUNCATE when clearing target during seed.</param>
/// <param name="ReseedTargetIdentityAfterClear">Whether to run DBCC CHECKIDENT after clearing the target during seed.</param>
/// <param name="SourceQuery">Optional opt-in custom source query reading from <c>#ChangeSet</c>; <c>null</c> keeps the default table sync.</param>
/// <param name="SeedSourceQuery">Optional custom seed / full-load query (no <c>#ChangeSet</c>); only used together with <paramref name="SourceQuery"/>.</param>
/// <param name="SourceQueryTriggers">Optional trigger tables whose changes re-evaluate rows of the source query table.</param>
/// <param name="TargetCandidateQuery">Optional query run on the target returning keys to re-evaluate at the source.</param>
/// <param name="SourceQueryBlob">Optional blob-stored <paramref name="SourceQuery"/>; resolved into it before the schema is loaded.</param>
/// <param name="SeedSourceQueryBlob">Optional blob-stored <paramref name="SeedSourceQuery"/>; resolved into it before the schema is loaded.</param>
/// <param name="TargetCandidateQueryBlob">Optional blob-stored <paramref name="TargetCandidateQuery"/>; resolved into it before the schema is loaded.</param>
public record SyncJobTable(
    string Id,
    string Source,
    string Target,
    bool DisableTargetIdentityInsert,
    bool DisableConstraintCheck,
    bool DeleteInsteadOfTruncate,
    bool ReseedTargetIdentityAfterClear,
    string SourceQuery = null,
    string SeedSourceQuery = null,
    SyncJobTableSourceQueryTrigger[] SourceQueryTriggers = null,
    string TargetCandidateQuery = null,
    SyncJobQueryBlob SourceQueryBlob = null,
    SyncJobQueryBlob SeedSourceQueryBlob = null,
    SyncJobQueryBlob TargetCandidateQueryBlob = null
    );
