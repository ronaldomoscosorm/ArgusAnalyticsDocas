using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Services;
using Xunit;

namespace RMTecnologia.ArgusMetadataCollector.Tests;

public class MetadataImportServiceTests
{
    [Theory]
    [InlineData("eventsAxis.xml", 200, 64, 0)]
    [InlineData("eventsAxis2.xml", 505, 364, 5)]
    public async Task Import_persists_counts_and_original_bytes(string file, int notifications, int xinternal, int intervals)
    {
        await using var database = await TestDatabase.CreateAsync();
        var original = Samples.Read(file);

        await using var scope = database.Scope();
        var import = scope.ServiceProvider.GetRequiredService<IMetadataImportService>();
        var db = scope.ServiceProvider.GetRequiredService<CollectorDbContext>();

        var result = await import.ImportXmlAsync(file, new MemoryStream(original));

        Assert.False(result.AlreadyImported);
        Assert.True(result.ParseSucceeded);
        Assert.Equal(notifications, result.Notifications);
        Assert.Equal(0, result.SceneFrames);

        var raw = await db.RawMessages.AsNoTracking().Include(x => x.ImportedFile).SingleAsync(x => x.Id == result.RawMessageId);
        Assert.Equal(original, raw.Payload);
        Assert.Equal(MessageOrigin.Import, raw.Origin);
        Assert.False(raw.CaptureTimeKnown);
        Assert.Equal(file, raw.ImportedFile!.FileName);
        Assert.Equal(raw.PayloadSha256, raw.ImportedFile.Sha256);

        Assert.Equal(xinternal, await db.MetadataEvents.CountAsync(x => x.Topic!.EndsWith("/xinternal_data")));
        Assert.Equal(intervals, await db.MetadataEvents.CountAsync(x => x.AnalyticsEventType == "EventInterval"));
    }

    [Fact]
    public async Task EventInterval_items_round_trip_through_database()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var scope = database.Scope();
        await scope.ServiceProvider.GetRequiredService<IMetadataImportService>()
            .ImportXmlAsync("eventsAxis2.xml", new MemoryStream(Samples.Read("eventsAxis2.xml")));
        var db = scope.ServiceProvider.GetRequiredService<CollectorDbContext>();

        var maxValues = await db.MetadataEventItems.AsNoTracking()
            .Where(i => i.MetadataEvent!.AnalyticsEventType == "EventInterval" && i.Name == "maxTruck")
            .Select(i => i.Value).ToListAsync();

        Assert.Equal(5, maxValues.Count);
        Assert.All(maxValues, v => Assert.Equal("1", v));
    }

    [Fact]
    public async Task Same_file_is_not_imported_twice()
    {
        await using var database = await TestDatabase.CreateAsync();
        var bytes = Samples.Read("eventsAxis.xml");

        await using var scope = database.Scope();
        var import = scope.ServiceProvider.GetRequiredService<IMetadataImportService>();
        var first = await import.ImportXmlAsync("eventsAxis.xml", new MemoryStream(bytes));
        var second = await import.ImportXmlAsync("copia.xml", new MemoryStream(bytes));

        Assert.True(second.AlreadyImported);
        Assert.Equal(first.RawMessageId, second.RawMessageId);
        Assert.Equal(200, second.Notifications);

        var db = scope.ServiceProvider.GetRequiredService<CollectorDbContext>();
        Assert.Equal(1, await db.RawMessages.CountAsync());
        Assert.Equal(200, await db.MetadataEvents.CountAsync());
    }

    [Fact]
    public async Task Reprocessing_is_idempotent()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var scope = database.Scope();
        var result = await scope.ServiceProvider.GetRequiredService<IMetadataImportService>()
            .ImportXmlAsync("eventsAxis2.xml", new MemoryStream(Samples.Read("eventsAxis2.xml")));
        var processing = scope.ServiceProvider.GetRequiredService<IMessageProcessingService>();
        var db = scope.ServiceProvider.GetRequiredService<CollectorDbContext>();
        var itemsBefore = await db.MetadataEventItems.CountAsync();

        await processing.ProcessAsync(result.RawMessageId);
        await processing.ProcessAsync(result.RawMessageId);

        Assert.Equal(505, await db.MetadataEvents.CountAsync());
        Assert.Equal(itemsBefore, await db.MetadataEventItems.CountAsync());
    }

    [Fact]
    public async Task Identical_payloads_received_separately_are_both_kept()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var scope = database.Scope();
        var db = scope.ServiceProvider.GetRequiredService<CollectorDbContext>();
        var processing = scope.ServiceProvider.GetRequiredService<IMessageProcessingService>();

        var payload = Samples.Utf8(Samples.Stream(Samples.Notification("tns1:Device/Trigger/Relay",
            "UtcTime=\"2026-12-07T21:00:00Z\" PropertyOperation=\"Initialized\"", "<tt:Data><tt:SimpleItem Name=\"LogicalState\" Value=\"inactive\"/></tt:Data>")));

        RawMessage NewRaw() => new()
        {
            Origin = MessageOrigin.Capture, ReceivedAtUtc = DateTime.UtcNow, CaptureTimeKnown = true,
            Format = MetadataImportService.OnvifXmlFormat, Payload = payload, PayloadSize = payload.Length, PayloadSha256 = "x"
        };
        var a = NewRaw();
        var b = NewRaw();
        db.RawMessages.AddRange(a, b);
        await db.SaveChangesAsync();

        await processing.ProcessAsync(a.Id);
        await processing.ProcessAsync(b.Id);

        Assert.Equal(2, await db.MetadataEvents.CountAsync(x => x.Operation == PropertyOperation.Initialized));
    }

    [Fact]
    public async Task Invalid_xml_is_preserved_with_parse_error()
    {
        await using var database = await TestDatabase.CreateAsync();
        var bytes = Encoding.UTF8.GetBytes("<tt:MetadataStream xmlns:tt=\"http://www.onvif.org/ver10/schema\"><tt:Event>");

        await using var scope = database.Scope();
        var result = await scope.ServiceProvider.GetRequiredService<IMetadataImportService>()
            .ImportXmlAsync("quebrado.xml", new MemoryStream(bytes));
        var db = scope.ServiceProvider.GetRequiredService<CollectorDbContext>();
        var raw = await db.RawMessages.AsNoTracking().SingleAsync();

        Assert.False(result.ParseSucceeded);
        Assert.NotNull(result.ParseError);
        Assert.Equal(ParseStatus.Failed, raw.ParseStatus);
        Assert.Equal(bytes, raw.Payload);
        Assert.Equal(0, await db.MetadataEvents.CountAsync());
    }

    [Fact]
    public async Task Configuration_import_creates_versions_only_on_change()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var scope = database.Scope();
        var import = scope.ServiceProvider.GetRequiredService<IMetadataImportService>();

        static MemoryStream Json(string s) => new(Encoding.UTF8.GetBytes(s));
        var v1 = await import.ImportConfigurationAsync("oa.json", Json("{\"apiVersion\":\"1.6\",\"data\":{\"scenarios\":[]}}"));
        var same = await import.ImportConfigurationAsync("oa.json", Json("{\"apiVersion\":\"1.6\",\"data\":{\"scenarios\":[]}}"));
        var v2 = await import.ImportConfigurationAsync("oa.json", Json("{\"apiVersion\":\"1.6\",\"data\":{\"scenarios\":[{\"id\":1}]}}"));

        Assert.True(v1.IsNewVersion);
        Assert.Equal("1.6", v1.ApiVersion);
        Assert.False(same.IsNewVersion);
        Assert.Equal(v1.SnapshotId, same.SnapshotId);
        Assert.True(v2.IsNewVersion);

        var db = scope.ServiceProvider.GetRequiredService<CollectorDbContext>();
        Assert.Equal(2, await db.ConfigurationSnapshots.CountAsync());
        Assert.Contains("\"scenarios\":[]", (await db.ConfigurationSnapshots.FindAsync(v1.SnapshotId))!.RawJson);
    }

    [Fact]
    public async Task Database_uses_wal_journal_mode()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var scope = database.Scope();
        var db = scope.ServiceProvider.GetRequiredService<CollectorDbContext>();

        var mode = await db.Database.SqlQueryRaw<string>("SELECT journal_mode AS Value FROM pragma_journal_mode").SingleAsync();

        Assert.Equal("wal", mode);
    }
}
