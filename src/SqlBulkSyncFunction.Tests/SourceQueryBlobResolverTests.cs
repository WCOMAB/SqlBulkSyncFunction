using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;
using SqlBulkSyncFunction.Models.Job;
using SqlBulkSyncFunction.Models.Schema;
using SqlBulkSyncFunction.Services;
using Xunit;
using static SqlBulkSyncFunction.Tests.QueryBlobIntegrityTests;

namespace SqlBulkSyncFunction.Tests;

public class SourceQueryBlobResolverTests
{
    private const string SourceQuery = "SELECT cs.[Id] FROM #ChangeSet AS cs";
    private const string SeedSourceQuery = "SELECT t.[Id] FROM source.[Test] AS t";
    private const string TriggerQuery = "SELECT 1 AS [Id] FROM #TriggerChangeSet AS tc";
    private const string CandidateQuery = "SELECT [Id] FROM target.[Test]";

    private sealed class FakeBlobs
    {
        public Dictionary<string, byte[]> Blobs { get; } = new(StringComparer.Ordinal);
        public ConcurrentDictionary<string, int> Downloads { get; } = new(StringComparer.Ordinal);

        public SyncJobQueryBlob Add(string path, string text)
        {
            var content = Bytes(text);
            Blobs[path] = content;
            return new SyncJobQueryBlob(path, Sha512(content));
        }

        public Task<BinaryData> Download(string path, CancellationToken cancellationToken)
        {
            _ = Downloads.AddOrUpdate(path, 1, (_, count) => count + 1);
            return Task.FromResult(Blobs.TryGetValue(path, out var content) ? BinaryData.FromBytes(content) : null);
        }
    }

    [Fact]
    public async Task ResolvesAllQueryKindsAndClearsBlobReferences()
    {
        var blobs = new FakeBlobs();
        var table = TestData.Table() with
        {
            SourceQueryBlob = blobs.Add("q/source.sql", SourceQuery),
            SeedSourceQueryBlob = blobs.Add("q/seed.sql", SeedSourceQuery),
            TargetCandidateQueryBlob = blobs.Add("q/candidate.sql", CandidateQuery),
            SourceQueryTriggers =
            [
                new SyncJobTableSourceQueryTrigger("Category", "source.[Category]", null, blobs.Add("q/trigger.sql", TriggerQuery)),
                new SyncJobTableSourceQueryTrigger("Inline", "source.[Inline]", "SELECT 2 AS [Id]")
            ]
        };

        var resolved = await new SourceQueryBlobResolver(blobs.Download).ResolveAsync(table, TestContext.Current.CancellationToken);

        Assert.Equal(SourceQuery, resolved.SourceQuery);
        Assert.Equal(SeedSourceQuery, resolved.SeedSourceQuery);
        Assert.Equal(CandidateQuery, resolved.TargetCandidateQuery);
        Assert.Equal(
            [
                new SyncJobTableSourceQueryTrigger("Category", "source.[Category]", TriggerQuery),
                new SyncJobTableSourceQueryTrigger("Inline", "source.[Inline]", "SELECT 2 AS [Id]")
            ],
            resolved.SourceQueryTriggers
            );
        Assert.Null(resolved.SourceQueryBlob);
        Assert.Null(resolved.SeedSourceQueryBlob);
        Assert.Null(resolved.TargetCandidateQueryBlob);
    }

    [Fact]
    public async Task TableWithoutBlobsIsReturnedAsIs()
    {
        var blobs = new FakeBlobs();
        var table = TestData.Table() with { SourceQuery = SourceQuery };

        var resolved = await new SourceQueryBlobResolver(blobs.Download).ResolveAsync(table, TestContext.Current.CancellationToken);

        Assert.Same(table, resolved);
        Assert.Empty(blobs.Downloads);
    }

    [Fact]
    public async Task FetchesOnceAndCachesByPathAndHash()
    {
        var blobs = new FakeBlobs();
        var blob = blobs.Add("q/source.sql", SourceQuery);
        var resolver = new SourceQueryBlobResolver(blobs.Download);
        var table = TestData.Table() with { SourceQueryBlob = blob };
        var lowerCaseHashTable = TestData.Table() with { SourceQueryBlob = blob with { Sha512 = blob.Sha512.ToLowerInvariant() } };

        var results = await Task.WhenAll(
            Enumerable.Range(0, 8)
                .Select(index => resolver.ResolveAsync(index % 2 == 0 ? table : lowerCaseHashTable, TestContext.Current.CancellationToken))
            );

        Assert.All(results, result => Assert.Equal(SourceQuery, result.SourceQuery));
        Assert.Equal(1, blobs.Downloads["q/source.sql"]);
    }

    [Fact]
    public async Task ChangedHashIsANewCacheEntry()
    {
        var blobs = new FakeBlobs();
        var resolver = new SourceQueryBlobResolver(blobs.Download);
        var first = await resolver.ResolveAsync(
            TestData.Table() with { SourceQueryBlob = blobs.Add("q/source.sql", SourceQuery) },
            TestContext.Current.CancellationToken
            );

        var updated = SourceQuery + " WHERE cs.[Id] > 0";
        var second = await resolver.ResolveAsync(
            TestData.Table() with { SourceQueryBlob = blobs.Add("q/source.sql", updated) },
            TestContext.Current.CancellationToken
            );

        Assert.Equal(SourceQuery, first.SourceQuery);
        Assert.Equal(updated, second.SourceQuery);
        Assert.Equal(2, blobs.Downloads["q/source.sql"]);
    }

    [Fact]
    public async Task HashMismatchThrowsAndIsNotCached()
    {
        var blobs = new FakeBlobs();
        var blob = blobs.Add("q/source.sql", SourceQuery);
        blobs.Blobs["q/source.sql"] = Bytes(SourceQuery + " -- tampered");
        var resolver = new SourceQueryBlobResolver(blobs.Download);
        var table = TestData.Table() with { SourceQueryBlob = blob };

        var ex = await Assert.ThrowsAsync<SourceQueryValidationException>(
            () => resolver.ResolveAsync(table, TestContext.Current.CancellationToken)
            );
        Assert.Contains("SourceQuery: blob q/source.sql does not match configured Sha512", ex.Message, StringComparison.Ordinal);
        Assert.Equal("source.[Test] to target.[Test]", ex.TableScope);

        // Fixed blob is picked up by the next run.
        blobs.Blobs["q/source.sql"] = Bytes(SourceQuery);
        var resolved = await resolver.ResolveAsync(table, TestContext.Current.CancellationToken);

        Assert.Equal(SourceQuery, resolved.SourceQuery);
        Assert.Equal(2, blobs.Downloads["q/source.sql"]);
    }

    [Fact]
    public async Task MissingBlobThrowsValidationException()
    {
        var resolver = new SourceQueryBlobResolver(new FakeBlobs().Download);
        var table = TestData.Table() with
        {
            SourceQuery = SourceQuery,
            SourceQueryTriggers = [new SyncJobTableSourceQueryTrigger("Category", "source.[Category]", null, new SyncJobQueryBlob("q/missing.sql", Sha512(Bytes("x"))))]
        };

        var ex = await Assert.ThrowsAsync<SourceQueryValidationException>(
            () => resolver.ResolveAsync(table, TestContext.Current.CancellationToken)
            );

        Assert.Contains("SourceQueryTriggerTables Category: blob q/missing.sql not found", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DownloadFailureThrowsValidationException()
    {
        var resolver = new SourceQueryBlobResolver((_, _) => Task.FromException<BinaryData>(new IOException("network down")));
        var table = TestData.Table() with { SourceQueryBlob = new SyncJobQueryBlob("q/source.sql", Sha512(Bytes("x"))) };

        var ex = await Assert.ThrowsAsync<SourceQueryValidationException>(
            () => resolver.ResolveAsync(table, TestContext.Current.CancellationToken)
            );

        Assert.Contains("failed to read blob q/source.sql: network down", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InlineAndBlobForSameQueryThrows()
    {
        var blobs = new FakeBlobs();
        var table = TestData.Table() with
        {
            SourceQuery = SourceQuery,
            SeedSourceQuery = SeedSourceQuery,
            SeedSourceQueryBlob = blobs.Add("q/seed.sql", SeedSourceQuery)
        };

        var ex = await Assert.ThrowsAsync<SourceQueryValidationException>(
            () => new SourceQueryBlobResolver(blobs.Download).ResolveAsync(table, TestContext.Current.CancellationToken)
            );

        Assert.Contains("SeedSourceQuery: both an inline query and blob q/seed.sql are configured", ex.Message, StringComparison.Ordinal);
        Assert.Empty(blobs.Downloads);
    }

    public static TheoryData<SyncJobTable> TablesWithUnresolvedBlobs
    {
        get
        {
            var blob = new SyncJobQueryBlob("q/source.sql", Sha512(Bytes(SourceQuery)));
            return
            [
                TestData.Table() with { SourceQueryBlob = blob },
                TestData.Table() with { SourceQuery = SourceQuery, SeedSourceQueryBlob = blob },
                TestData.Table() with { SourceQuery = SourceQuery, TargetCandidateQueryBlob = blob },
                TestData.Table() with
                {
                    SourceQuery = SourceQuery,
                    SourceQueryTriggers = [new SyncJobTableSourceQueryTrigger("Category", "source.[Category]", null, blob)]
                }
            ];
        }
    }

    [Theory]
    [MemberData(nameof(TablesWithUnresolvedBlobs))]
    public void LoadSchemaRejectsUnresolvedBlobs(SyncJobTable table)
    {
        // Fails before any database call, so unopened connections are fine.
        using var conn = new SqlConnection();

        var ex = Assert.Throws<SourceQueryValidationException>(
            () => TableSchema.LoadSchema(conn, conn, table, 500, globalChangeTracking: true)
            );

        Assert.Contains("was not resolved", ex.Message, StringComparison.Ordinal);
    }
}
