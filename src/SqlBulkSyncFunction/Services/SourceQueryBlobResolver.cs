using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Azure;
using Azure.Storage.Blobs;
using SqlBulkSyncFunction.Helpers;
using SqlBulkSyncFunction.Models.Job;
using SqlBulkSyncFunction.Models.Schema;

namespace SqlBulkSyncFunction.Services;

/// <summary>
/// Resolves blob-stored queries from the <see cref="Constants.Containers.SyncJobConfig"/> container.
/// Each path and hash pair is fetched once and cached for the process lifetime: the hash pins the content,
/// so a cached entry can never be stale for its key. Failed fetches are not cached.
/// </summary>
public sealed class SourceQueryBlobResolver : ISourceQueryBlobResolver
{
    private readonly Func<string, CancellationToken, Task<BinaryData>> _download;
    private readonly ConcurrentDictionary<(string Path, string Sha512), Lazy<Task<string>>> _cache = new();

    /// <summary>Resolves blobs from the <see cref="Constants.Containers.SyncJobConfig"/> container (created when missing).</summary>
    public SourceQueryBlobResolver(BlobServiceClient blobServiceClient)
        : this(CreateDownload(GetOrCreateContainer(blobServiceClient)))
    {
    }

    /// <summary>Resolves blobs through <paramref name="download"/> (blob path to raw bytes).</summary>
    public SourceQueryBlobResolver(Func<string, CancellationToken, Task<BinaryData>> download)
        => _download = download ?? throw new ArgumentNullException(nameof(download));

    /// <inheritdoc />
    public async Task<SyncJobTable> ResolveAsync(SyncJobTable table, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(table);

        if (!table.HasQueryBlobs())
        {
            return table;
        }

        var scope = string.Concat(table.Source, " to ", table.Target);

        var sourceQuery = await ResolveQueryAsync(table.SourceQuery, table.SourceQueryBlob, scope, "SourceQuery", cancellationToken);
        var seedSourceQuery = await ResolveQueryAsync(table.SeedSourceQuery, table.SeedSourceQueryBlob, scope, "SeedSourceQuery", cancellationToken);
        var targetCandidateQuery = await ResolveQueryAsync(
            table.TargetCandidateQuery,
            table.TargetCandidateQueryBlob,
            scope,
            "SourceQueryTargetCandidateTables",
            cancellationToken
            );

        SyncJobTableSourceQueryTrigger[] triggers = null;
        if (table.SourceQueryTriggers is { } configuredTriggers)
        {
            triggers = new SyncJobTableSourceQueryTrigger[configuredTriggers.Length];
            for (var index = 0; index < configuredTriggers.Length; index++)
            {
                var trigger = configuredTriggers[index];
                triggers[index] = trigger?.QueryBlob is null
                    ? trigger
                    : trigger with
                    {
                        Query = await ResolveQueryAsync(
                            trigger.Query,
                            trigger.QueryBlob,
                            scope,
                            string.Concat("SourceQueryTriggerTables ", trigger.Id),
                            cancellationToken
                            ),
                        QueryBlob = null
                    };
            }
        }

        return table with
        {
            SourceQuery = sourceQuery,
            SeedSourceQuery = seedSourceQuery,
            TargetCandidateQuery = targetCandidateQuery,
            SourceQueryTriggers = triggers,
            SourceQueryBlob = null,
            SeedSourceQueryBlob = null,
            TargetCandidateQueryBlob = null
        };
    }

    private async Task<string> ResolveQueryAsync(
        string inlineQuery,
        SyncJobQueryBlob blob,
        string scope,
        string label,
        CancellationToken cancellationToken
        )
    {
        QueryBlobIntegrity.EnsureValidReference(inlineQuery, blob, scope, label);

        if (blob is null)
        {
            return inlineQuery;
        }

        var key = (blob.Path, Sha512: QueryBlobIntegrity.NormalizeSha512(blob.Sha512));
        var entry = _cache.GetOrAdd(
            key,
            static (key, download) => new Lazy<Task<string>>(
                // Shared by all callers, so not bound to any single caller's cancellation token.
                () => FetchAndVerifyAsync(download, key.Path, key.Sha512)
                ),
            _download
            );
        var fetch = entry.Value;

        try
        {
            return await fetch.WaitAsync(cancellationToken);
        }
        catch (Exception ex) when (fetch.IsFaulted || fetch.IsCanceled)
        {
            // Only verified content stays cached; let the next run retry.
            _ = _cache.TryRemove(KeyValuePair.Create(key, entry));

            throw ex is InvalidDataException
                ? new SourceQueryValidationException(scope, $"{label}: {ex.Message}", ex)
                : new SourceQueryValidationException(scope, $"{label}: failed to read blob {blob.Path}: {ex.Message}", ex);
        }
    }

    private static async Task<string> FetchAndVerifyAsync(
        Func<string, CancellationToken, Task<BinaryData>> download,
        string path,
        string sha512
        )
    {
        var content = await download(path, CancellationToken.None)
            ?? throw new InvalidDataException($"blob {path} not found.");

        return QueryBlobIntegrity.VerifyAndDecode(content.ToMemory().Span, sha512, path);
    }

    private static Func<string, CancellationToken, Task<BinaryData>> CreateDownload(BlobContainerClient container)
        => async (path, cancellationToken) =>
        {
            try
            {
                using var result = (await container.GetBlobClient(path).DownloadStreamingAsync(cancellationToken: cancellationToken)).Value;

                if (result.Details.ContentLength > QueryBlobIntegrity.MaxBlobBytes)
                {
                    throw new InvalidDataException(
                        $"blob {path} is {result.Details.ContentLength} bytes; the maximum is {QueryBlobIntegrity.MaxBlobBytes} bytes."
                        );
                }

                return await BinaryData.FromStreamAsync(result.Content, cancellationToken);
            }
            catch (RequestFailedException ex) when (ex.Status == 404)
            {
                throw new InvalidDataException($"blob {path} not found in container {container.Name}.", ex);
            }
        };

    private static BlobContainerClient GetOrCreateContainer(BlobServiceClient blobServiceClient)
    {
        ArgumentNullException.ThrowIfNull(blobServiceClient);

        var container = blobServiceClient.GetBlobContainerClient(Constants.Containers.SyncJobConfig);
        _ = container.CreateIfNotExists();
        return container;
    }
}
