using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.SqlClient;
using SqlBulkSyncFunction.Models;
using SqlBulkSyncFunction.Models.Job;

namespace SqlBulkSyncFunction.Helpers;

public static class SyncJobConfigExtensions
{
    public static SyncJob ToSyncJob(
        this SyncJobConfig job,
        string scheduleCorrelationId,
        string id,
        string schedule,
        ConcurrentDictionary<string, string> tokenCache,
        DateTimeOffset timestamp,
        DateTimeOffset expires,
        bool seed
    ) => new(
                scheduleCorrelationId,
                id,
                schedule,
                job.Area,
                SourceDbConnection: job.Source.ConnectionString.WithApplicationName(),
                SourceDbAccessToken: TryGetToken(job.Source, tokenCache),
                TargetDbConnection: job.Target.ConnectionString.WithApplicationName(),
                TargetDbAccessToken: TryGetToken(job.Target, tokenCache),
                Tables: job.ToSyncJobTables(),
                BatchSize: job.BatchSize,
                UseSnapshotIsolationSeed: job.UseSnapshotIsolationSeed,
                UseApplicationIntentReadOnlySeed: job.UseApplicationIntentReadOnlySeed,
                FullSync: job.FullSync,
                Timestamp: timestamp,
                Expires: expires,
                Seed: seed
            );

    /// <summary>
    /// Ensures the connection string identifies the app to SQL Server, unless it already sets Application Name.
    /// </summary>
    private static string WithApplicationName(this string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return connectionString;
        }

        var builder = new SqlConnectionStringBuilder(connectionString);

        if (builder.ShouldSerialize(Constants.Sql.ApplicationNameKeyword))
        {
            return connectionString;
        }

        builder.ApplicationName = Constants.Sql.ApplicationName;
        return builder.ConnectionString;
    }

    public static SyncJobTable[] ToSyncJobTables(this SyncJobConfig job)
    {
        var targetTableLookup = job.TargetTables?.ToLookup(
            key => key.Key,
            value => value.Value,
            StringComparer.OrdinalIgnoreCase
        );

        var disableTargetIdentityInsertTables = job.DisableTargetIdentityInsertTables?.ToLookup(
            key => key.Key,
            value => value.Value,
            StringComparer.OrdinalIgnoreCase
        );

        var disableConstraintCheckTables = job.DisableConstraintCheckTables?.ToLookup(
            key => key.Key,
            value => value.Value,
            StringComparer.OrdinalIgnoreCase
        );

        var deleteInsteadOfTruncateTables = job.DeleteInsteadOfTruncateTables?.ToLookup(
            key => key.Key,
            value => value.Value,
            StringComparer.OrdinalIgnoreCase
        );

        var reseedTargetIdentityAfterClearTables = job.ReseedTargetIdentityAfterClearTables?.ToLookup(
            key => key.Key,
            value => value.Value,
            StringComparer.OrdinalIgnoreCase
        );

        var sourceQueryTables = job.SourceQueryTables?.ToLookup(
            key => key.Key,
            value => value.Value,
            StringComparer.OrdinalIgnoreCase
        );

        var seedSourceQueryTables = job.SeedSourceQueryTables?.ToLookup(
            key => key.Key,
            value => value.Value,
            StringComparer.OrdinalIgnoreCase
        );

        var sourceQueryTriggerTables = job.SourceQueryTriggerTables?.ToLookup(
            key => key.Key,
            value => value.Value,
            StringComparer.OrdinalIgnoreCase
        );

        var sourceQueryTargetCandidateTables = job.SourceQueryTargetCandidateTables?.ToLookup(
            key => key.Key,
            value => value.Value,
            StringComparer.OrdinalIgnoreCase
        );

        var sourceQueryBlobTables = job.SourceQueryBlobTables?.ToLookup(
            key => key.Key,
            value => value.Value,
            StringComparer.OrdinalIgnoreCase
        );

        var seedSourceQueryBlobTables = job.SeedSourceQueryBlobTables?.ToLookup(
            key => key.Key,
            value => value.Value,
            StringComparer.OrdinalIgnoreCase
        );

        var sourceQueryTargetCandidateBlobTables = job.SourceQueryTargetCandidateBlobTables?.ToLookup(
            key => key.Key,
            value => value.Value,
            StringComparer.OrdinalIgnoreCase
        );

        var sourceTableLookup = job.Tables.ToLookup(
            key => key.Key,
            value => value.Value,
            StringComparer.OrdinalIgnoreCase
        );

        return [.. job.Tables.Select(
            sourceTable => new SyncJobTable(
                sourceTable.Key,
                sourceTable.Value,
                targetTableLookup?[sourceTable.Key].FirstOrDefault() switch
                {
                    { Length: > 0 } overrideTargetTable => overrideTargetTable,
                    _ => sourceTable.Value
                },
                disableTargetIdentityInsertTables.GetValueOrDefault(sourceTable.Key),
                disableConstraintCheckTables.GetValueOrDefault(sourceTable.Key),
                deleteInsteadOfTruncateTables.GetValueOrDefault(sourceTable.Key),
                reseedTargetIdentityAfterClearTables.GetValueOrDefault(sourceTable.Key),
                sourceQueryTables.GetNonBlankValueOrDefault(sourceTable.Key),
                seedSourceQueryTables.GetNonBlankValueOrDefault(sourceTable.Key),
                sourceQueryTriggerTables.ToSourceQueryTriggers(sourceTable.Key, sourceTableLookup),
                sourceQueryTargetCandidateTables.GetNonBlankValueOrDefault(sourceTable.Key),
                sourceQueryBlobTables.ToQueryBlob(sourceTable.Key),
                seedSourceQueryBlobTables.ToQueryBlob(sourceTable.Key),
                sourceQueryTargetCandidateBlobTables.ToQueryBlob(sourceTable.Key)
            )
        )];
    }

    private static SyncJobQueryBlob ToQueryBlob(this ILookup<string, SyncJobConfigQueryBlob> lookup, string key)
        => lookup?[key].FirstOrDefault(value => value is not null) is { } blob
            ? ToQueryBlob(blob.Path, blob.Sha512)
            : null;

    /// <summary>
    /// Maps a configured blob path / hash pair to a <see cref="SyncJobQueryBlob"/>; <c>null</c> when both are blank.
    /// Values are trimmed and a leading <c>/</c> is removed from the path. Incomplete pairs are kept and fail validation (never here).
    /// </summary>
    public static SyncJobQueryBlob ToQueryBlob(string path, string sha512)
    {
        var normalizedPath = path?.Trim().TrimStart('/').Trim();
        var normalizedSha512 = sha512?.Trim();

        return string.IsNullOrEmpty(normalizedPath) && string.IsNullOrEmpty(normalizedSha512)
            ? null
            : new SyncJobQueryBlob(
                string.IsNullOrEmpty(normalizedPath) ? null : normalizedPath,
                string.IsNullOrEmpty(normalizedSha512) ? null : normalizedSha512
                );
    }

    /// <summary>
    /// Resolves trigger tables for a table key (ordered by trigger key); <c>Table</c> defaults to the <c>Tables</c> entry
    /// with the trigger key. Unresolved or blank values map to <c>null</c> and fail schema validation (never here).
    /// </summary>
    private static SyncJobTableSourceQueryTrigger[] ToSourceQueryTriggers(
        this ILookup<string, Dictionary<string, SyncJobConfigSourceQueryTrigger>> lookup,
        string key,
        ILookup<string, string> sourceTableLookup
        )
    {
        var triggers = lookup?[key]
            .Where(value => value is not null)
            .SelectMany(value => value)
            .OrderBy(trigger => trigger.Key, StringComparer.OrdinalIgnoreCase)
            .Select(
                trigger => new SyncJobTableSourceQueryTrigger(
                    trigger.Key,
                    trigger.Value?.Table is { } table && !string.IsNullOrWhiteSpace(table)
                        ? table
                        : sourceTableLookup[trigger.Key].FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)),
                    trigger.Value?.Query is { } query && !string.IsNullOrWhiteSpace(query)
                        ? query
                        : null,
                    ToQueryBlob(trigger.Value?.QueryBlobPath, trigger.Value?.QueryBlobSha512)
                    )
                )
            .ToArray();

        return triggers is { Length: > 0 } ? triggers : null;
    }

    private static string GetNonBlankValueOrDefault(this ILookup<string, string> lookup, string key)
        => lookup?[key].FirstOrDefault() is { } value && !string.IsNullOrWhiteSpace(value)
            ? value
            : null;

    /// <summary>
    /// Gets the string value for the specified key, returning null if key doesn't exist or value is blank.
    /// </summary>
    public static string GetNonBlankValueOrDefault(this Dictionary<string, string> dictionary, string key)
        => dictionary?.TryGetValue(key, out var value) == true && !string.IsNullOrWhiteSpace(value)
            ? value
            : null;

    private static bool GetValueOrDefault(this ILookup<string, bool> lookup, string key, bool defaultValue = false)
        => lookup?[key].FirstOrDefault() ?? defaultValue;

    /// <summary>
    /// Gets the boolean value for the specified key, returning false if key doesn't exist or value is false.
    /// </summary>
    public static bool GetValueOrDefault(this Dictionary<string, bool> dictionary, string key)
        => dictionary?.TryGetValue(key, out var value) == true && value;

    private static string TryGetToken(SyncJobConfigDataSource dataSource, ConcurrentDictionary<string, string> tokenCache) => dataSource.ManagedIdentity && tokenCache.TryGetValue(dataSource.TenantId ?? string.Empty, out var sourceToken)
            ? sourceToken
            : null;

    /// <summary>
    /// Narrows a sync job to a single table (its <c>Tables</c> key, case-insensitive); all other job settings are kept.
    /// </summary>
    /// <returns>The narrowed job, or <c>null</c> when the job has no table with that key.</returns>
    public static SyncJob WithTable(this SyncJob syncJob, string tableId)
    {
        SyncJobTable[] tables = [.. (syncJob.Tables ?? []).Where(table => StringComparer.OrdinalIgnoreCase.Equals(table.Id, tableId))];

        return tables.Length == 0
            ? null
            : syncJob with { Tables = tables };
    }

    public static LogSyncJob[] ToLogSyncJobs(this SyncJob[] syncJobs)
        => [.. syncJobs.Select(ToLogSyncJob)];

    public static  LogSyncJob ToLogSyncJob(this SyncJob syncJob)
        => new(
        syncJob.CorrelationId,
        syncJob.Id,
        syncJob.Area,
        syncJob.Seed
    );
}
