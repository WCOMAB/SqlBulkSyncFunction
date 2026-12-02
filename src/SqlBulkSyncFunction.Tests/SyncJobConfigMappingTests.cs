using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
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
    public void TablesWithoutTriggersOrCandidatesMapToNull()
    {
        var tables = ToSyncJob(Config()).Tables.ToArray();

        Assert.All(tables, table => Assert.Null(table.SourceQueryTriggers));
        Assert.All(tables, table => Assert.Null(table.TargetCandidateQuery));
    }

    [Fact]
    public void TriggerTableDefaultsToTablesEntryAndIsOrderedByKey()
    {
        var config = Config(sourceQueryTables: new() { ["Test"] = Query }) with
        {
            SourceQueryTriggerTables = new()
            {
                ["test"] = new()
                {
                    ["other"] = new SyncJobConfigSourceQueryTrigger { Query = "SELECT 1 AS [Id]" },
                    ["Category"] = new SyncJobConfigSourceQueryTrigger { Table = "source.[Category]", Query = "SELECT 2 AS [Id]" },
                    ["Missing"] = new SyncJobConfigSourceQueryTrigger { Query = "  " }
                }
            },
            SourceQueryTargetCandidateTables = new() { ["TEST"] = "SELECT [Id] FROM target.[Test]" }
        };

        var table = ToSyncJob(config).Tables.Single(table => table.Id == "Test");

        Assert.Equal(
            [
                new SyncJobTableSourceQueryTrigger("Category", "source.[Category]", "SELECT 2 AS [Id]"),
                new SyncJobTableSourceQueryTrigger("Missing", null, null),
                new SyncJobTableSourceQueryTrigger("other", "source.[Other]", "SELECT 1 AS [Id]")
            ],
            table.SourceQueryTriggers
            );
        Assert.Equal("SELECT [Id] FROM target.[Test]", table.TargetCandidateQuery);
    }

    [Fact]
    public void TriggerTablesBindFromNestedConfiguration()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new System.Collections.Generic.Dictionary<string, string>
                {
                    ["SyncJobsConfig:Jobs:Job:Tables:Orders"] = "source.[Orders]",
                    ["SyncJobsConfig:Jobs:Job:Tables:Customers"] = "source.[Customers]",
                    ["SyncJobsConfig:Jobs:Job:SourceQueryTables:Orders"] = Query,
                    ["SyncJobsConfig:Jobs:Job:SourceQueryTriggerTables:Orders:Customers:Query"] = "SELECT o.[OrderId] FROM #TriggerChangeSet AS tc",
                    ["SyncJobsConfig:Jobs:Job:SourceQueryTriggerTables:Orders:Category:Table"] = "source.[Category]",
                    ["SyncJobsConfig:Jobs:Job:SourceQueryTriggerTables:Orders:Category:Query"] = "SELECT 1 AS [OrderId]",
                    ["SyncJobsConfig:Jobs:Job:SourceQueryTargetCandidateTables:Orders"] = "SELECT [OrderId] FROM target.[Orders]"
                }
                )
            .Build();

        var syncJobsConfig = new SyncJobsConfig();
        configuration.GetSection(nameof(SyncJobsConfig)).Bind(syncJobsConfig);

        var tables = syncJobsConfig.Jobs["Job"].ToSyncJobTables().ToDictionary(table => table.Id);

        Assert.Equal(
            [
                new SyncJobTableSourceQueryTrigger("Category", "source.[Category]", "SELECT 1 AS [OrderId]"),
                new SyncJobTableSourceQueryTrigger("Customers", "source.[Customers]", "SELECT o.[OrderId] FROM #TriggerChangeSet AS tc")
            ],
            tables["Orders"].SourceQueryTriggers
            );
        Assert.Equal("SELECT [OrderId] FROM target.[Orders]", tables["Orders"].TargetCandidateQuery);
        Assert.Null(tables["Customers"].SourceQueryTriggers);
    }

    [Fact]
    public void QueuedSyncJobWithoutTriggerFieldsStillDeserializes()
    {
        var syncJob = ToSyncJob(Config(sourceQueryTables: new() { ["Test"] = Query }));
        var json = JsonNode.Parse(JsonSerializer.Serialize(syncJob))!;

        foreach (var table in json["Tables"]!.AsArray())
        {
            _ = table!.AsObject().Remove(nameof(SyncJobTable.SourceQueryTriggers));
            _ = table.AsObject().Remove(nameof(SyncJobTable.TargetCandidateQuery));
        }

        var deserialized = JsonSerializer.Deserialize<SyncJob>(json.ToJsonString())!;

        Assert.Equal(Query, deserialized.Tables.Single(table => table.Id == "Test").SourceQuery);
        Assert.All(deserialized.Tables, table => Assert.Null(table.SourceQueryTriggers));
    }

    [Fact]
    public void QueuedSyncJobRoundTripsTriggersAndCandidates()
    {
        var syncJob = ToSyncJob(
            Config(sourceQueryTables: new() { ["Test"] = Query }) with
            {
                SourceQueryTriggerTables = new() { ["Test"] = new() { ["Other"] = new SyncJobConfigSourceQueryTrigger { Query = "SELECT 1 AS [Id]" } } },
                SourceQueryTargetCandidateTables = new() { ["Test"] = "SELECT [Id] FROM target.[Test]" }
            }
            );

        var table = JsonSerializer.Deserialize<SyncJob>(JsonSerializer.Serialize(syncJob))!.Tables.Single(table => table.Id == "Test");

        Assert.Equal([new SyncJobTableSourceQueryTrigger("Other", "source.[Other]", "SELECT 1 AS [Id]")], table.SourceQueryTriggers);
        Assert.Equal("SELECT [Id] FROM target.[Test]", table.TargetCandidateQuery);
    }

    [Fact]
    public void QueuedSyncJobRoundTripsSourceQuery()
    {
        var syncJob = ToSyncJob(Config(sourceQueryTables: new() { ["Test"] = Query }));

        var deserialized = JsonSerializer.Deserialize<SyncJob>(JsonSerializer.Serialize(syncJob))!;

        Assert.Equal(Query, deserialized.Tables.Single(table => table.Id == "Test").SourceQuery);
    }

    [Theory]
    [InlineData("Other")]
    [InlineData("other")]
    [InlineData("OTHER")]
    public void WithTableKeepsOnlyThatTableAndJobSettings(string tableId)
    {
        var syncJob = ToSyncJob(Config()) with { Seed = true };

        var single = syncJob.WithTable(tableId);

        Assert.NotNull(single);
        var table = Assert.Single(single.Tables);
        Assert.Equal("Other", table.Id);
        Assert.Equal("source.[Other]", table.Source);
        Assert.Equal(syncJob with { Tables = single.Tables }, single);
        Assert.Equal(syncJob.CorrelationId, single.CorrelationId);
        Assert.True(single.Seed);
        Assert.Equal(2, syncJob.Tables.Count);
    }

    [Theory]
    [InlineData("Nope")]
    [InlineData("")]
    public void WithTableReturnsNullForUnknownTable(string tableId)
        => Assert.Null(ToSyncJob(Config()).WithTable(tableId));
}
