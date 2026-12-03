using System;
using System.Linq;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using SqlBulkSyncFunction.Helpers;
using SqlBulkSyncFunction.Models.Job;

namespace SqlBulkSyncFunction.Functions;

public partial class GetSyncJobConfig
{
    [Function(nameof(GetSyncJobConfig) + nameof(GetJobConfig))]
    public IActionResult GetJobConfig(
       [HttpTrigger(
            AuthorizationLevel.Function,
            "get",
            Route = "config/{area}/{id}"
        )] HttpRequest req,
        string area,
       string id
       )
    {
        ArgumentNullException.ThrowIfNull(req);

        if (!string.IsNullOrWhiteSpace(area) &&
            !string.IsNullOrWhiteSpace(id) &&
            syncJobsConfig?.Value?.Jobs?.TryGetValue(id, out var jobConfig) == true &&
            StringComparer.OrdinalIgnoreCase.Equals(area, jobConfig?.Area))
        {
            var syncJobTables = jobConfig.Tables is null
                ? []
                : jobConfig.ToSyncJobTables().ToDictionary(table => table.Id);
            var tables = jobConfig.Tables?.ToDictionary(
                key => key.Key,
                value => new SyncJobConfigTableDto(
                        Source: value.Value,
                        Target: jobConfig.TargetTables?.TryGetValue(value.Key, out var target) == true && !string.IsNullOrWhiteSpace(target) ? target : value.Value,
                        DisableTargetIdentityInsert: jobConfig.DisableTargetIdentityInsertTables.GetValueOrDefault(value.Key),
                        DisableConstraintCheck: jobConfig.DisableConstraintCheckTables.GetValueOrDefault(value.Key),
                        DeleteInsteadOfTruncate: jobConfig.DeleteInsteadOfTruncateTables.GetValueOrDefault(value.Key),
                        ReseedTargetIdentityAfterClear: jobConfig.ReseedTargetIdentityAfterClearTables.GetValueOrDefault(value.Key),
                        SourceQuery: jobConfig.SourceQueryTables.GetNonBlankValueOrDefault(value.Key),
                        SeedSourceQuery: jobConfig.SeedSourceQueryTables.GetNonBlankValueOrDefault(value.Key),
                        SourceQueryTriggers: syncJobTables[value.Key].SourceQueryTriggers?.ToDictionary(
                            trigger => trigger.Id,
                            trigger => new SyncJobConfigTableTriggerDto(
                                trigger.Source,
                                trigger.Query,
                                SyncJobConfigQueryBlobDto.From(trigger.QueryBlob)
                                )
                            ),
                        TargetCandidateQuery: syncJobTables[value.Key].TargetCandidateQuery,
                        SourceQueryBlob: SyncJobConfigQueryBlobDto.From(syncJobTables[value.Key].SourceQueryBlob),
                        SeedSourceQueryBlob: SyncJobConfigQueryBlobDto.From(syncJobTables[value.Key].SeedSourceQueryBlob),
                        TargetCandidateQueryBlob: SyncJobConfigQueryBlobDto.From(syncJobTables[value.Key].TargetCandidateQueryBlob)
                    )
                ) ?? [];
            return new OkObjectResult(
                new SyncJobConfigResponse(
                    Id: id,
                    Area: area,
                    BatchSize: jobConfig.BatchSize,
                    UseSnapshotIsolationSeed: jobConfig.UseSnapshotIsolationSeed,
                    UseApplicationIntentReadOnlySeed: jobConfig.UseApplicationIntentReadOnlySeed,
                    FullSync: jobConfig.FullSync is { } fullSync
                        ? new SyncJobFullSyncConfigDto(
                            fullSync.IntervalMilliseconds,
                            fullSync.UseSnapshotIsolation,
                            fullSync.UseApplicationIntentReadOnly
                        )
                        : null,
                    Manual: jobConfig.Manual,
                    Schedules: jobConfig.Schedules,
                    Tables: tables
                )
            );
        }
        return new NotFoundResult();
    }
}
