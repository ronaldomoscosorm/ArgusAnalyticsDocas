using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RMTecnologia.ArgusMetadataCollector.Core;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Docks;
using RMTecnologia.ArgusMetadataCollector.Core.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Plates;
using RMTecnologia.ArgusMetadataCollector.Core.Services;
using Npgsql;
using RMTecnologia.ArgusMetadataCollector.Core.Replication;
using Xunit;

namespace RMTecnologia.ArgusMetadataCollector.Tests;

public class PlateTests
{
    private static readonly DateTime T0 = new(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);

    /// <summary>Evento no formato provável do LPV. Os nomes reais dos campos não foram conferidos numa câmera.</summary>
    private static string LpvNotification(string plate, DateTime time, string area = "1", string operation = "Changed",
        string topic = "tnsaxis:CameraApplicationPlatform/ALPV/New") =>
        Samples.Notification(topic,
            $"UtcTime=\"{time.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture)}\" PropertyOperation=\"{operation}\"",
            $"<tt:Source><tt:SimpleItem Name=\"roi\" Value=\"{area}\"/></tt:Source>" +
            "<tt:Data>" +
            $"<tt:SimpleItem Name=\"plate\" Value=\"{plate}\"/>" +
            "<tt:SimpleItem Name=\"country\" Value=\"BRA\"/>" +
            "<tt:SimpleItem Name=\"direction\" Value=\"in\"/>" +
            "<tt:SimpleItem Name=\"list\" Value=\"allowlist\"/>" +
            "<tt:SimpleItem Name=\"confidence\" Value=\"0,87\"/>" +
            "<tt:SimpleItem Name=\"carId\" Value=\"42\"/>" +
            "</tt:Data>");

    private static async Task ImportAsync(IServiceProvider services, int cameraId, params string[] notifications) =>
        await services.GetRequiredService<IMetadataImportService>().ImportXmlAsync($"lpv-{Guid.NewGuid():N}.xml",
            new MemoryStream(Samples.Utf8(Samples.Stream(notifications))), cameraId);

    private static async Task<(int Lpv, int Dock)> SetupAsync(IServiceProvider services)
    {
        var cameras = services.GetRequiredService<ICameraService>();
        var lpv = await cameras.CreateAsync("Portaria LPV", "127.0.0.1", 554, 443);
        var dock = await cameras.CreateAsync("Doca 1", "127.0.0.2", 554, 443);
        await services.GetRequiredService<IDockMappingService>().CreateAsync(dock.Id, "1", "D01", T0.AddDays(-1), null);
        return (lpv.Id, dock.Id);
    }

    [Fact]
    public void Extractor_reads_fields_and_ignores_other_events()
    {
        var settings = new PlateSettings();
        var parsed = Samples.Parser().Parse(Samples.Utf8(Samples.Stream(
            LpvNotification("abc-1d23", T0),
            LpvNotification("XYZ9999", T0, operation: "Initialized"),
            Samples.Notification("tnsaxis:CameraApplicationPlatform/ObjectAnalytics/Device1Scenario1", "PropertyOperation=\"Changed\"",
                "<tt:Data><tt:SimpleItem Name=\"plate\" Value=\"NAO\"/></tt:Data>"),
            Samples.Notification("tnsaxis:CameraApplicationPlatform/ALPV/Lost", "PropertyOperation=\"Changed\"",
                "<tt:Data><tt:SimpleItem Name=\"direction\" Value=\"out\"/></tt:Data>"))));

        var events = parsed.Records.Select((r, i) => new MetadataEvent
        {
            RawMessageId = 1, NotificationIndex = i, Kind = r.Kind, CameraId = 7, ReceivedAtUtc = T0.AddSeconds(5), CameraTimeUtc = r.CameraTimeUtc,
            Topic = r.Topic, Operation = r.Operation,
            Items = r.Items.Select(x => new MetadataEventItem { Group = x.Group, Ordinal = x.Ordinal, Name = x.Name, Value = x.Value, IsElementItem = x.IsElementItem }).ToList()
        }).ToList();
        var reads = events.Select(e => PlateReadExtractor.Extract(e, settings)).ToList();

        var read = Assert.Single(reads.OfType<PlateRead>());
        Assert.Same(read, reads[0]);
        Assert.Equal("abc-1d23", read.Plate);
        Assert.Equal("ABC1D23", read.PlateNormalized);
        Assert.Equal(T0, read.TimeUtc);
        Assert.Equal("New", read.EventType);
        Assert.Equal(("BRA", "1", "in", "allowlist", "42"), (read.Country, read.Area, read.Direction, read.ListName, read.VehicleId));
        Assert.Equal(0.87, read.Confidence!.Value, 3);
        Assert.Equal(7, read.CameraId);

        Assert.NotNull(PlateReadExtractor.Extract(events[1], new PlateSettings { IgnoreInitialized = false }));
        Assert.Null(PlateReadExtractor.Extract(events[0], new PlateSettings { Enabled = false }));
        Assert.Null(PlateReadExtractor.Extract(events[0], new PlateSettings { TopicContains = new() { "OutroApp" } }));
    }

    [Fact]
    public async Task Reads_are_standalone_until_linked_and_follow_link_changes()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var scope = database.Scope();
        var services = scope.ServiceProvider;
        var (lpv, _) = await SetupAsync(services);
        var plates = services.GetRequiredService<IPlateService>();
        var db = services.GetRequiredService<CollectorDbContext>();

        await ImportAsync(services, lpv, LpvNotification("ABC1D23", T0, area: "1"), LpvNotification("QWE4R56", T0.AddMinutes(1), area: "2"));
        Assert.All(await db.PlateReads.AsNoTracking().ToListAsync(), r => Assert.Null(r.DockCode));

        // Vínculo retroativo só da área 1: refaz a doca das leituras já gravadas.
        var link = await plates.CreateLinkAsync(lpv, "1", "d01", true, T0.AddHours(-1), null);
        var reads = await db.PlateReads.AsNoTracking().OrderBy(x => x.Id).ToListAsync();
        Assert.Equal(("D01", (int?)link.Id), (reads[0].DockCode, reads[0].PlateDockLinkId));
        Assert.Null(reads[1].DockCode);

        // Leitura nova da área 1 já entra com a doca.
        await ImportAsync(services, lpv, LpvNotification("ZZZ0A00", T0.AddMinutes(2), area: "1"));
        Assert.Equal("D01", (await db.PlateReads.AsNoTracking().SingleAsync(x => x.PlateNormalized == "ZZZ0A00")).DockCode);

        var page = await plates.ListReadsAsync(new PlateReadQuery(T0.AddHours(-1), T0.AddHours(1), Linked: true));
        Assert.Equal(2, page.Total);
        Assert.Equal(1, (await plates.ListReadsAsync(new PlateReadQuery(T0.AddHours(-1), T0.AddHours(1), Plate: "qwe-4r"))).Total);

        await plates.DeleteLinkAsync(link.Id);
        Assert.All(await db.PlateReads.AsNoTracking().ToListAsync(), r => Assert.Null(r.DockCode));
    }

    [Fact]
    public async Task Link_rules_are_enforced()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var scope = database.Scope();
        var services = scope.ServiceProvider;
        var (lpv, _) = await SetupAsync(services);
        var plates = services.GetRequiredService<IPlateService>();

        await Assert.ThrowsAsync<BusinessRuleException>(() => plates.CreateLinkAsync(lpv, null, "D99", true, T0, null));
        await plates.CreateLinkAsync(lpv, null, "D01", true, T0, null);
        await Assert.ThrowsAsync<BusinessRuleException>(() => plates.CreateLinkAsync(lpv, null, "D01", true, T0.AddHours(1), null));
        // Área específica convive com o vínculo de qualquer área.
        await plates.CreateLinkAsync(lpv, "2", "D01", false, T0, null);
        await Assert.ThrowsAsync<ArgumentException>(() => plates.CreateLinkAsync(lpv, "3", "D01", true, T0, T0));
    }

    [Fact]
    public void Matcher_uses_window_and_previous_stay()
    {
        DockStay Stay(DateTime start, DateTime end) => new(1, "D01", start, end, (end - start).TotalSeconds, null, DockStayEnd.Closed, false, 0, 0);
        PlateRead Read(long id, string plate, DateTime time, string? dock = "d01") =>
            new() { Id = id, Plate = plate, PlateNormalized = plate, TimeUtc = time, DockCode = dock };

        var first = Stay(T0, T0.AddMinutes(30));
        var second = Stay(T0.AddMinutes(32), T0.AddMinutes(50));
        var third = Stay(T0.AddHours(2), T0.AddHours(3));
        var reads = new[]
        {
            Read(1, "AAA1111", T0.AddMinutes(-2)),       // antes da entrada, dentro da janela
            Read(2, "AAA1111", T0.AddMinutes(5)),        // mesmo veículo durante a permanência
            Read(3, "BBB2222", T0.AddMinutes(-20)),      // fora da janela
            Read(4, "CCC3333", T0.AddMinutes(29)),       // antes da saída da primeira: não serve para a segunda
            Read(5, "DDD4444", T0.AddHours(2).AddMinutes(1)), // depois da entrada, dentro da janela
            Read(6, "EEE5555", T0.AddMinutes(-1), dock: null) // avulsa
        };

        var result = PlateStayMatcher.Match(new[] { first, second, third }, reads, 300);

        var a = result[new StayKey(1, "D01", first.StartUtc)];
        Assert.Equal(("AAA1111", 2), (a.Plate, a.DistinctPlates));
        Assert.False(result.ContainsKey(new StayKey(1, "D01", second.StartUtc)));
        Assert.Equal("DDD4444", result[new StayKey(1, "D01", third.StartUtc)].Plate);
    }

    [Fact]
    public async Task Linked_read_starts_capture_of_dock_camera_once()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var scope = database.Scope();
        var services = scope.ServiceProvider;
        var (lpv, dockCamera) = await SetupAsync(services);
        var plates = services.GetRequiredService<IPlateService>();
        var db = services.GetRequiredService<CollectorDbContext>();
        var now = DateTime.UtcNow;
        await plates.CreateLinkAsync(lpv, null, "D01", true, now.AddHours(-1), null);

        await ImportAsync(services, lpv, LpvNotification("OLD0000", now.AddMinutes(-1)));
        await plates.RunTriggersOnceAsync(); // posição inicial: leituras anteriores ao serviço não disparam
        Assert.False(await db.CaptureSessions.AnyAsync());

        await ImportAsync(services, lpv, LpvNotification("ABC1D23", now), LpvNotification("ABC1D23", now.AddSeconds(1)));
        await plates.RunTriggersOnceAsync();
        await plates.RunTriggersOnceAsync();

        var session = Assert.Single(await db.CaptureSessions.AsNoTracking().ToListAsync());
        Assert.Equal(dockCamera, session.CameraId);
        Assert.Equal(CaptureSessionState.Running, session.State);
        Assert.Equal(CaptureDurationMode.Duration, session.DurationMode);
        Assert.Equal(120, (session.EndsAtUtc!.Value - session.StartedAtUtc!.Value).TotalMinutes, 1);
    }

    [Fact]
    public async Task Link_without_start_capture_does_not_start_sessions()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var scope = database.Scope();
        var services = scope.ServiceProvider;
        var (lpv, _) = await SetupAsync(services);
        var plates = services.GetRequiredService<IPlateService>();
        var now = DateTime.UtcNow;
        await plates.CreateLinkAsync(lpv, null, "D01", false, now.AddHours(-1), null);
        await plates.RunTriggersOnceAsync();

        await ImportAsync(services, lpv, LpvNotification("ABC1D23", now));
        await plates.RunTriggersOnceAsync();

        Assert.False(await services.GetRequiredService<CollectorDbContext>().CaptureSessions.AnyAsync());
    }

    [Fact]
    public async Task Backfill_recreates_missing_reads_only()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var scope = database.Scope();
        var services = scope.ServiceProvider;
        var (lpv, _) = await SetupAsync(services);
        var db = services.GetRequiredService<CollectorDbContext>();
        await ImportAsync(services, lpv, LpvNotification("ABC1D23", T0), LpvNotification("QWE4R56", T0.AddMinutes(1)));
        await db.PlateReads.Where(x => x.PlateNormalized == "ABC1D23").ExecuteDeleteAsync();

        var plates = services.GetRequiredService<IPlateService>();
        Assert.Equal(1, await plates.BackfillAsync(null));
        Assert.Equal(0, await plates.BackfillAsync(null));
        Assert.Equal(2, await db.PlateReads.CountAsync());
    }
    /// <summary>Contra um Postgres real (ARGUS_TEST_PG): envia vínculos e leituras e reenvia a doca quando o vínculo muda.</summary>
    [Fact]
    public async Task Plates_replicate_and_follow_link_changes_in_postgres()
    {
        var cs = Environment.GetEnvironmentVariable("ARGUS_TEST_PG");
        if (string.IsNullOrEmpty(cs))
            return;
        await using (var conn = new NpgsqlConnection(cs))
        {
            await conn.OpenAsync();
            await new NpgsqlCommand("drop schema if exists argus cascade", conn).ExecuteNonQueryAsync();
        }

        await using var database = await TestDatabase.CreateAsync();
        await using var scope = database.Scope();
        var services = scope.ServiceProvider;
        var (lpv, _) = await SetupAsync(services);
        await ImportAsync(services, lpv, LpvNotification("ABC1D23", T0), LpvNotification("QWE4R56", T0.AddMinutes(1), area: "2"));
        var replication = services.GetRequiredService<IReplicationService>();
        await replication.UpdateAsync(true, cs, null, false);
        Assert.NotNull(await replication.RunOnceAsync());

        await using var check = new NpgsqlConnection(cs);
        await check.OpenAsync();
        async Task<long> Count(string sql) => (long)(await new NpgsqlCommand(sql, check).ExecuteScalarAsync())!;
        Assert.Equal(2, await Count("select count(*) from argus.plate_reads"));
        Assert.Equal(0, await Count("select count(*) from argus.plate_reads where dock_code is not null"));

        var plates = services.GetRequiredService<IPlateService>();
        var link = await plates.CreateLinkAsync(lpv, "1", "D01", true, T0.AddHours(-1), null);
        Assert.NotNull(await replication.RunOnceAsync());
        Assert.Equal(1, await Count("select count(*) from argus.plate_dock_links"));
        Assert.Equal(1, await Count("select count(*) from argus.plate_reads where dock_code = 'D01' and plate_normalized = 'ABC1D23' and country = 'BRA'"));

        await plates.DeleteLinkAsync(link.Id);
        Assert.NotNull(await replication.RunOnceAsync());
        Assert.Equal(0, await Count("select count(*) from argus.plate_dock_links"));
        Assert.Equal(0, await Count("select count(*) from argus.plate_reads where dock_code is not null"));
        Assert.Equal(2, await Count("select count(*) from argus.plate_reads"));
        Assert.Null((await replication.GetStatusAsync()).LastError);
    }
}
