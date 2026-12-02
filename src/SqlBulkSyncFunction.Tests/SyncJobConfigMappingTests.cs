using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using SqlBulkSyncFunction.Helpers;
using SqlBulkSyncFunction.Models.Job;
using Xunit;

namespace SqlBulkSyncFunction.Tests;

public class SyncJobConfigMappingTests
{
    private const string Query = "SELECT [Id] FROM #ChangeSet";

    private static SyncJob ToSyncJob(SyncJobConfig config)
        => config.ToSyncJob(
            "correlation",
            "Job",
            "Custom",
            new ConcurrentDictionary<string, string>(),
            DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch.AddMinutes(4),
            seed: false
            );

    private static SyncJobConfig Config(
        System.Collections.Generic.Dictionary<string, string> sourceQueryTables = null,
        System.Collections.Generic.Dictionary<string, string> seedSourceQueryTables = null
        )
        => new()
        {
            Area = "Area",
            Source = new SyncJobConfigDataSource { ConnectionString = "Server=localhost;Initial Catalog=Source" },
            Target = new SyncJobConfigDataSource { ConnectionString = "Server=localhost;Initial Catalog=Target" },
            Tables = new() { ["Test"] = "source.[Test]", ["Other"] = "source.[Other]" },
            SourceQueryTables = sourceQueryTables ?? [],
            SeedSourceQueryTables = seedSourceQueryTables ?? []
        };

    [Fact]
    public void TablesWithoutSourceQueryMapToNull()
    {
        var tables = ToSyncJob(Config()).Tables.ToArray();

        Assert.All(tables, table => Assert.Null(table.SourceQuery));
        Assert.All(tables, table => Assert.Null(table.SeedSourceQuery));
    }

    [Fact]
    public void SourceQueryIsMappedCaseInsensitivelyPerTable()
    {
        var tables = ToSyncJob(
                Config(
                    sourceQueryTables: new() { ["test"] = Query },
                    seedSourceQueryTables: new() { ["TEST"] = "SELECT [Id] FROM source.[Test]" }
                    )
                )
            .Tables
            .ToDictionary(table => table.Id);

        Assert.Equal(Query, tables["Test"].SourceQuery);
        Assert.Equal("SELECT [Id] FROM source.[Test]", tables["Test"].SeedSourceQuery);
        Assert.Null(tables["Other"].SourceQuery);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void BlankSourceQueryIsTreatedAsNotConfigured(string value)
    {
        var table = ToSyncJob(Config(sourceQueryTables: new() { ["Test"] = value }))
            .Tables
            .Single(table => table.Id == "Test");

        Assert.Null(table.SourceQuery);
    }

    [Fact]
    public void QueuedSyncJobWithoutNewFieldsStillDeserializes()
    {
        var syncJob = ToSyncJob(Config(sourceQueryTables: new() { ["Test"] = Query }));
        var json = JsonNode.Parse(JsonSerializer.Serialize(syncJob))!;

        // Simulate a message enqueued by a version without the source query feature.
        foreach (var table in json["Tables"]!.AsArray())
        {
            _ = table!.AsObject().Remove(nameof(SyncJobTable.SourceQuery));
            _ = table.AsObject().Remove(nameof(SyncJobTable.SeedSourceQuery));
        }

        var deserialized = JsonSerializer.Deserialize<SyncJob>(json.ToJsonString())!;

        Assert.Equal(2, deserialized.Tables.Count);
        Assert.All(deserialized.Tables, table => Assert.Null(table.SourceQuery));
    }

    [Fact]
    public void QueuedSyncJobRoundTripsSourceQuery()
    {
        var syncJob = ToSyncJob(Config(sourceQueryTables: new() { ["Test"] = Query }));

        var deserialized = JsonSerializer.Deserialize<SyncJob>(JsonSerializer.Serialize(syncJob))!;

        Assert.Equal(Query, deserialized.Tables.Single(table => table.Id == "Test").SourceQuery);
    }
}
