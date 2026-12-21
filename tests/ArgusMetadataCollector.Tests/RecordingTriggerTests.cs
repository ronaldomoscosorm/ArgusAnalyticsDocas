using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using RMTecnologia.ArgusMetadataCollector.Core.Capture;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Docks;
using RMTecnologia.ArgusMetadataCollector.Core.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Recording;
using RMTecnologia.ArgusMetadataCollector.Core.Security;
using RMTecnologia.ArgusMetadataCollector.Tests.Fakes;
using Xunit;

namespace RMTecnologia.ArgusMetadataCollector.Tests;

public class RecordingTriggerTests
{
    private static readonly DateTime Noon = new(2026, 12, 18, 15, 0, 0, DateTimeKind.Utc);

    private sealed class ManualTime : TimeProvider
    {
        public DateTime Now { get; set; } = Noon;
        public override DateTimeOffset GetUtcNow() => new(Now, TimeSpan.Zero);
    }

    /// <summary>Banco e câmera da doca simulados, com relógio manual. A D01 usa o cenário 1 e a D02 o cenário 2 da mesma câmera.</summary>
    private sealed class Site : IAsyncDisposable
    {
        private readonly System.Security.Cryptography.X509Certificates.X509Certificate2 _certificate = TestCertificates.CreateServer(ip: IPAddress.Loopback);
        private int _session;

        public TestDatabase Db { get; private set; } = null!;
        public ManualTime Time { get; } = new();
        public int CameraId { get; private set; }
        public FakeAxisHttpsCamera Camera { get; private set; } = null!;

        public static async Task<Site> StartAsync()
        {
            var site = new Site();
            site.Db = await TestDatabase.CreateAsync(new Dictionary<string, string?>(), s => s.AddSingleton<TimeProvider>(site.Time));
            site.Camera = await FakeAxisHttpsCamera.StartAsync(site._certificate);
            await using var scope = site.Db.Scope();
            var ctx = scope.ServiceProvider.GetRequiredService<CollectorDbContext>();
            var camera = new Camera { Name = "Doca 1", Host = "127.0.0.1", RtspPort = 554, HttpsPort = site.Camera.Port, IgnoreCertificateValidation = true };
            ctx.Cameras.Add(camera);
            await ctx.SaveChangesAsync();
            site.CameraId = camera.Id;
            await scope.ServiceProvider.GetRequiredService<ICredentialStore>().SetAsync(camera.Id, FakeAxisHttpsCamera.UserName, FakeAxisHttpsCamera.Password);
            var session = new CaptureSession { CameraId = camera.Id, Profile = "Operacional", DurationMode = CaptureDurationMode.Continuous, State = CaptureSessionState.Running, CreatedAtUtc = Noon };
            ctx.CaptureSessions.Add(session);
            await ctx.SaveChangesAsync();
            site._session = session.Id;
            site.Connect(true);
            var mappings = scope.ServiceProvider.GetRequiredService<IDockMappingService>();
            await mappings.CreateAsync(camera.Id, "1", "D01", Noon.AddDays(-1), null);
            await mappings.CreateAsync(camera.Id, "2", "D02", Noon.AddDays(-1), null);
            return site;
        }

        public void Connect(bool connected) => Db.Provider.GetRequiredService<ICaptureMonitor>()
            .Update(_session, s => s with { Connected = connected, LastVerifiedAtUtc = Time.Now });

        /// <summary>Avança o relógio com o resumo por minuto da câmera; com <paramref name="total"/>, publica a contagem da D01 no início.</summary>
        public async Task DockAsync(TimeSpan advance, int? total = null)
        {
            await using var scope = Db.Scope();
            var ctx = scope.ServiceProvider.GetRequiredService<CollectorDbContext>();
            MetadataEvent Event(DateTime at, int? count) => new()
            {
                RawMessage = new RawMessage { CameraId = CameraId, ReceivedAtUtc = at, Format = "xml", Payload = new byte[] { 1 }, PayloadSha256 = Guid.NewGuid().ToString("N"), ParseStatus = ParseStatus.Parsed },
                Kind = MetadataEventKind.Notification, CameraId = CameraId, CaptureSessionId = _session, ReceivedAtUtc = at, CameraTimeUtc = at, Topic = "t",
                Operation = PropertyOperation.Changed, AnalyticsDevice = 1, ScenarioKey = "1", AnalyticsEventType = count is null ? "EventInterval" : "",
                Items = count is null ? new() : new() { new MetadataEventItem { Group = MessageItemGroup.Data, Name = "total", Value = $"{count}" } }
            };
            if (total is not null)
                ctx.MetadataEvents.Add(Event(Time.Now, total));
            for (var at = Time.Now; at <= Time.Now + advance; at = at.AddMinutes(1))
                ctx.MetadataEvents.Add(Event(at, null));
            await ctx.SaveChangesAsync();
            Time.Now += advance;
            Connect(true);
        }

        public async Task<T> UseAsync<T>(Func<IRecordingTriggerService, Task<T>> action)
        {
            await using var scope = Db.Scope();
            return await action(scope.ServiceProvider.GetRequiredService<IRecordingTriggerService>());
        }

        public Task RunAsync() => UseAsync(async s => { await s.RunOnceAsync(); return true; });
        public async Task<DockRecordingView> D01Async() => (await UseAsync(s => s.GetAsync())).Docks.Single(d => d.DockCode == "D01");
        public Task<RecordingOverview> ConfigureAsync(bool enabled = true, int port = 3, string dock = "d01") =>
            UseAsync(s => s.UpdateAsync(dock, new RecordingTriggerOptions(CameraId, port, enabled)));

        /// <summary>Roda um ciclo e devolve só as chamadas novas à câmera.</summary>
        public async Task<string[]> CallsAsync()
        {
            var before = Camera.VirtualInputCalls.Count;
            await RunAsync();
            return Camera.VirtualInputCalls.Skip(before).ToArray();
        }

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            await Camera.DisposeAsync();
            _certificate.Dispose();
        }
    }

    [Fact]
    public async Task Without_configuration_never_calls_the_camera()
    {
        await using var site = await Site.StartAsync();
        await site.DockAsync(TimeSpan.FromMinutes(5), total: 1);
        Assert.Empty(await site.CallsAsync());
        var docks = (await site.UseAsync(s => s.GetAsync())).Docks;
        Assert.Equal(new[] { "D01", "D02" }, docks.Select(d => d.DockCode));
        Assert.All(docks, d => Assert.Equal(RecordingTriggerState.Disabled, d.State));
        Assert.True(docks[0].Occupied);
    }

    [Fact]
    public async Task Input_stays_on_during_the_stay_and_goes_off_when_it_ends()
    {
        await using var site = await Site.StartAsync();
        await site.ConfigureAsync();
        await site.DockAsync(TimeSpan.FromMinutes(1), total: 0);
        Assert.Empty(await site.CallsAsync());
        Assert.Equal(RecordingTriggerState.Idle, (await site.D01Async()).State);

        await site.DockAsync(TimeSpan.FromSeconds(20), total: 1);
        Assert.Empty(await site.CallsAsync());                                  // abaixo de 30 s a doca ainda é livre
        await site.DockAsync(TimeSpan.FromSeconds(15));
        var started = site.Time.Now;
        Assert.Equal(new[] { "activate:3:90" }, await site.CallsAsync());       // liga com prazo: sem o coletor, desliga sozinha
        var view = await site.D01Async();
        Assert.Equal((RecordingTriggerState.Active, started, true), (view.State, view.ActiveSinceUtc, view.Occupied));

        await site.DockAsync(TimeSpan.FromSeconds(10));
        Assert.Empty(await site.CallsAsync());                                  // ainda dentro do intervalo de religação
        await site.DockAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(new[] { "activate:3:90" }, await site.CallsAsync());       // religa: o prazo recomeça
        Assert.Equal(started, (await site.D01Async()).ActiveSinceUtc);

        // Queda de detecção dentro da tolerância: a permanência continua e a entrada segue ligada.
        await site.DockAsync(TimeSpan.FromSeconds(40), total: 0);
        Assert.Equal(new[] { "activate:3:90" }, await site.CallsAsync());
        await site.DockAsync(TimeSpan.FromSeconds(5), total: 1);

        // Saída confirmada depois da tolerância: desliga na hora.
        await site.DockAsync(TimeSpan.FromMinutes(2), total: 0);
        Assert.Equal(new[] { "deactivate:3" }, await site.CallsAsync());
        Assert.Empty(site.Camera.VirtualInputs);
        view = await site.D01Async();
        Assert.Equal((RecordingTriggerState.Idle, null, false), (view.State, view.ActiveSinceUtc, view.Occupied));
        Assert.Empty(await site.CallsAsync());
    }

    [Fact]
    public async Task Turning_off_or_removing_the_signal_turns_the_input_off()
    {
        await using var site = await Site.StartAsync();
        await site.ConfigureAsync();
        await site.DockAsync(TimeSpan.FromMinutes(1), total: 1);
        Assert.Equal(new[] { "activate:3:90" }, await site.CallsAsync());

        await site.ConfigureAsync(enabled: false);
        Assert.Equal("deactivate:3", site.Camera.VirtualInputCalls[^1]);
        Assert.Equal(RecordingTriggerState.Disabled, (await site.D01Async()).State);

        // Trocar a entrada com a doca ocupada: desliga a antiga e liga a nova.
        await site.ConfigureAsync(port: 3);
        var before = site.Camera.VirtualInputCalls.Count;
        await site.ConfigureAsync(port: 5);
        Assert.Equal(new[] { "deactivate:3", "activate:5:90" }, site.Camera.VirtualInputCalls.Skip(before));

        await site.UseAsync(s => s.RemoveAsync("D01"));
        Assert.Equal("deactivate:5", site.Camera.VirtualInputCalls[^1]);
        Assert.Empty(site.Camera.VirtualInputs);
        Assert.Null((await site.D01Async()).Options);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => site.UseAsync(s => s.RemoveAsync("D01")));
    }

    [Fact]
    public async Task Without_data_from_the_dock_the_input_is_left_to_expire()
    {
        await using var site = await Site.StartAsync();
        await site.ConfigureAsync();
        await site.DockAsync(TimeSpan.FromMinutes(1), total: 1);
        Assert.Equal(new[] { "activate:3:90" }, await site.CallsAsync());

        // Coleta desconectada: não se sabe se o caminhão saiu. Não desliga nem religa; a câmera desliga ao fim do prazo.
        site.Connect(false);
        site.Time.Now += TimeSpan.FromMinutes(2);
        Assert.Empty(await site.CallsAsync());
        var view = await site.D01Async();
        Assert.Equal(("Sem dados", RecordingTriggerState.Idle), (view.Situation, view.State));
    }

    [Fact]
    public async Task Camera_failures_are_shown_and_retried_with_backoff()
    {
        await using var site = await Site.StartAsync();
        await site.ConfigureAsync();
        site.Camera.VirtualInputFailure = 404;
        await site.DockAsync(TimeSpan.FromMinutes(1), total: 1);
        Assert.Empty(await site.CallsAsync());
        var view = await site.D01Async();
        Assert.Equal(RecordingTriggerState.Failed, view.State);
        Assert.Contains("não tem entradas virtuais", view.LastError);
        Assert.Equal(site.Time.Now.AddSeconds(60), view.NextAttemptUtc);

        site.Camera.VirtualInputFailure = null;
        await site.DockAsync(TimeSpan.FromSeconds(30));
        Assert.Empty(await site.CallsAsync());                                  // ainda no recuo
        await site.DockAsync(TimeSpan.FromSeconds(31));
        Assert.Equal(new[] { "activate:3:90" }, await site.CallsAsync());
        Assert.Equal((RecordingTriggerState.Active, null), ((await site.D01Async()).State, (await site.D01Async()).LastError));
    }

    [Fact]
    public async Task Input_the_camera_does_not_have_is_reported()
    {
        await using var site = await Site.StartAsync();
        site.Camera.VirtualInputCount = 2;
        await site.ConfigureAsync(port: 3);
        await site.DockAsync(TimeSpan.FromMinutes(1), total: 1);
        await site.RunAsync();
        var view = await site.D01Async();
        Assert.Equal(RecordingTriggerState.Failed, view.State);
        Assert.Contains("Invalid port number", view.LastError);
    }

    [Fact]
    public async Task Test_turns_the_input_on_for_a_few_seconds_even_when_the_signal_is_off()
    {
        await using var site = await Site.StartAsync();
        await site.ConfigureAsync(enabled: false);
        await site.DockAsync(TimeSpan.FromMinutes(1), total: 0);
        var overview = await site.UseAsync(s => s.TestAsync("d01"));
        Assert.Equal(new[] { "activate:3:10" }, site.Camera.VirtualInputCalls);
        var view = overview.Docks.Single(d => d.DockCode == "D01");
        Assert.Equal((RecordingTriggerState.Active, site.Time.Now.AddSeconds(10)), (view.State, view.TestUntilUtc));
        Assert.Empty(await site.CallsAsync());                                  // o ciclo não interrompe o teste
        site.Time.Now += TimeSpan.FromSeconds(11);
        Assert.Equal(RecordingTriggerState.Disabled, (await site.D01Async()).State);

        site.Camera.VirtualInputFailure = 403;
        Assert.Contains("perfil Operador", (await Assert.ThrowsAsync<RecordingTriggerException>(() => site.UseAsync(s => s.TestAsync("D01")))).Message);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => site.UseAsync(s => s.TestAsync("D02")));
    }

    [Fact]
    public async Task Configuration_is_validated()
    {
        await using var site = await Site.StartAsync();
        Assert.Contains("entre 1 e 64", (await Assert.ThrowsAsync<ArgumentException>(() => site.ConfigureAsync(port: 0))).Message);
        Assert.Contains("entre 1 e 64", (await Assert.ThrowsAsync<ArgumentException>(() => site.ConfigureAsync(port: 65))).Message);
        Assert.Contains("não tem cenário vinculado", (await Assert.ThrowsAsync<ArgumentException>(() => site.ConfigureAsync(dock: "D99"))).Message);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => site.UseAsync(s => s.UpdateAsync("D01", new RecordingTriggerOptions(999, 1, true))));
        await site.ConfigureAsync(port: 3);
        Assert.Contains("já é usada por outra doca", (await Assert.ThrowsAsync<ArgumentException>(() => site.ConfigureAsync(port: 3, dock: "D02"))).Message);
        var overview = await site.ConfigureAsync(port: 4, dock: "D02");
        Assert.Equal(new[] { 3, 4 }, overview.Docks.Select(d => d.Options!.Port));
        Assert.Equal((90, 20, 10), (overview.HoldSeconds, overview.RefreshIntervalSeconds, overview.TestSeconds));
        Assert.Equal("Doca 1", Assert.Single(overview.Cameras).Name);
    }

    [Fact]
    public async Task Api_exposes_the_recording_signal()
    {
        await using var host = await ApiHost.StartAsync();
        Assert.Contains("\"docks\":[]", await (await host.Client.GetAsync("/api/recording")).Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await host.Client.PutAsJsonAsync("/api/recording/docks/D01", new { cameraId = 1, port = 0, enabled = true })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.PutAsJsonAsync("/api/recording/docks/D01", new { cameraId = 1, port = 1, enabled = true })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.PostAsync("/api/recording/docks/D01/test", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.DeleteAsync("/api/recording/docks/D01")).StatusCode);
    }
}
