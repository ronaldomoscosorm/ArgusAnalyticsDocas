using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using RMTecnologia.ArgusMetadataCollector.Core;
using RMTecnologia.ArgusMetadataCollector.Core.Analytics;
using RMTecnologia.ArgusMetadataCollector.Core.Capture;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Docks;
using RMTecnologia.ArgusMetadataCollector.Core.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Overlay;
using RMTecnologia.ArgusMetadataCollector.Core.Security;
using RMTecnologia.ArgusMetadataCollector.Core.Services;
using RMTecnologia.ArgusMetadataCollector.Tests.Fakes;
using Xunit;

namespace RMTecnologia.ArgusMetadataCollector.Tests;

public class OverlayTests
{
    private const string Midnight = "2026-12-12T00:00:00.000-0300";
    private static readonly DateTime Noon = new(2026, 12, 12, 15, 0, 0, DateTimeKind.Utc);
    private static readonly CounterRule[] InOut = { new(1, "1", CountingDirection.In), new(1, "2", CountingDirection.Out) };

    private sealed class ManualTime : TimeProvider
    {
        public DateTime Now { get; set; } = Noon;
        public override DateTimeOffset GetUtcNow() => new(Now, TimeSpan.Zero);
    }

    /// <summary>Banco, câmeras simuladas e relógio manual.</summary>
    private sealed class Site : IAsyncDisposable
    {
        private readonly System.Security.Cryptography.X509Certificates.X509Certificate2 _certificate = TestCertificates.CreateServer(ip: IPAddress.Loopback);
        private readonly Dictionary<int, int> _sessions = new();

        public TestDatabase Db { get; private set; } = null!;
        public ManualTime Time { get; } = new();
        public List<(int Id, FakeAxisHttpsCamera Device)> Cameras { get; } = new();

        public static async Task<Site> StartAsync(int cameras)
        {
            var site = new Site();
            // Tolerância fixa em 30 s: os tempos destes testes foram escritos para ela e não dependem do padrão do coletor.
            site.Db = await TestDatabase.CreateAsync(new Dictionary<string, string?> { ["DockStays:GapToleranceSeconds"] = "30" },
                s => s.AddSingleton<TimeProvider>(site.Time));
            for (var i = 0; i < cameras; i++)
                await site.AddCameraAsync($"Porta {i + 1}");
            return site;
        }

        private async Task AddCameraAsync(string name)
        {
            var device = await FakeAxisHttpsCamera.StartAsync(_certificate);
            await using var scope = Db.Scope();
            var ctx = scope.ServiceProvider.GetRequiredService<CollectorDbContext>();
            var camera = new Camera { Name = name, Host = "127.0.0.1", RtspPort = 554, HttpsPort = device.Port, IgnoreCertificateValidation = true };
            ctx.Cameras.Add(camera);
            await ctx.SaveChangesAsync();
            var session = new CaptureSession { CameraId = camera.Id, Profile = "Operacional", DurationMode = CaptureDurationMode.Continuous, State = CaptureSessionState.Running, CreatedAtUtc = Noon };
            ctx.CaptureSessions.Add(session);
            await ctx.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<ICredentialStore>().SetAsync(camera.Id, FakeAxisHttpsCamera.UserName, FakeAxisHttpsCamera.Password);
            _sessions[camera.Id] = session.Id;
            Cameras.Add((camera.Id, device));
            Connect(camera.Id, true);
        }

        public void Connect(int cameraId, bool connected) => Db.Provider.GetRequiredService<ICaptureMonitor>()
            .Update(_sessions[cameraId], s => s with { Connected = connected, LastVerifiedAtUtc = Time.Now });

        public async Task CrossAsync(int cameraId, string scenario, long total, string reset = Midnight, string reason = "human", long? human = null, bool imported = false)
        {
            await using var scope = Db.Scope();
            var ctx = scope.ServiceProvider.GetRequiredService<CollectorDbContext>();
            var data = new Dictionary<string, string>
            {
                ["scenarioType"] = "CrosslineCounting", ["scenario"] = scenario == "1" ? "IN" : "OUT", ["resetTime"] = reset, ["total"] = $"{total}",
                ["totalHuman"] = $"{human ?? total}", ["reason"] = reason
            };
            ctx.MetadataEvents.Add(new MetadataEvent
            {
                RawMessage = new RawMessage { CameraId = cameraId, ReceivedAtUtc = Time.Now, Format = "xml", Payload = new byte[] { 1 }, PayloadSha256 = Guid.NewGuid().ToString("N"), ParseStatus = ParseStatus.Parsed },
                Kind = MetadataEventKind.Notification, CameraId = cameraId, CaptureSessionId = imported ? null : _sessions[cameraId], ReceivedAtUtc = Time.Now, Topic = "t",
                Operation = PropertyOperation.Absent, AnalyticsDevice = 1, ScenarioKey = scenario, AnalyticsEventType = "",
                Items = data.Select((d, i) => new MetadataEventItem { Group = MessageItemGroup.Data, Ordinal = i, Name = d.Key, Value = d.Value }).ToList()
            });
            await ctx.SaveChangesAsync();
        }

        public async Task MapDockAsync(int cameraId, string scenario, string dock)
        {
            await using var scope = Db.Scope();
            await scope.ServiceProvider.GetRequiredService<IDockMappingService>().CreateAsync(cameraId, scenario, dock, Noon.AddDays(-1), null);
        }

        /// <summary>Avança o relógio com o resumo por minuto da câmera; com <paramref name="total"/>, publica a ocupação no início.</summary>
        public async Task DockAsync(int cameraId, string scenario, TimeSpan advance, int? total = null)
        {
            await using var scope = Db.Scope();
            var ctx = scope.ServiceProvider.GetRequiredService<CollectorDbContext>();
            MetadataEvent Event(DateTime at, int? count) => new()
            {
                RawMessage = new RawMessage { CameraId = cameraId, ReceivedAtUtc = at, Format = "xml", Payload = new byte[] { 1 }, PayloadSha256 = Guid.NewGuid().ToString("N"), ParseStatus = ParseStatus.Parsed },
                Kind = MetadataEventKind.Notification, CameraId = cameraId, CaptureSessionId = _sessions[cameraId], ReceivedAtUtc = at, CameraTimeUtc = at, Topic = "t",
                Operation = PropertyOperation.Changed, AnalyticsDevice = 1, ScenarioKey = scenario, AnalyticsEventType = count is null ? "EventInterval" : "",
                Items = count is null ? new() : new() { new MetadataEventItem { Group = MessageItemGroup.Data, Name = "total", Value = $"{count}" } }
            };
            if (total is not null)
                ctx.MetadataEvents.Add(Event(Time.Now, total));
            for (var at = Time.Now; at <= Time.Now + advance; at = at.AddMinutes(1))
                ctx.MetadataEvents.Add(Event(at, null));
            await ctx.SaveChangesAsync();
            Time.Now += advance;
        }

        public async Task<T> UseAsync<T>(Func<IOverlayService, Task<T>> action)
        {
            await using var scope = Db.Scope();
            return await action(scope.ServiceProvider.GetRequiredService<IOverlayService>());
        }

        public Task RunAsync() => UseAsync(async s => { await s.RunOnceAsync(); return true; });
        public Task<OverlayOverview> GetAsync() => UseAsync(s => s.GetAsync());
        public Task<OverlayOverview> EnableAsync(bool enabled = true, string reset = "00:00") => UseAsync(s => s.UpdateAsync(enabled, reset));

        public Task<OverlayOverview> ConfigureAsync(int cameraId, Func<OverlayOptions, OverlayOptions>? change = null, CounterRule[]? rules = null) => UseAsync(async s =>
        {
            var options = (await s.GetAsync()).Cameras.Single(c => c.CameraId == cameraId).Overlay.Options with { Enabled = true };
            return await s.UpdateCameraAsync(cameraId, change?.Invoke(options) ?? options, rules ?? InOut);
        });

        public Task<OverlayOverview> SummaryAsync(int? cameraId) =>
            UseAsync(async s => await s.UpdateSummaryAsync(cameraId, (await s.GetAsync()).Summary.Options));

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            foreach (var (_, device) in Cameras)
                await device.DisposeAsync();
            _certificate.Dispose();
        }
    }

    private static string[] Values(FakeAxisHttpsCamera device, int firstSlot = 1) =>
        Enumerable.Range(firstSlot, 3).Select(i => device.Slots.GetValueOrDefault(i, "")).ToArray();

    [Fact]
    public async Task Disabled_by_default_and_never_calls_the_camera()
    {
        await using var site = await Site.StartAsync(1);
        var (id, device) = site.Cameras[0];
        await site.RunAsync();
        await site.ConfigureAsync(id);
        await site.CrossAsync(id, "1", 3);
        await site.RunAsync();

        Assert.False((await site.GetAsync()).Enabled);
        Assert.Empty(device.OverlayCalls);
        Assert.Contains("Nada foi escrito", await site.UseAsync(s => s.TestAsync(id)));
        Assert.Equal(new[] { "list" }, device.OverlayCalls);
    }

    [Fact]
    public async Task Each_camera_shows_its_count_and_the_chosen_one_shows_the_site_summary()
    {
        await using var site = await Site.StartAsync(2);
        var (a, deviceA) = site.Cameras[0];
        var (b, deviceB) = site.Cameras[1];
        deviceB.Overlays[0] = "Portaria %F %T";
        await site.ConfigureAsync(a);
        await site.ConfigureAsync(b);
        await site.SummaryAsync(b);
        await site.EnableAsync();
        await site.CrossAsync(a, "1", 10);
        await site.CrossAsync(a, "2", 3);
        await site.CrossAsync(b, "1", 2);
        await site.CrossAsync(b, "2", 5);

        await site.RunAsync();

        Assert.Equal("Entradas: #D1\nSaídas: #D2\nTotal: #D3", Assert.Single(deviceA.Overlays).Value);
        Assert.Equal(new[] { "10", "3", "7" }, Values(deviceA));
        Assert.Equal(new[] { "2", "5", "-3" }, Values(deviceB));
        Assert.Equal(new[] { "12", "8", "4" }, Values(deviceB, 4));
        Assert.Equal("Portaria %F %T", deviceB.Overlays[0]);
        Assert.Equal(3, deviceB.Overlays.Count);

        var view = await site.GetAsync();
        Assert.Equal((12L, 8L, 4L, (int?)b), (view.Entries, view.Exits, view.Total, view.SummaryCameraId));
        Assert.Equal(OverlayState.Updated, view.Summary.State);
        Assert.Equal("RESUMO DO SITE\nEntradas: 12\nSaídas: 8\nTotal: 4", view.Summary.Text);

        // Sem mudança, nada é enviado; com mudança, só os campos alterados.
        deviceA.OverlayCalls.Clear();
        deviceB.OverlayCalls.Clear();
        await site.RunAsync();
        Assert.Empty(deviceA.OverlayCalls);
        await site.CrossAsync(a, "1", 11);
        await site.RunAsync();
        Assert.Equal(new[] { "settext:1", "settext:3" }, deviceA.OverlayCalls);
        Assert.Equal(new[] { "settext:4", "settext:6" }, deviceB.OverlayCalls);

        // Trocar a câmera do resumo move o texto; desligar remove só os textos do coletor.
        await site.SummaryAsync(a);
        await site.RunAsync();
        Assert.Equal(2, deviceA.Overlays.Count);
        Assert.Equal(2, deviceB.Overlays.Count);
        await site.EnableAsync(false);
        await site.RunAsync();
        Assert.Empty(deviceA.Overlays);
        Assert.Equal("Portaria %F %T", Assert.Single(deviceB.Overlays).Value);
        deviceA.OverlayCalls.Clear();
        await site.RunAsync();
        Assert.Empty(deviceA.OverlayCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Camera_reboot_restores_values_without_duplicating_or_touching_other_texts(bool listsRendered)
    {
        await using var site = await Site.StartAsync(1);
        var (id, device) = site.Cameras[0];
        device.ListsRenderedText = listsRendered;
        device.Overlays[0] = "Temporário";
        device.Overlays[1] = "Corredor";
        await site.ConfigureAsync(id);
        await site.EnableAsync();
        await site.CrossAsync(id, "1", 4);
        await site.RunAsync();
        device.RebootOverlays(2, 1);

        site.Time.Now = Noon.AddSeconds(61);
        await site.RunAsync();
        Assert.Equal(new[] { "4", "0", "4" }, Values(device));
        Assert.Equal(new[] { "Entradas: #D1\nSaídas: #D2\nTotal: #D3", "Corredor" }, device.Overlays.Values);

        await site.ConfigureAsync(id, o => o with { Template = "Dentro: {total}", Position = "bottom", FontSize = 40 });
        await site.RunAsync();
        Assert.Equal(new[] { "Dentro: #D1", "Corredor" }, device.Overlays.Values);
        Assert.Equal(40, device.LastOverlayParameters.GetProperty("fontSize").GetInt32());
        Assert.DoesNotContain("camera", device.LastOverlayParameters.EnumerateObject().Select(p => p.Name));
        await site.ConfigureAsync(id, o => o with { FontSize = null });
        await site.RunAsync();
        Assert.Equal(2, device.Overlays.Count);
        Assert.False(device.LastOverlayParameters.TryGetProperty("fontSize", out _));
    }

    [Fact]
    public async Task Counting_ignores_vehicles_duplicates_and_imports_and_survives_resets_and_midnight()
    {
        await using var site = await Site.StartAsync(1);
        var (id, device) = site.Cameras[0];
        await site.CrossAsync(id, "1", 5);
        await site.ConfigureAsync(id);
        await site.EnableAsync();
        await site.RunAsync();
        Assert.Equal("5", device.Slots[1]);

        await site.CrossAsync(id, "1", 5);
        await site.CrossAsync(id, "1", 9, reason: "car", human: 5);
        await site.CrossAsync(id, "1", 99, imported: true);
        await site.CrossAsync(id, "1", 8, human: 7);
        await site.CrossAsync(id, "1", 2, reset: "2026-12-12T11:30:00.000-0300");
        await site.RunAsync();
        Assert.Equal("9", device.Slots[1]);

        // Linha sem passagens não zera nem vira "sem dados".
        site.Time.Now = Noon.AddHours(5);
        await site.RunAsync();
        Assert.Equal("9", device.Slots[1]);

        site.Time.Now = new DateTime(2026, 12, 13, 3, 0, 5, DateTimeKind.Utc);
        await site.RunAsync();
        Assert.Equal(new[] { "0", "0", "0" }, Values(device));
        await site.CrossAsync(id, "2", 1, reset: "2026-12-13T00:00:00.000-0300");
        await site.RunAsync();
        Assert.Equal(new[] { "0", "1", "--" }, Values(device));
        Assert.Equal(-1, (await site.GetAsync()).Total);
    }

    [Fact]
    public async Task Restart_and_new_reset_time_recount_from_stored_events()
    {
        await using var site = await Site.StartAsync(1);
        var (id, device) = site.Cameras[0];
        await site.ConfigureAsync(id);
        await site.EnableAsync();
        site.Time.Now = Noon.AddHours(-4);
        await site.CrossAsync(id, "1", 3);
        site.Time.Now = Noon;
        await site.CrossAsync(id, "1", 8);
        await site.RunAsync();
        Assert.Equal("8", device.Slots[1]);

        // Serviço reiniciado: a posição em memória se perde e nada é contado de novo.
        site.Db.Provider.GetRequiredService<PeopleCountingCursor>().LastExamined.Clear();
        await site.CrossAsync(id, "1", 9);
        await site.RunAsync();
        Assert.Equal("9", device.Slots[1]);

        await site.EnableAsync(reset: "09:00");
        await site.RunAsync();
        Assert.Equal("6", device.Slots[1]);
    }

    [Fact]
    public async Task Lost_collection_shows_no_data_and_marks_the_summary_as_partial()
    {
        await using var site = await Site.StartAsync(2);
        var (a, deviceA) = site.Cameras[0];
        var (b, deviceB) = site.Cameras[1];
        await site.ConfigureAsync(a);
        await site.ConfigureAsync(b, o => o with { Enabled = false });
        await site.SummaryAsync(a);
        await site.EnableAsync();
        await site.CrossAsync(a, "1", 4);
        await site.CrossAsync(b, "1", 6);
        await site.RunAsync();
        Assert.Empty(deviceB.OverlayCalls);
        Assert.Equal("10", deviceA.Slots[4]);

        site.Connect(b, false);
        site.Time.Now = Noon.AddSeconds(20);
        await site.RunAsync();
        Assert.Equal("10", deviceA.Slots[4]);
        site.Time.Now = Noon.AddSeconds(31);
        await site.RunAsync();
        Assert.Equal("10 (parcial)", deviceA.Slots[4]);
        Assert.Equal("4", deviceA.Slots[1]);

        site.Connect(a, false);
        site.Time.Now = Noon.AddSeconds(70);
        await site.RunAsync();
        Assert.All(Values(deviceA).Concat(Values(deviceA, 4)), v => Assert.Equal("SEM DADOS", v));
        site.Connect(a, true);
        site.Connect(b, true);
        await site.RunAsync();
        Assert.Equal("10", deviceA.Slots[4]);
    }

    [Fact]
    public async Task Failure_in_one_camera_is_isolated_backs_off_and_sends_only_the_latest_value()
    {
        await using var site = await Site.StartAsync(2);
        var (a, deviceA) = site.Cameras[0];
        var (b, deviceB) = site.Cameras[1];
        await site.ConfigureAsync(a);
        await site.ConfigureAsync(b);
        await site.EnableAsync();
        await site.RunAsync();
        deviceA.OverlayFailure = 503;
        foreach (var total in new[] { 1, 2 })
        {
            await site.CrossAsync(a, "1", total);
            await site.CrossAsync(b, "1", total);
            await site.RunAsync();
        }
        Assert.Equal("2", deviceB.Slots[1]);
        Assert.Equal("0", deviceA.Slots[1]);
        var view = (await site.GetAsync()).Cameras[0].Overlay;
        Assert.Equal(OverlayState.Failed, view.State);
        Assert.Contains("503", view.LastError);
        Assert.Equal(Noon.AddSeconds(2), view.NextAttemptUtc);

        deviceA.OverlayFailure = null;
        deviceA.OverlayCalls.Clear();
        site.Time.Now = Noon.AddSeconds(2);
        await site.RunAsync();
        Assert.Equal("2", deviceA.Slots[1]);
        Assert.Single(deviceA.OverlayCalls, "settext:1");
        Assert.Null((await site.GetAsync()).Cameras[0].Overlay.LastError);

        deviceA.OverlayFailure = 403;
        var denied = await Assert.ThrowsAsync<OverlayException>(() => site.UseAsync(s => s.TestAsync(a)));
        Assert.Contains("Operador", denied.Message);
        deviceA.OverlayFailure = null;
        deviceA.SetTextResponse = "Error: invalid index";
        await Assert.ThrowsAsync<OverlayException>(() => site.UseAsync(s => s.TestAsync(a)));
    }

    [Fact]
    public async Task Wrong_password_is_reported_without_exposing_it()
    {
        await using var site = await Site.StartAsync(1);
        var (id, device) = site.Cameras[0];
        await using (var scope = site.Db.Scope())
            await scope.ServiceProvider.GetRequiredService<ICredentialStore>().SetAsync(id, FakeAxisHttpsCamera.UserName, "senha-errada");
        await site.ConfigureAsync(id);
        await site.EnableAsync();
        await site.RunAsync();

        var view = (await site.GetAsync()).Cameras[0].Overlay;
        Assert.Contains("401", view.LastError);
        Assert.DoesNotContain("senha-errada", view.LastError);
        Assert.Equal(Noon.AddSeconds(60), view.NextAttemptUtc);

        // Credencial corrigida vale na próxima tentativa, sem reiniciar o serviço.
        site.Time.Now = Noon.AddSeconds(60);
        await using (var scope = site.Db.Scope())
            await scope.ServiceProvider.GetRequiredService<ICredentialStore>().SetAsync(id, FakeAxisHttpsCamera.UserName, FakeAxisHttpsCamera.Password);
        await site.RunAsync();
        Assert.Equal("0", device.Slots[1]);
    }

    [Fact]
    public async Task Slot_used_by_another_text_is_a_conflict_and_nothing_is_overwritten()
    {
        await using var site = await Site.StartAsync(1);
        var (id, device) = site.Cameras[0];
        device.Overlays[0] = "Temperatura #D2";
        await site.ConfigureAsync(id);
        await site.EnableAsync();
        await site.RunAsync();

        Assert.Contains("#D1 a #D3", (await site.GetAsync()).Cameras[0].Overlay.LastError);
        Assert.Empty(device.Slots);
        Assert.Single(device.Overlays);
        await site.ConfigureAsync(id, o => o with { FirstSlot = 10 });
        await site.RunAsync();
        Assert.Equal(new[] { "0", "0", "0" }, Values(device, 10));
    }

    [Fact]
    public async Task Dock_alarm_and_time_follow_the_stay_on_any_camera_without_counting_rules()
    {
        await using var site = await Site.StartAsync(2);
        var (dock, _) = site.Cameras[0];
        var (screen, device) = site.Cameras[1];
        await site.MapDockAsync(dock, "1", "D01");
        await site.ConfigureAsync(screen, o => o with { Template = "Doca 1: {Alarme: d01}\nTempo: {tempo:D01}" }, Array.Empty<CounterRule>());
        await site.EnableAsync();
        Assert.Equal(new[] { "D01" }, (await site.GetAsync()).Docks);

        async Task ExpectAsync(string alarm, string time)
        {
            await site.RunAsync();
            Assert.Equal((alarm, time), (device.Slots[1], device.Slots[2]));
        }

        await ExpectAsync("SEM DADOS", "--");
        Assert.Equal("Doca 1: #D1\nTempo: #D2", Assert.Single(device.Overlays).Value);
        await site.DockAsync(dock, "1", TimeSpan.FromMinutes(1), total: 0);
        await ExpectAsync("LIVRE", "--");
        await site.DockAsync(dock, "1", TimeSpan.FromSeconds(20), total: 1);
        await ExpectAsync("LIVRE", "--");
        await site.DockAsync(dock, "1", TimeSpan.FromSeconds(10));
        await ExpectAsync("EM USO", "0 min");
        await site.DockAsync(dock, "1", TimeSpan.FromMinutes(40));
        await ExpectAsync("EM USO", "40 min");
        await site.DockAsync(dock, "1", TimeSpan.FromSeconds(30));
        await ExpectAsync("EM ATENÇÃO", "41 min");
        await site.DockAsync(dock, "1", TimeSpan.FromMinutes(15));
        await ExpectAsync("ATRASADO", "56 min");
        await site.DockAsync(dock, "1", TimeSpan.FromMinutes(15));
        await ExpectAsync("ATRASADO CRÍTICO", "1 h 11 min");
        Assert.Equal("Doca 1: ATRASADO CRÍTICO\nTempo: 1 h 11 min", (await site.GetAsync()).Cameras[1].Overlay.Text);

        // Mais longa que a janela do cálculo, sem nenhuma mudança, e com o serviço reiniciado.
        await site.DockAsync(dock, "1", TimeSpan.FromHours(13));
        await ExpectAsync("ATRASADO CRÍTICO", "14 h 11 min");
        var cache = site.Db.Provider.GetRequiredService<DockStatusCache>();
        (cache.Tracker, cache.ComputedAtUtc, cache.LastSuccessUtc) = (new(), null, null);
        await ExpectAsync("ATRASADO CRÍTICO", "14 h 11 min");

        await site.DockAsync(dock, "1", TimeSpan.FromSeconds(20), total: 0);
        await ExpectAsync("ATRASADO CRÍTICO", "14 h 11 min");
        await site.DockAsync(dock, "1", TimeSpan.FromSeconds(20));
        await ExpectAsync("LIVRE", "--");
        Assert.DoesNotContain("list", device.OverlayCalls.TakeLast(2));
    }

    [Fact]
    public async Task Dock_without_reliable_data_is_never_shown_as_free()
    {
        await using var site = await Site.StartAsync(1);
        var (id, device) = site.Cameras[0];
        await site.MapDockAsync(id, "1", "D01");
        await site.ConfigureAsync(id, o => o with { Template = "{alarme:D01} {tempo:D01}" }, Array.Empty<CounterRule>());
        await site.EnableAsync();
        await site.DockAsync(id, "1", TimeSpan.FromMinutes(5), total: 1);
        await site.RunAsync();
        Assert.Equal("EM USO", device.Slots[1]);

        // Conectada, mas sem eventos da doca além do silêncio máximo; ao voltar, a ocupação ainda é desconhecida.
        site.Time.Now += TimeSpan.FromMinutes(3);
        await site.RunAsync();
        Assert.Equal(("SEM DADOS", "--"), (device.Slots[1], device.Slots[2]));
        await site.DockAsync(id, "1", TimeSpan.FromMinutes(1));
        await site.RunAsync();
        Assert.Equal("SEM DADOS", device.Slots[1]);
        await site.DockAsync(id, "1", TimeSpan.FromMinutes(1), total: 0);
        await site.RunAsync();
        Assert.Equal("LIVRE", device.Slots[1]);

        site.Connect(id, false);
        await site.DockAsync(id, "1", TimeSpan.FromSeconds(40));
        await site.RunAsync();
        Assert.Equal("SEM DADOS", device.Slots[1]);
        site.Connect(id, true);

        await using (var scope = site.Db.Scope())
            await scope.ServiceProvider.GetRequiredService<IDockMappingService>().SetDockEnabledAsync("D01", false);
        site.Time.Now += TimeSpan.FromSeconds(10);
        await site.RunAsync();
        Assert.Equal("DESATIVADA", device.Slots[1]);
    }

    [Fact]
    public async Task Free_text_uses_no_slot_and_never_takes_over_an_equal_text_of_the_camera()
    {
        await using var site = await Site.StartAsync(1);
        var (id, device) = site.Cameras[0];
        device.Overlays[0] = "Uso 100%% #D1";
        device.Overlays[1] = "Aviso: 50%% ##1";
        await site.ConfigureAsync(id, o => o with { Template = "Aviso: 50% #1" }, Array.Empty<CounterRule>());
        await site.EnableAsync();
        await site.RunAsync();
        Assert.Equal(3, device.Overlays.Count);
        Assert.Equal("Aviso: 50%% ##1", device.Overlays[2]);
        Assert.Empty(device.Slots);
        var view = (await site.GetAsync()).Cameras[0].Overlay;
        Assert.Equal((OverlayState.Updated, "Aviso: 50% #1"), (view.State, view.Text));
        Assert.Contains("aceitou", await site.UseAsync(s => s.TestAsync(id)));

        await site.EnableAsync(false);
        await site.RunAsync();
        Assert.Equal(new[] { 0, 1 }, device.Overlays.Keys);
    }

    [Fact]
    public async Task Counting_docks_and_free_text_share_one_overlay()
    {
        await using var site = await Site.StartAsync(1);
        var (id, device) = site.Cameras[0];
        device.ListsRenderedText = true;
        await site.MapDockAsync(id, "3", "D01");
        await site.ConfigureAsync(id, o => o with { Template = "Portão {alarme:D01} {tempo:D01}\nPessoas {total} ({entradas} entraram)\n{alarme:D01}", FirstSlot = 13 });
        await site.EnableAsync();
        await site.CrossAsync(id, "1", 3);
        await site.DockAsync(id, "3", TimeSpan.FromMinutes(2), total: 1);
        await site.RunAsync();
        Assert.Equal("Portão #D13 #D14\nPessoas #D15 (#D16 entraram)\n#D13", Assert.Single(device.Overlays).Value);
        Assert.Equal("Portão EM USO 2 min\nPessoas 3 (3 entraram)\nEM USO", (await site.GetAsync()).Cameras[0].Overlay.Text);

        await site.DockAsync(id, "3", TimeSpan.FromMinutes(2));
        await site.RunAsync();
        Assert.Single(device.Overlays);
        await Assert.ThrowsAsync<ArgumentException>(() => site.ConfigureAsync(id, o => o with { FirstSlot = 14 }));
        await Assert.ThrowsAsync<ArgumentException>(() => site.ConfigureAsync(id, o => o with { Template = "Doca {alarme:D01" }));
        await Assert.ThrowsAsync<ArgumentException>(() => site.ConfigureAsync(id, o => o with { Template = "{cor:D01}" }));
    }

    [Fact]
    public async Task Invalid_configuration_is_rejected()
    {
        await using var site = await Site.StartAsync(1);
        var id = site.Cameras[0].Id;
        await Assert.ThrowsAsync<ArgumentException>(() => site.ConfigureAsync(id, rules: Array.Empty<CounterRule>()));
        await Assert.ThrowsAsync<ArgumentException>(() => site.ConfigureAsync(id, rules: new[] { new CounterRule(1, "ANY", CountingDirection.In) }));
        await Assert.ThrowsAsync<ArgumentException>(() => site.ConfigureAsync(id, rules: new[] { new CounterRule(1, "1", CountingDirection.None) }));
        await Assert.ThrowsAsync<ArgumentException>(() => site.ConfigureAsync(id, o => o with { Template = "Doca {alarme:D99}" }));
        await Assert.ThrowsAsync<ArgumentException>(() => site.ConfigureAsync(id, o => o with { Template = "{total} {outro}" }));
        await Assert.ThrowsAsync<ArgumentException>(() => site.ConfigureAsync(id, o => o with { FirstSlot = 15 }));
        await Assert.ThrowsAsync<ArgumentException>(() => site.EnableAsync(reset: "25:00"));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => site.SummaryAsync(999));
        await site.SummaryAsync(id);
        await Assert.ThrowsAsync<BusinessRuleException>(() => site.ConfigureAsync(id, o => o with { FirstSlot = 3 }));
        await Assert.ThrowsAsync<BusinessRuleException>(() => site.ConfigureAsync(id, o => o with { Position = "topRight" }));
    }

    /// <summary>Coleta real de 12/12/2026: 4 entradas e 11 saídas desde a meia-noite.</summary>
    [Fact]
    public async Task Real_collection_matches_the_analytics_report()
    {
        await using var site = await Site.StartAsync(1);
        var id = site.Cameras[0].Id;
        await using (var scope = site.Db.Scope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<CollectorDbContext>();
            var session = ctx.CaptureSessions.Single();
            foreach (var e in AnalyticsReportTests.CrosslineSample(id))
            {
                e.CaptureSessionId = session.Id;
                ctx.MetadataEvents.Add(e);
            }
            await ctx.SaveChangesAsync();
        }
        var rules = await site.UseAsync(s => s.ListRulesAsync(id));
        Assert.Equal(new[] { ("IN", CountingDirection.In), ("OUT", CountingDirection.Out) }, rules.Select(r => (r.Name!, r.SuggestedDirection)));
        await site.ConfigureAsync(id, rules: rules.Select(r => new CounterRule(r.Device, r.ScenarioKey, r.SuggestedDirection)).ToArray());
        await site.EnableAsync();
        await site.RunAsync();
        Assert.Equal(new[] { "4", "11", "--" }, Values(site.Cameras[0].Device));
    }

    [Fact]
    public async Task Manual_reset_zeroes_the_video_and_keeps_counting_until_the_daily_reset()
    {
        await using var site = await Site.StartAsync(1);
        var (id, device) = site.Cameras[0];
        await site.ConfigureAsync(id);
        await site.EnableAsync();
        await site.CrossAsync(id, "1", 28);
        await site.CrossAsync(id, "2", 35);
        await site.RunAsync();
        Assert.Equal(new[] { "28", "35", "--" }, Values(device));

        // Zerar na câmera não zera o overlay.
        site.Time.Now = Noon.AddMinutes(1);
        await site.CrossAsync(id, "1", 1, reset: "2026-12-12T12:00:30.000-0300");
        await site.RunAsync();
        Assert.Equal("29", device.Slots[1]);

        // Passagem ainda não processada antes da zeragem não conta depois dela.
        await site.CrossAsync(id, "1", 2, reset: "2026-12-12T12:00:30.000-0300");
        site.Time.Now = Noon.AddMinutes(2);
        var view = await site.UseAsync(s => s.ResetAsync());
        Assert.Equal((0L, 0L, 0L), (view.Entries, view.Exits, view.Total));
        await site.RunAsync();
        Assert.Equal(new[] { "0", "0", "0" }, Values(device));

        site.Time.Now = Noon.AddMinutes(3);
        await site.CrossAsync(id, "1", 4, reset: "2026-12-12T12:00:30.000-0300");
        await site.CrossAsync(id, "2", 36);
        await site.RunAsync();
        Assert.Equal(new[] { "2", "1", "1" }, Values(device));

        // Recalcular respeita a zeragem; o reinício diário continua valendo.
        await site.EnableAsync(reset: "01:00");
        await site.RunAsync();
        Assert.Equal(new[] { "2", "1", "1" }, Values(device));
        site.Time.Now = new DateTime(2026, 12, 13, 4, 0, 5, DateTimeKind.Utc);
        await site.RunAsync();
        Assert.Equal(new[] { "0", "0", "0" }, Values(device));
    }

    [Fact]
    public async Task Rules_appear_before_the_first_crossing()
    {
        await using var site = await Site.StartAsync(1);
        var (id, device) = site.Cameras[0];
        await using (var scope = site.Db.Scope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<CollectorDbContext>();
            MetadataEvent Interval(string key, string name, string type) => new()
            {
                RawMessage = new RawMessage { CameraId = id, ReceivedAtUtc = Noon, Format = "xml", Payload = new byte[] { 1 }, PayloadSha256 = Guid.NewGuid().ToString("N"), ParseStatus = ParseStatus.Parsed },
                Kind = MetadataEventKind.Notification, CameraId = id, ReceivedAtUtc = Noon, Topic = "t", AnalyticsDevice = 1, ScenarioKey = key, AnalyticsEventType = "EventInterval",
                Items = new List<MetadataEventItem>
                {
                    new() { Group = MessageItemGroup.Data, Ordinal = 0, Name = "scenario", Value = name },
                    new() { Group = MessageItemGroup.Data, Ordinal = 1, Name = "scenarioType", Value = type }
                }
            };
            ctx.MetadataEvents.AddRange(Interval("2", "Entrada", "CrosslineCounting"), Interval("3", "Fila", "OccupancyInArea"));
            await ctx.SaveChangesAsync();
        }
        var rules = await site.UseAsync(s => s.ListRulesAsync(id));
        Assert.Equal(new[] { ("2", true, CountingDirection.In), ("3", false, CountingDirection.None) }, rules.Select(r => (r.ScenarioKey, r.Countable, r.SuggestedDirection)));

        device.EventInstancesXml = EventDiscoveryTests.EventInstances;
        await using (var scope = site.Db.Scope())
            Assert.Equal(Core.Events.DiscoveryOutcome.Ok, (await scope.ServiceProvider.GetRequiredService<Core.Events.IEventDiscoveryService>().DiscoverAsync(id)).Outcome);
        var declared = (await site.UseAsync(s => s.ListRulesAsync(id))).Single(r => r.ScenarioKey == "1");
        Assert.Equal(("Verde Fixo", true, (DateTime?)null), (declared.Name!, declared.Countable, declared.LastSeenUtc));
    }

    [Fact]
    public async Task Api_configures_and_reports_errors()
    {
        await using var host = await ApiHost.StartAsync();
        var created = await host.Client.PostAsJsonAsync("/api/cameras", new { name = "Porta", host = "127.0.0.1", rtspPort = 554, httpsPort = 1 });
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").GetProperty("id").GetInt32();
        var body = new { enabled = true, template = "Total {total}", position = "top", textColor = "white", backgroundColor = "black", firstSlot = 1,
            counters = new[] { new { device = 1, scenarioKey = "1", direction = "In" } } };

        var saved = await host.Client.PutAsJsonAsync($"/api/overlays/cameras/{id}", body);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var summary = await host.Client.PutAsJsonAsync("/api/overlays/summary", new { cameraId = id, template = "{total}", position = "top", firstSlot = 4 });
        Assert.Equal(HttpStatusCode.Conflict, summary.StatusCode);
        var general = await host.Client.PutAsJsonAsync("/api/overlays", new { enabled = false, resetTime = "xx" });
        Assert.Equal(HttpStatusCode.BadRequest, general.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync($"/api/overlays/cameras/{id}/rules")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.GetAsync("/api/overlays/cameras/99/rules")).StatusCode);

        var test = await host.Client.PostAsync($"/api/overlays/cameras/{id}/test", null);
        Assert.Equal(HttpStatusCode.BadGateway, test.StatusCode);
        Assert.Contains("credencial", await test.Content.ReadAsStringAsync());
        var data = (await host.Client.GetFromJsonAsync<JsonElement>("/api/overlays")).GetProperty("data");
        Assert.False(data.GetProperty("enabled").GetBoolean());
        Assert.Equal("In", data.GetProperty("cameras")[0].GetProperty("counters")[0].GetProperty("direction").GetString());
        Assert.Equal(HttpStatusCode.OK, (await host.Client.PostAsync("/api/overlays/reset", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync("/swagger/overlays/swagger.json")).StatusCode);
    }
}
