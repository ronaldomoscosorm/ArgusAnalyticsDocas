using System.Net;
using Microsoft.Extensions.DependencyInjection;
using RMTecnologia.ArgusMetadataCollector.Core;
using RMTecnologia.ArgusMetadataCollector.Core.Capture;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Docks;
using RMTecnologia.ArgusMetadataCollector.Core.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Overlay;
using RMTecnologia.ArgusMetadataCollector.Core.Security;
using RMTecnologia.ArgusMetadataCollector.Core.Services;
using RMTecnologia.ArgusMetadataCollector.Core.Signals;
using RMTecnologia.ArgusMetadataCollector.Tests.Fakes;
using Xunit;

namespace RMTecnologia.ArgusMetadataCollector.Tests;

public class SignalTests
{
    private static readonly DateTime Noon = new(2026, 12, 12, 15, 0, 0, DateTimeKind.Utc);

    private sealed class ManualTime : TimeProvider
    {
        public DateTime Now { get; set; } = Noon;
        public override DateTimeOffset GetUtcNow() => new(Now, TimeSpan.Zero);
    }

    /// <summary>Banco, câmera da doca e sinalizador simulados, relógio manual.</summary>
    private sealed class Site : IAsyncDisposable
    {
        private readonly System.Security.Cryptography.X509Certificates.X509Certificate2 _certificate = TestCertificates.CreateServer(ip: IPAddress.Loopback);
        private int _session;

        public TestDatabase Db { get; private set; } = null!;
        public ManualTime Time { get; } = new();
        public int CameraId { get; private set; }
        public FakeAxisHttpsCamera Camera { get; private set; } = null!;
        public int DeviceId { get; private set; }
        public FakeAxisHttpsCamera Device { get; private set; } = null!;
        public List<FakeAxisHttpsCamera> Extra { get; } = new();

        public static async Task<Site> StartAsync()
        {
            var site = new Site();
            // Tolerância fixa em 30 s: os tempos destes testes foram escritos para ela e não dependem do padrão do coletor.
            site.Db = await TestDatabase.CreateAsync(new Dictionary<string, string?> { ["DockStays:GapToleranceSeconds"] = "30" },
                s => s.AddSingleton<TimeProvider>(site.Time));
            (site.CameraId, site.Camera) = await site.AddAsync("Doca 1", session: true);
            (site.DeviceId, site.Device) = await site.AddAsync("D4200 doca 1", session: false, DeviceKind.Signal);
            await using var scope = site.Db.Scope();
            await scope.ServiceProvider.GetRequiredService<IDockMappingService>().CreateAsync(site.CameraId, "1", "D01", Noon.AddDays(-1), null);
            return site;
        }

        public async Task<(int, FakeAxisHttpsCamera)> AddAsync(string name, bool session, DeviceKind kind = DeviceKind.Camera)
        {
            var device = await FakeAxisHttpsCamera.StartAsync(_certificate);
            Extra.Add(device);
            await using var scope = Db.Scope();
            var ctx = scope.ServiceProvider.GetRequiredService<CollectorDbContext>();
            var camera = new Camera { Name = name, Host = "127.0.0.1", RtspPort = 554, HttpsPort = device.Port, IgnoreCertificateValidation = true, Kind = kind };
            ctx.Cameras.Add(camera);
            await ctx.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<ICredentialStore>().SetAsync(camera.Id, FakeAxisHttpsCamera.UserName, FakeAxisHttpsCamera.Password);
            if (session)
            {
                var s = new CaptureSession { CameraId = camera.Id, Profile = "Operacional", DurationMode = CaptureDurationMode.Continuous, State = CaptureSessionState.Running, CreatedAtUtc = Noon };
                ctx.CaptureSessions.Add(s);
                await ctx.SaveChangesAsync();
                _session = s.Id;
                Connect(true);
            }
            return (camera.Id, device);
        }

        public void Connect(bool connected) => Db.Provider.GetRequiredService<ICaptureMonitor>()
            .Update(_session, s => s with { Connected = connected, LastVerifiedAtUtc = Time.Now });

        /// <summary>Avança o relógio com o resumo por minuto da câmera; com <paramref name="total"/>, publica a ocupação no início.</summary>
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
        }

        public async Task<T> UseAsync<T>(Func<ISignalService, Task<T>> action)
        {
            await using var scope = Db.Scope();
            return await action(scope.ServiceProvider.GetRequiredService<ISignalService>());
        }

        public Task RunAsync() => UseAsync(async s => { await s.RunOnceAsync(); return true; });
        public Task<SignalOverview> GetAsync() => UseAsync(s => s.GetAsync());

        public Task<SignalOverview> ConfigureAsync(bool enabled = true, string? noData = "Verde fixo", Dictionary<string, string>? levels = null) =>
            UseAsync(s => s.UpdateAsync("d01", new SignalOptions(DeviceId, enabled, "Verde fixo", noData, levels ?? new Dictionary<string, string>())));

        public async Task ExpectLitAsync(params string[] profiles)
        {
            await RunAsync();
            Assert.Equal(profiles.OrderBy(p => p), Device.ActiveProfiles.OrderBy(p => p));
        }

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            foreach (var device in Extra)
                await device.DisposeAsync();
            _certificate.Dispose();
        }
    }

    [Fact]
    public async Task Without_configuration_never_calls_the_device()
    {
        await using var site = await Site.StartAsync();
        await site.DockAsync(TimeSpan.FromMinutes(5), total: 1);
        await site.RunAsync();
        Assert.Empty(site.Device.SirenCalls);
        var dock = Assert.Single((await site.GetAsync()).Docks);
        Assert.Equal(("D01", "Amarelo", null), (dock.DockCode, dock.Situation, dock.Options));
    }

    [Fact]
    public async Task Light_follows_the_stay_level_with_only_one_profile_lit()
    {
        await using var site = await Site.StartAsync();
        await site.ConfigureAsync();

        await site.ExpectLitAsync("Verde fixo");                    // Sem dados ainda: verde, como escolhido.
        await site.DockAsync(TimeSpan.FromMinutes(1), total: 0);
        await site.ExpectLitAsync("Verde fixo");
        await site.DockAsync(TimeSpan.FromSeconds(20), total: 1);
        await site.ExpectLitAsync("Verde fixo");                    // Abaixo de 30 s a doca ainda é livre.
        await site.DockAsync(TimeSpan.FromSeconds(10));
        await site.ExpectLitAsync("Amarelo fixo");
        await site.DockAsync(TimeSpan.FromMinutes(41));
        await site.ExpectLitAsync("Laranja fixo");
        await site.DockAsync(TimeSpan.FromMinutes(15));
        await site.ExpectLitAsync("Vermelho fixo");
        await site.DockAsync(TimeSpan.FromMinutes(15));
        await site.ExpectLitAsync("Roxo fixo");

        var view = Assert.Single((await site.GetAsync()).Docks);
        Assert.Equal(("Roxo", "Roxo fixo", "Roxo fixo", SignalState.Updated), (view.Situation, view.DesiredProfile, view.AppliedProfile, view.State));

        // Saída confirmada depois da tolerância: volta ao verde e o roxo é apagado.
        await site.DockAsync(TimeSpan.FromSeconds(20), total: 0);
        await site.DockAsync(TimeSpan.FromSeconds(20));
        await site.ExpectLitAsync("Verde fixo");
        Assert.Contains("stop:Roxo fixo", site.Device.SirenCalls);
    }

    [Fact]
    public async Task Sends_only_on_change_and_relights_after_a_device_reboot()
    {
        await using var site = await Site.StartAsync();
        await site.ConfigureAsync();
        await site.DockAsync(TimeSpan.FromMinutes(1), total: 0);
        await site.ExpectLitAsync("Verde fixo");

        var calls = site.Device.SirenCalls.Count;
        site.Time.Now += TimeSpan.FromSeconds(10);
        await site.RunAsync();
        Assert.Equal(calls, site.Device.SirenCalls.Count);

        site.Device.ActiveProfiles.Clear();                          // Aparelho reiniciado.
        site.Time.Now += TimeSpan.FromSeconds(55);
        await site.ExpectLitAsync("Verde fixo");
        Assert.Equal("start:Verde fixo", site.Device.SirenCalls[^1]);
    }

    [Fact]
    public async Task No_data_disabled_dock_and_disabled_signal()
    {
        await using var site = await Site.StartAsync();
        await site.ConfigureAsync(noData: null);
        await site.ExpectLitAsync();                                 // Sem dados e sem perfil: apagado.
        await site.DockAsync(TimeSpan.FromMinutes(5), total: 1);
        await site.ExpectLitAsync("Amarelo fixo");

        site.Connect(false);
        site.Time.Now += TimeSpan.FromSeconds(40);
        await site.ExpectLitAsync();
        site.Connect(true);
        await site.DockAsync(TimeSpan.FromMinutes(1), total: 0);
        await site.ExpectLitAsync("Verde fixo");

        await using (var scope = site.Db.Scope())
            await scope.ServiceProvider.GetRequiredService<IDockMappingService>().SetDockEnabledAsync("D01", false);
        site.Time.Now += TimeSpan.FromSeconds(10);
        await site.ExpectLitAsync();
        Assert.Equal("Desativada", Assert.Single((await site.GetAsync()).Docks).Situation);

        await using (var scope = site.Db.Scope())
            await scope.ServiceProvider.GetRequiredService<IDockMappingService>().SetDockEnabledAsync("D01", true);
        site.Time.Now += TimeSpan.FromSeconds(10);
        await site.ExpectLitAsync("Verde fixo");

        // Desligado: só é removido depois de o coletor apagar a luz.
        await site.ConfigureAsync(enabled: false);
        await Assert.ThrowsAsync<BusinessRuleException>(() => site.UseAsync(s => s.RemoveAsync("D01")));
        await site.ExpectLitAsync();
        Assert.Null(Assert.Single((await site.GetAsync()).Docks).AppliedProfile);
        var removed = await site.UseAsync(s => s.RemoveAsync("D01"));
        Assert.Null(Assert.Single(removed.Docks).Options);
    }

    [Fact]
    public async Task Custom_profiles_per_level_and_test_reports_missing_profiles()
    {
        await using var site = await Site.StartAsync();
        site.Device.SirenProfiles.Add("Amarelo piscando");
        await site.ConfigureAsync(levels: new() { ["Amarelo"] = "Amarelo piscando" });
        await site.DockAsync(TimeSpan.FromMinutes(5), total: 1);
        await site.ExpectLitAsync("Amarelo piscando");
        Assert.Contains("aceitou o perfil \"Amarelo piscando\"", await site.UseAsync(s => s.TestAsync("D01")));

        site.Device.SirenProfiles.Remove("Roxo fixo");
        var ex = await Assert.ThrowsAsync<SignalException>(() => site.UseAsync(s => s.TestAsync("D01")));
        Assert.Contains("\"Roxo fixo\"", ex.Message);
        Assert.Equal(new[] { "Verde fixo", "Amarelo fixo", "Laranja fixo", "Vermelho fixo", "Amarelo piscando" },
            await site.UseAsync(s => s.ListProfilesAsync(site.DeviceId)));
    }

    [Fact]
    public async Task Device_without_permission_backs_off_and_recovers()
    {
        await using var site = await Site.StartAsync();
        await site.ConfigureAsync();
        site.Device.SirenFailure = 403;
        await site.RunAsync();
        var view = Assert.Single((await site.GetAsync()).Docks);
        Assert.Equal(SignalState.Failed, view.State);
        Assert.Contains("Operador", view.LastError);
        Assert.Equal(site.Time.Now.AddSeconds(60), view.NextAttemptUtc);

        site.Device.SirenFailure = null;
        site.Time.Now += TimeSpan.FromSeconds(30);
        await site.RunAsync();
        Assert.Empty(site.Device.ActiveProfiles);                    // Ainda esperando a nova tentativa.
        site.Time.Now += TimeSpan.FromSeconds(31);
        await site.ExpectLitAsync("Verde fixo");
        Assert.Equal(SignalState.Updated, Assert.Single((await site.GetAsync()).Docks).State);
    }

    [Fact]
    public async Task Color_test_lights_each_profile_in_turn_and_returns_to_the_real_color()
    {
        await using var site = await Site.StartAsync();
        site.Device.SirenProfiles.Add("Branco piscando");
        await site.ConfigureAsync(noData: "Branco piscando");
        await site.DockAsync(TimeSpan.FromMinutes(5), total: 1);
        await site.ExpectLitAsync("Amarelo fixo");

        var started = await site.UseAsync(s => s.StartDemoAsync("d01"));
        var demo = Assert.Single(started.Docks).Demo!;
        Assert.Equal(new[] { "Verde fixo", "Amarelo fixo", "Laranja fixo", "Vermelho fixo", "Roxo fixo", "Branco piscando" }, demo.Profiles);
        Assert.Equal(("Verde fixo", 1, 6), (demo.Profile, demo.Step, demo.Steps));
        Assert.Equal(new[] { "Verde fixo" }, site.Device.ActiveProfiles);   // Primeira cor acesa já no início.

        foreach (var (profile, step) in new[] { ("Amarelo fixo", 2), ("Laranja fixo", 3), ("Vermelho fixo", 4), ("Roxo fixo", 5), ("Branco piscando", 6) })
        {
            site.Time.Now += TimeSpan.FromSeconds(5);
            await site.ExpectLitAsync(profile);
            Assert.Equal(step, Assert.Single((await site.GetAsync()).Docks).Demo!.Step);
        }

        site.Time.Now += TimeSpan.FromSeconds(5);
        await site.ExpectLitAsync("Amarelo fixo");                          // Fim do teste: cor real da doca.
        var after = Assert.Single((await site.GetAsync()).Docks);
        Assert.Null(after.Demo);
        Assert.Equal(("Amarelo fixo", SignalState.Updated), (after.AppliedProfile, after.State));
    }

    [Fact]
    public async Task Color_test_can_be_stopped_works_while_disabled_and_requires_every_profile()
    {
        await using var site = await Site.StartAsync();
        await site.ConfigureAsync(enabled: false);
        await site.RunAsync();
        Assert.Empty(site.Device.SirenCalls);

        await site.UseAsync(s => s.StartDemoAsync("D01"));
        Assert.Equal(new[] { "Verde fixo" }, site.Device.ActiveProfiles);
        site.Time.Now += TimeSpan.FromSeconds(6);
        await site.ExpectLitAsync("Amarelo fixo");

        var stopped = await site.UseAsync(s => s.StopDemoAsync("D01"));
        Assert.Null(Assert.Single(stopped.Docks).Demo);
        Assert.Empty(site.Device.ActiveProfiles);                           // Desligado: volta a ficar apagado.
        Assert.Equal(SignalState.Disabled, Assert.Single(stopped.Docks).State);

        site.Device.SirenProfiles.Remove("Laranja fixo");
        var ex = await Assert.ThrowsAsync<SignalException>(() => site.UseAsync(s => s.StartDemoAsync("D01")));
        Assert.Contains("\"Laranja fixo\"", ex.Message);
        Assert.Null(Assert.Single((await site.GetAsync()).Docks).Demo);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => site.UseAsync(s => s.StartDemoAsync("D02")));
    }

    [Fact]
    public async Task User_without_permission_gets_a_clear_message()
    {
        await using var site = await Site.StartAsync();
        await site.ConfigureAsync();
        site.Device.SirenUnauthorized.Add("getProfiles");
        var ex = await Assert.ThrowsAsync<SignalException>(() => site.UseAsync(s => s.ListProfilesAsync(site.DeviceId)));
        Assert.Contains("não tem permissão para getProfiles", ex.Message);
        Assert.True(ex.NeedsAttention);

        site.Device.SirenUnauthorized.Add("start");
        await site.RunAsync();
        var view = Assert.Single((await site.GetAsync()).Docks);
        Assert.Equal(SignalState.Failed, view.State);
        Assert.Contains("não tem permissão para start", view.LastError);
        Assert.Equal(site.Time.Now.AddSeconds(60), view.NextAttemptUtc);
    }

    [Fact]
    public async Task Signal_kind_keeps_the_device_out_of_camera_features()
    {
        await using var site = await Site.StartAsync();
        await using var scope = site.Db.Scope();
        var sp = scope.ServiceProvider;

        // Sinalizador: sem coleta, sem vínculo de doca, fora do overlay e com o teste RTSP marcado como não aplicável.
        await Assert.ThrowsAsync<BusinessRuleException>(() => sp.GetRequiredService<ICaptureSessionService>().StartAsync(new StartCaptureRequest
        {
            CameraId = site.DeviceId, Profile = "Operacional", DurationMode = CaptureDurationMode.Continuous
        }));
        await Assert.ThrowsAsync<BusinessRuleException>(() => sp.GetRequiredService<IDockMappingService>().CreateAsync(site.DeviceId, "1", "D02", Noon, null));
        Assert.DoesNotContain((await sp.GetRequiredService<IOverlayService>().GetAsync()).Cameras, c => c.CameraId == site.DeviceId);
        var rtsp = await sp.GetRequiredService<ICameraService>().TestRtspAsync(site.DeviceId);
        Assert.Equal(TestStepStatus.NotTested, rtsp.Network);
        Assert.Contains("Não se aplica", rtsp.Message);

        // Só sinalizadores podem ser escolhidos; a câmera da doca não.
        Assert.Equal(new[] { site.DeviceId }, (await site.GetAsync()).Devices.Select(d => d.CameraId));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            site.UseAsync(s => s.UpdateAsync("D01", new SignalOptions(site.CameraId, true, "Verde fixo", null, new Dictionary<string, string>()))));
    }

    [Fact]
    public async Task Changing_the_kind_respects_what_the_device_is_used_for()
    {
        await using var site = await Site.StartAsync();
        var (legacy, _) = await site.AddAsync("D4200 antigo", session: false);
        await using var scope = site.Db.Scope();
        var cameras = scope.ServiceProvider.GetRequiredService<ICameraService>();

        // Câmera com coleta e vínculo de doca não vira sinalizador.
        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() => cameras.SetKindAsync(site.CameraId, DeviceKind.Signal));
        Assert.Contains("coleta em andamento", ex.Message);

        // Aparelho cadastrado como câmera e já usado em Sinalizadores continua aceito; virar sinalizador é permitido.
        await using (var seed = site.Db.Scope())
        {
            var ctx = seed.ServiceProvider.GetRequiredService<CollectorDbContext>();
            ctx.DockSignals.Add(new DockSignal { DockCode = "D01", CameraId = legacy, Enabled = false, UpdatedAtUtc = Noon });
            await ctx.SaveChangesAsync();
        }
        await site.UseAsync(s => s.UpdateAsync("D01", new SignalOptions(legacy, false, "Verde fixo", null, new Dictionary<string, string>())));
        Assert.Equal(DeviceKind.Signal, (await cameras.SetKindAsync(legacy, DeviceKind.Signal)).Kind);

        // Em uso por uma doca, não volta a ser câmera.
        ex = await Assert.ThrowsAsync<BusinessRuleException>(() => cameras.SetKindAsync(legacy, DeviceKind.Camera));
        Assert.Contains("D01", ex.Message);
        Assert.Equal(DeviceKind.Signal, (await cameras.GetAsync(legacy))!.Kind);
    }

    [Fact]
    public async Task Rejects_unknown_dock_device_and_level()
    {
        await using var site = await Site.StartAsync();
        await Assert.ThrowsAsync<ArgumentException>(() =>
            site.UseAsync(s => s.UpdateAsync("D99", new SignalOptions(site.DeviceId, true, "Verde fixo", null, new Dictionary<string, string>()))));
        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            site.UseAsync(s => s.UpdateAsync("D01", new SignalOptions(999, true, "Verde fixo", null, new Dictionary<string, string>()))));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            site.UseAsync(s => s.UpdateAsync("D01", new SignalOptions(site.DeviceId, true, "Verde fixo", null, new Dictionary<string, string> { ["Azul"] = "Azul fixo" }))));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            site.UseAsync(s => s.UpdateAsync("D01", new SignalOptions(site.DeviceId, true, " ", null, new Dictionary<string, string>()))));
    }

    [Fact]
    public void Plan_maps_situations_to_profiles()
    {
        var signal = new DockSignal { Enabled = true, FreeProfile = "Verde fixo", NoDataProfile = "Verde fixo", LevelProfiles = """{"laranja":"Laranja piscando"}""" };
        Assert.Equal("Verde fixo", SignalPlan.DesiredProfile(signal, null));
        Assert.Equal("Verde fixo", SignalPlan.DesiredProfile(signal, DockNow.NoData));
        Assert.Null(SignalPlan.DesiredProfile(signal, DockNow.NoData with { Enabled = false }));
        Assert.Equal("Verde fixo", SignalPlan.DesiredProfile(signal, new DockNow(true, true, null, null)));
        Assert.Equal("Amarelo fixo", SignalPlan.DesiredProfile(signal, new DockNow(true, true, "Amarelo", TimeSpan.FromMinutes(1))));
        Assert.Equal("Laranja piscando", SignalPlan.DesiredProfile(signal, new DockNow(true, true, "Laranja", TimeSpan.FromMinutes(45))));
        Assert.Null(SignalPlan.DesiredProfile(Disabled(signal), new DockNow(true, true, null, null)));
        Assert.Equal(new[] { "Amarelo fixo", "Laranja piscando", "Roxo fixo", "Verde fixo", "Vermelho fixo" },
            SignalPlan.ManagedProfiles(signal, new[] { "Amarelo", "Laranja", "Vermelho", "Roxo" }).OrderBy(p => p));
    }

    private static DockSignal Disabled(DockSignal signal) => new()
    {
        Enabled = false, FreeProfile = signal.FreeProfile, NoDataProfile = signal.NoDataProfile, LevelProfiles = signal.LevelProfiles
    };
}
