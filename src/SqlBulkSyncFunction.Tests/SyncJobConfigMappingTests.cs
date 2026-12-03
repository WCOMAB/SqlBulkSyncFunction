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

    private const string Sha512 = "11F45C19CF89E000F6F310F63BE881124748A16C088A8CD87E3DEBFD21CE96B5E214FF8E71ED88B39548BC180C0A5423F0F9257949CD2D5DB1108AE692D5A113";

    [Fact]
    public void QueryBlobsBindFromNestedConfiguration()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new System.Collections.Generic.Dictionary<string, string>
                {
                    ["SyncJobsConfig:Jobs:Job:Tables:OrderTypes"] = "source.[OrderTypes]",
                    ["SyncJobsConfig:Jobs:Job:Tables:Customers"] = "source.[Customers]",
                    ["SyncJobsConfig:Jobs:Job:SourceQueryBlobTables:ordertypes:Path"] = " /SyncJobsConfig/Jobs/Job/Tables/OrderTypes/SourceQuery.sql ",
                    ["SyncJobsConfig:Jobs:Job:SourceQueryBlobTables:ordertypes:Sha512"] = $" {Sha512} ",
                    ["SyncJobsConfig:Jobs:Job:SeedSourceQueryBlobTables:OrderTypes:Path"] = "seed.sql",
                    ["SyncJobsConfig:Jobs:Job:SeedSourceQueryBlobTables:OrderTypes:Sha512"] = Sha512,
                    ["SyncJobsConfig:Jobs:Job:SourceQueryTargetCandidateBlobTables:OrderTypes:Path"] = "candidate.sql",
                    ["SyncJobsConfig:Jobs:Job:SourceQueryTargetCandidateBlobTables:OrderTypes:Sha512"] = Sha512,
                    ["SyncJobsConfig:Jobs:Job:SourceQueryTriggerTables:OrderTypes:Customers:QueryBlobPath"] = "trigger.sql",
                    ["SyncJobsConfig:Jobs:Job:SourceQueryTriggerTables:OrderTypes:Customers:QueryBlobSha512"] = Sha512,
                    ["SyncJobsConfig:Jobs:Job:SourceQueryBlobTables:Customers:Path"] = "only-path.sql"
                }
                )
            .Build();

        var syncJobsConfig = new SyncJobsConfig();
        configuration.GetSection(nameof(SyncJobsConfig)).Bind(syncJobsConfig);

        var tables = syncJobsConfig.Jobs["Job"].ToSyncJobTables().ToDictionary(table => table.Id);
        var orderTypes = tables["OrderTypes"];

        Assert.Null(orderTypes.SourceQuery);
        Assert.Equal(new SyncJobQueryBlob("SyncJobsConfig/Jobs/Job/Tables/OrderTypes/SourceQuery.sql", Sha512), orderTypes.SourceQueryBlob);
        Assert.Equal(new SyncJobQueryBlob("seed.sql", Sha512), orderTypes.SeedSourceQueryBlob);
        Assert.Equal(new SyncJobQueryBlob("candidate.sql", Sha512), orderTypes.TargetCandidateQueryBlob);
        Assert.Equal(
            [new SyncJobTableSourceQueryTrigger("Customers", "source.[Customers]", null, new SyncJobQueryBlob("trigger.sql", Sha512))],
            orderTypes.SourceQueryTriggers
            );

        // Incomplete pairs are kept so validation can report them.
        Assert.Equal(new SyncJobQueryBlob("only-path.sql", null), tables["Customers"].SourceQueryBlob);
        Assert.Null(tables["Customers"].SeedSourceQueryBlob);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", " ")]
    [InlineData(" / ", "")]
    public void BlankQueryBlobMapsToNull(string path, string sha512)
    {
        var table = ToSyncJob(
                Config() with { SourceQueryBlobTables = new() { ["Test"] = new SyncJobConfigQueryBlob { Path = path, Sha512 = sha512 } } }
                )
            .Tables
            .Single(table => table.Id == "Test");

        Assert.Null(table.SourceQueryBlob);
    }

    [Fact]
    public void QueuedSyncJobRoundTripsQueryBlobs()
    {
        var syncJob = ToSyncJob(
            Config() with
            {
                SourceQueryBlobTables = new() { ["Test"] = new SyncJobConfigQueryBlob { Path = "source.sql", Sha512 = Sha512 } },
                SeedSourceQueryBlobTables = new() { ["Test"] = new SyncJobConfigQueryBlob { Path = "seed.sql", Sha512 = Sha512 } },
                SourceQueryTargetCandidateBlobTables = new() { ["Test"] = new SyncJobConfigQueryBlob { Path = "candidate.sql", Sha512 = Sha512 } },
                SourceQueryTriggerTables = new()
                {
                    ["Test"] = new() { ["Other"] = new SyncJobConfigSourceQueryTrigger { QueryBlobPath = "trigger.sql", QueryBlobSha512 = Sha512 } }
                }
            }
            );

        var table = JsonSerializer.Deserialize<SyncJob>(JsonSerializer.Serialize(syncJob))!.Tables.Single(table => table.Id == "Test");

        Assert.Equal(new SyncJobQueryBlob("source.sql", Sha512), table.SourceQueryBlob);
        Assert.Equal(new SyncJobQueryBlob("seed.sql", Sha512), table.SeedSourceQueryBlob);
        Assert.Equal(new SyncJobQueryBlob("candidate.sql", Sha512), table.TargetCandidateQueryBlob);
        Assert.Equal(
            [new SyncJobTableSourceQueryTrigger("Other", "source.[Other]", null, new SyncJobQueryBlob("trigger.sql", Sha512))],
            table.SourceQueryTriggers
            );
    }

    [Fact]
    public void QueuedSyncJobWithoutQueryBlobFieldsStillDeserializes()
    {
        var syncJob = ToSyncJob(
            Config(sourceQueryTables: new() { ["Test"] = Query }) with
            {
                SourceQueryTriggerTables = new() { ["Test"] = new() { ["Other"] = new SyncJobConfigSourceQueryTrigger { Query = "SELECT 1 AS [Id]" } } }
            }
            );
        var json = JsonNode.Parse(JsonSerializer.Serialize(syncJob))!;

        // Simulate a message enqueued by a version without the blob query feature.
        foreach (var table in json["Tables"]!.AsArray())
        {
            _ = table!.AsObject().Remove(nameof(SyncJobTable.SourceQueryBlob));
            _ = table.AsObject().Remove(nameof(SyncJobTable.SeedSourceQueryBlob));
            _ = table.AsObject().Remove(nameof(SyncJobTable.TargetCandidateQueryBlob));
            foreach (var trigger in table[nameof(SyncJobTable.SourceQueryTriggers)]?.AsArray() ?? [])
            {
                _ = trigger!.AsObject().Remove(nameof(SyncJobTableSourceQueryTrigger.QueryBlob));
            }
        }

        var deserialized = JsonSerializer.Deserialize<SyncJob>(json.ToJsonString())!.Tables.Single(table => table.Id == "Test");

        Assert.Equal(Query, deserialized.SourceQuery);
        Assert.Null(deserialized.SourceQueryBlob);
        Assert.Equal([new SyncJobTableSourceQueryTrigger("Other", "source.[Other]", "SELECT 1 AS [Id]")], deserialized.SourceQueryTriggers);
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
