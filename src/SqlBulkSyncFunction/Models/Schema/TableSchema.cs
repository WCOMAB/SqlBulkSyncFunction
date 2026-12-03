using System;
using System.Linq;
using Microsoft.Data.SqlClient;
using SqlBulkSyncFunction.Helpers;
using SqlBulkSyncFunction.Models.Job;

namespace SqlBulkSyncFunction.Models.Schema;

/// <summary>
/// Schema and pre-built SQL statements for syncing a single source/target table pair.
/// </summary>
public record TableSchema
{
    /// <summary>Human-readable scope label for logging.</summary>
    public string Scope { get; }

    /// <summary>Source table name.</summary>
    public string SourceTableName { get; }

    /// <summary>Target table name.</summary>
    public string TargetTableName { get; }

    /// <summary>Columns included in sync operations.</summary>
    public Column[] Columns { get; }

    /// <summary>Staging table for new or updated rows.</summary>
    public string SyncNewOrUpdatedTableName { get; }

    /// <summary>Staging table for deleted row keys.</summary>
    public string SyncDeletedTableName { get; }

    /// <summary>SQL to drop the new/updated staging table.</summary>
    public string DropNewOrUpdatedTableStatement { get; }

    /// <summary>SQL to drop the deleted staging table.</summary>
    public string DropDeletedTableStatement { get; }

    /// <summary>SQL merge statement for incremental sync.</summary>
    public string MergeNewOrUpdateStatement { get; }

    /// <summary>SQL batch for interval full-sync reconcile (delete / insert / update changed).</summary>
    public string FullSyncReconcileStatement { get; }

    /// <summary>SQL delete statement for incremental sync.</summary>
    public string DeleteStatement { get; }

    /// <summary>SQL to select new/updated rows from source.</summary>
    public string SourceNewOrUpdatedSelectStatement { get; }

    /// <summary>SQL to select deleted row keys from source.</summary>
    public string SourceDeletedSelectStatement { get; }

    /// <summary>SQL to select all rows from source.</summary>
    public string SourceSelectAllStatement { get; }

    /// <summary>SQL to create the new/updated staging table.</summary>
    public string CreateNewOrUpdatedSyncTableStatement { get; }

    /// <summary>SQL to create the deleted staging table.</summary>
    public string CreateDeletedSyncTableStatement { get; }

    /// <summary>SQL batch to clear the target table during seed (TRUNCATE or DELETE, optional reseed).</summary>
    public string ClearTargetTableStatement { get; }

    /// <summary>SQL to detect whether sync staging tables already exist.</summary>
    public string SyncTableExistStatement { get; }

    /// <summary>Change tracking version from source.</summary>
    public TableVersion SourceVersion { get; }

    /// <summary>Persisted sync version on target.</summary>
    public TableVersion TargetVersion { get; }

    /// <summary>Bulk copy batch size.</summary>
    public int BatchSize { get; }

    /// <summary>Whether seed bulk copy uses Snapshot isolation on the source.</summary>
    public bool UseSnapshotIsolationSeed { get; }

    /// <summary>Whether identity insert is disabled during merge.</summary>
    public bool DisableTargetIdentityInsert { get; }

    /// <summary>Whether constraint checking is disabled during merge.</summary>
    public bool DisableConstraintCheck { get; }

    /// <summary>When true, seed uses DELETE instead of TRUNCATE.</summary>
    public bool UseDeleteInsteadOfTruncate { get; }

    /// <summary>When true, seed runs DBCC CHECKIDENT after clearing the target.</summary>
    public bool ReseedTargetIdentityAfterClear { get; }

    /// <summary>Tables with foreign keys referencing the target (used for seed clear).</summary>
    public string[] ReferencingTables { get; }

    /// <summary>When true, the table is synced through a configured custom source query (<see cref="SourceQuery"/>).</summary>
    public bool HasSourceQuery { get; }

    /// <summary>Configured custom source query reading from <c>#ChangeSet</c>; <c>null</c> for default table sync.</summary>
    public string SourceQuery { get; }

    /// <summary>Optional configured seed / full-load query (no <c>#ChangeSet</c>); only set when <see cref="HasSourceQuery"/>.</summary>
    public string SeedSourceQuery { get; }

    /// <summary>Source table primary key columns (used to build <c>#ChangeSet</c>).</summary>
    public Column[] SourcePrimaryKeyColumns { get; }

    /// <summary>Validated trigger tables whose changes re-evaluate rows of this source query table (empty when none).</summary>
    public SourceQueryTrigger[] SourceQueryTriggers { get; }

    /// <summary>Configured query run on the target returning keys to re-evaluate at the source; <c>null</c> when not configured.</summary>
    public string TargetCandidateQuery { get; }

    /// <summary>
    /// When true, incremental syncs use the extended change set (own changes, trigger keys and/or target candidate keys)
    /// kept on the source session between the new/updated and deleted selects.
    /// </summary>
    public bool HasExtendedChangeSet { get; }

    /// <summary>When true, target candidate keys are loaded into <c>#TargetCandidates</c> on the source before the incremental sync.</summary>
    public bool UseTargetCandidates { get; }

    /// <summary>SQL creating <c>#TargetCandidates</c> on the source session; <c>null</c> unless <see cref="UseTargetCandidates"/>.</summary>
    public string CreateTargetCandidatesStatement { get; }

    /// <summary>
    /// Creates a schema from already loaded metadata; use <see cref="LoadSchema"/> to load from source and target connections.
    /// </summary>
    public TableSchema(
        SyncJobTable table,
        Column[] columns,
        TableVersion sourceVersion,
        TableVersion targetVersion,
        int? batchSize,
        bool useSnapshotIsolationSeed,
        string[] referencingTables,
        bool useDeleteInsteadOfTruncate,
        Column[] sourcePrimaryKeyColumns,
        SourceQueryTrigger[] sourceQueryTriggers = null
        )
    {
        var bufferName = table.Target.Replace("[", "").Replace("]", "");

        Scope = string.Concat(
            table.Source,
            " to ",
            table.Target
        );

        SourceTableName = table.Source;
        TargetTableName = table.Target;
        DisableTargetIdentityInsert = table.DisableTargetIdentityInsert;
        DisableConstraintCheck = table.DisableConstraintCheck;
        ReferencingTables = referencingTables;
        UseDeleteInsteadOfTruncate = useDeleteInsteadOfTruncate;
        ReseedTargetIdentityAfterClear = table.ReseedTargetIdentityAfterClear;
        SourceQuery = table.SourceQuery;
        SeedSourceQuery = table.SeedSourceQuery;
        HasSourceQuery = SourceQuery is not null;
        SourcePrimaryKeyColumns = sourcePrimaryKeyColumns;
        SyncNewOrUpdatedTableName = FormattableString.Invariant($"sync.[{bufferName}_{DateTime.UtcNow:yyyyMMdd}_{targetVersion.CurrentVersion:00000000}_NewOrUpdated]");
        SyncDeletedTableName = FormattableString.Invariant($"sync.[{bufferName}_{DateTime.UtcNow:yyyyMMdd}_{targetVersion.CurrentVersion:00000000}_DeletedTable]");
        Columns = columns;
        SourceVersion = sourceVersion;
        TargetVersion = targetVersion;

        CreateNewOrUpdatedSyncTableStatement = this.GetCreateNewOrUpdatedSyncTableStatement();
        CreateDeletedSyncTableStatement = this.GetCreateDeletedSyncTableStatement();

        SourceQueryTriggers = HasSourceQuery ? sourceQueryTriggers ?? [] : [];
        TargetCandidateQuery = HasSourceQuery ? table.TargetCandidateQuery : null;
        HasExtendedChangeSet = HasSourceQuery
            && TargetVersion.CurrentVersion >= 0
            && (SourceQueryTriggers.Length > 0 || TargetCandidateQuery is not null);
        UseTargetCandidates = HasExtendedChangeSet && TargetCandidateQuery is not null;
        CreateTargetCandidatesStatement = UseTargetCandidates
            ? SqlStatementExtensions.GetCreateTargetCandidatesStatement(SourcePrimaryKeyColumns)
            : null;

        if (HasSourceQuery)
        {
            SourceSelectAllStatement = this.GetSourceQuerySelectAllStatement(useSnapshotIsolationSeed);
            if (HasExtendedChangeSet)
            {
                SourceNewOrUpdatedSelectStatement = this.GetExtendedSourceQueryNewOrUpdatedStatement();
                SourceDeletedSelectStatement = this.GetExtendedSourceQueryDeletedSelectStatement();
            }
            else
            {
                SourceNewOrUpdatedSelectStatement = TargetVersion.CurrentVersion < 0
                    ? SourceSelectAllStatement
                    : this.GetSourceQueryNewOrUpdatedStatement();
                SourceDeletedSelectStatement = this.GetSourceQueryDeletedSelectStatement();
            }
            DeleteStatement = this.GetSourceQueryDeleteStatement();
        }
        else
        {
            SourceNewOrUpdatedSelectStatement = this.GetNewOrUpdatedAtSourceSelectStatement();
            SourceSelectAllStatement = this.GetSourceSelectAllStatement();
            SourceDeletedSelectStatement = this.GetDeletedAtSourceSelectStatement();
            DeleteStatement = this.GetDeleteStatement();
        }

        MergeNewOrUpdateStatement = this.GetNewOrUpdatedMergeStatement(DisableTargetIdentityInsert, DisableConstraintCheck);
        FullSyncReconcileStatement = this.GetFullSyncReconcileStatement(DisableTargetIdentityInsert, DisableConstraintCheck);
        DropNewOrUpdatedTableStatement = SyncNewOrUpdatedTableName.GetDropStatement();
        DropDeletedTableStatement = SyncDeletedTableName.GetDropStatement();
        ClearTargetTableStatement = this.GetClearTargetTableStatement(UseDeleteInsteadOfTruncate, ReferencingTables);
        SyncTableExistStatement = this.GetSyncTableExistStatement();
        BatchSize = batchSize ?? 1000;
        UseSnapshotIsolationSeed = useSnapshotIsolationSeed;
    }


    /// <summary>
    /// Loads schema metadata and pre-built SQL from source and target connections.
    /// </summary>
    public static TableSchema LoadSchema(
        SqlConnection sourceConn,
        SqlConnection targetConn,
        SyncJobTable syncTable,
        int? batchSize,
        bool globalChangeTracking,
        bool useSnapshotIsolationSeed = false,
        bool useUnixEpochVersion = false,
        bool seed = false
        )
    {
        var scope = string.Concat(syncTable.Source, " to ", syncTable.Target);

        // Never let an unresolved blob query fall back to the default all-columns table sync.
        if (syncTable.HasQueryBlobs())
        {
            throw new SourceQueryValidationException(
                scope,
                "a blob-stored query was not resolved; resolve query blobs (ISourceQueryBlobResolver) before loading the schema."
                );
        }

        if (syncTable.SourceQuery is null)
        {
            if (syncTable.SeedSourceQuery is not null)
            {
                throw new SourceQueryValidationException(
                    scope,
                    "SeedSourceQuery is configured but SourceQuery is not; SeedSourceQuery requires SourceQuery."
                    );
            }

            if (syncTable.SourceQueryTriggers is { Length: > 0 })
            {
                throw new SourceQueryValidationException(
                    scope,
                    "SourceQueryTriggerTables is configured but SourceQuery is not; triggers require SourceQuery."
                    );
            }

            if (syncTable.TargetCandidateQuery is not null)
            {
                throw new SourceQueryValidationException(
                    scope,
                    "SourceQueryTargetCandidateTables is configured but SourceQuery is not; target candidates require SourceQuery."
                    );
            }
        }

        var sourceColumns = sourceConn.GetColumns(syncTable.Source);
        var columns = syncTable.SourceQuery is null
            ? sourceColumns
            : sourceConn.GetSourceQueryColumns(targetConn, syncTable, sourceColumns);
        var targetVersion = targetConn.GetTargetVersion(syncTable.Target);

        // Triggers / target candidates only apply to incremental change tracking syncs (FullSync reads everything).
        SourceQueryTrigger[] sourceQueryTriggers = null;
        if (syncTable.SourceQuery is not null && !useUnixEpochVersion)
        {
            sourceQueryTriggers = sourceConn.GetSourceQueryTriggers(
                syncTable,
                [.. sourceColumns.Where(column => column.IsPrimary)],
                targetVersion,
                validateMinValidVersion: !seed
                );

            if (syncTable.TargetCandidateQuery is not null)
            {
                targetConn.ValidateTargetCandidateQuery(
                    scope,
                    syncTable.TargetCandidateQuery,
                    [.. columns.Where(column => column.IsPrimary)]
                    );
            }
        }
        var referencingTables = targetConn.GetReferencingTables(syncTable.Target);
        var useDeleteInsteadOfTruncate = syncTable.DeleteInsteadOfTruncate || referencingTables.Length > 0;
        var sourceVersion = useUnixEpochVersion
            ? sourceConn.GetUnixEpochSourceVersion(syncTable.Source)
            : sourceConn.GetSourceVersion(syncTable.Source, globalChangeTracking, sourceColumns);
        return new TableSchema(
            // FullSync (Unix epoch versions) reads everything: no triggers / target candidates, no extended change set.
            useUnixEpochVersion
                ? syncTable with { SourceQueryTriggers = null, TargetCandidateQuery = null }
                : syncTable,
            columns,
            sourceVersion,
            targetVersion,
            batchSize,
            useSnapshotIsolationSeed,
            referencingTables,
            useDeleteInsteadOfTruncate,
            [.. sourceColumns.Where(column => column.IsPrimary)],
            sourceQueryTriggers
            );
    }
}
