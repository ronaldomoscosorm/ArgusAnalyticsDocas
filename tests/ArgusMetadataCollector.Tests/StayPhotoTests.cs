using System.Net;
using Npgsql;
using RMTecnologia.ArgusMetadataCollector.Core.Replication;
using SkiaSharp;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RMTecnologia.ArgusMetadataCollector.Core.Capture;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Docks;
using RMTecnologia.ArgusMetadataCollector.Core.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Photos;
using RMTecnologia.ArgusMetadataCollector.Core.Security;
using RMTecnologia.ArgusMetadataCollector.Tests.Fakes;
using Xunit;

namespace RMTecnologia.ArgusMetadataCollector.Tests;

public class StayPhotoTests
{
    private static readonly DateTime Noon = new(2026, 12, 21, 15, 0, 0, DateTimeKind.Utc);
    private static readonly StayPhotoSettings Defaults = new();

    // ---------- Regras (sem banco nem câmera) ----------

    private static DockSample S(double seconds, int count) => new(Noon.AddSeconds(seconds), "1", count);

    [Fact]
    public void Short_drops_are_not_suspicious_but_a_long_gap_below_the_tolerance_is()
    {
        var samples = new[] { S(0, 1), S(100, 0), S(105, 1), S(300, 0), S(359, 1), S(600, 0) };
        var found = StayPhotoAnalyzer.FindSuspicions(samples, Noon, Noon.AddSeconds(600), Defaults);
        var only = Assert.Single(found);
        Assert.Equal((Noon.AddSeconds(300), Noon.AddSeconds(359), 59d), (only.FromUtc, only.ToUtc, only.LongestGapSeconds));
        // 12:00 em Brasília (UTC-3).
        Assert.Equal("12:05:00 · vaga vazia por 59 s, 1 queda", only.Describe());
    }

    [Fact]
    public void Many_drops_in_a_window_and_two_vehicles_are_suspicious()
    {
        var samples = new List<DockSample> { S(0, 1) };
        for (var i = 0; i < 22; i++)
        {
            samples.Add(S(1000 + i * 10, 0));
            samples.Add(S(1002 + i * 10, 1));
        }
        samples.Add(S(2000, 2));
        samples.Add(S(2001, 1));
        samples.Add(S(3000, 0));
        var found = StayPhotoAnalyzer.FindSuspicions(samples, Noon, Noon.AddSeconds(3000), Defaults);
        Assert.Equal(2, found.Count);
        Assert.Equal((Noon.AddSeconds(1000), 22, false), (found[0].FromUtc, found[0].Drops, found[0].TwoVehicles));
        Assert.True(found[1].TwoVehicles);
        Assert.Contains("2 veículos na área", found[1].Describe());
        // A volta a zero final é a saída, não um momento suspeito.
        Assert.Empty(StayPhotoAnalyzer.FindSuspicions(new[] { S(0, 1), S(500, 0) }, Noon, Noon.AddSeconds(500), Defaults));
    }

    [Fact]
    public void Keeps_at_most_the_strongest_moments_in_time_order()
    {
        var samples = new List<DockSample> { S(0, 1) };
        foreach (var (at, gap) in new[] { (300, 21), (900, 50), (1500, 30), (2100, 45) })
        {
            samples.Add(S(at, 0));
            samples.Add(S(at + gap, 1));
        }
        samples.Add(S(3000, 0));
        var found = StayPhotoAnalyzer.FindSuspicions(samples, Noon, Noon.AddSeconds(3000), Defaults);
        Assert.Equal(new[] { 50d, 30d, 45d }, found.Select(f => f.LongestGapSeconds));
    }

    [Fact]
    public void Chooses_entry_exit_and_the_photos_around_each_suspicious_moment()
    {
        var photos = Enumerable.Range(0, 10).Select(i => new PhotoMoment(i + 1, Noon.AddSeconds(30 + i * 60))).ToList(); // 0:30, 1:30, ... 9:30
        var suspicion = new StaySuspicion(Noon.AddSeconds(250), Noon.AddSeconds(280), 30, 1, false);
        var end = Noon.AddSeconds(500);                                                                                    // saída às 8:20
        var chosen = StayPhotoAnalyzer.Choose(photos, Noon, end, new[] { suspicion });
        Assert.Equal(new[] { (1L, StayPhotoKind.Entry), (4L, StayPhotoKind.Suspect), (6L, StayPhotoKind.Suspect), (8L, StayPhotoKind.Exit) },
            chosen.Select(c => (c.Id, c.Kind)));
        Assert.StartsWith("Antes: ", chosen[1].Note);
        Assert.StartsWith("Depois: ", chosen[2].Note);
        // Todas as fotos depois da saída: nenhuma mostra o caminhão.
        Assert.Empty(StayPhotoAnalyzer.Choose(photos, Noon, Noon.AddSeconds(10), Array.Empty<StaySuspicion>()));
    }

    [Fact]
    public void Snapshot_path_asks_for_resolution_and_compression()
    {
        Assert.Equal("/axis-cgi/jpg/image.cgi?resolution=1280x720&compression=30", AxisSnapshotClient.PathFor("1280x720", 30));
        Assert.Equal("/axis-cgi/jpg/image.cgi?compression=100", AxisSnapshotClient.PathFor(" ", 150));
        Assert.Equal("D_05/2026-12-21/7_150000000.jpg", StayPhotoStore.RelativeName("D/05", 7, Noon));
        var store = new StayPhotoStore(Path.Combine(Path.GetTempPath(), "fotos"));
        Assert.Null(store.FullPath("../fora.jpg"));
    }

    // ---------- Serviço com banco e câmera simulados ----------

    private sealed class ManualTime : TimeProvider
    {
        public DateTime Now { get; set; } = Noon;
        public override DateTimeOffset GetUtcNow() => new(Now, TimeSpan.Zero);
    }

    /// <summary>Claude simulado: devolve a resposta combinada e conta as consultas.</summary>
    private sealed class FakePhotoAi : IPhotoAi
    {
        public PhotoAiAnswer Answer { get; set; } = new(PhotoAiVerdict.Uncertain, "Não dá para saber.");
        public string? KeyProblem { get; set; }
        public List<string> Keys { get; } = new();
        public int Calls;

        public Task<PhotoAiAnswer> CompareAsync(string apiKey, byte[] reference, byte[] current, PhotoRegion region)
        {
            Interlocked.Increment(ref Calls);
            lock (Keys)
                Keys.Add(apiKey);
            return Task.FromResult(Answer);
        }

        public Task<string?> CheckKeyAsync(string apiKey, CancellationToken cancellationToken = default) => Task.FromResult(KeyProblem);

        /// <summary>
        /// Resposta de <see cref="CheckBayAsync"/> (há caminhão na foto?). Nula: responde pela foto, como o Claude real, olhando a vaga da câmera
        /// simulada (a cor do fundo é a vaga vazia).
        /// </summary>
        public PhotoAiAnswer? BayAnswer { get; set; }
        public int BayCalls;

        public Task<PhotoAiAnswer> CheckBayAsync(string apiKey, byte[] photo, PhotoRegion region)
        {
            Interlocked.Increment(ref BayCalls);
            if (BayAnswer is { } answer)
                return Task.FromResult(answer);
            using var bitmap = SKBitmap.Decode(photo);
            var pixel = bitmap.GetPixel(bitmap.Width * 6 / 10, bitmap.Height * 83 / 100);
            var empty = Math.Abs(pixel.Red - 120) + Math.Abs(pixel.Green - 120) + Math.Abs(pixel.Blue - 125) < 30;
            return Task.FromResult(empty ? new PhotoAiAnswer(PhotoAiVerdict.EmptyBay, "Vaga vazia.") : new PhotoAiAnswer(PhotoAiVerdict.TruckInBay, "Caminhão na vaga."));
        }
    }

    /// <summary>Banco e câmera da doca D01 (cenário 1) simulados, com relógio manual.</summary>
    private sealed class Site : IAsyncDisposable
    {
        private readonly System.Security.Cryptography.X509Certificates.X509Certificate2 _certificate = TestCertificates.CreateServer(ip: IPAddress.Loopback);
        private int _session;

        public TestDatabase Db { get; private set; } = null!;
        public ManualTime Time { get; } = new();
        public FakePhotoAi Ai { get; } = new();
        public int CameraId { get; private set; }
        public FakeAxisHttpsCamera Camera { get; private set; } = null!;
        public StayPhotoStore Store => Db.Provider.GetRequiredService<StayPhotoStore>();

        public static async Task<Site> StartAsync()
        {
            var site = new Site();
            site.Db = await TestDatabase.CreateAsync(new Dictionary<string, string?>(), s => s.AddSingleton<TimeProvider>(site.Time).AddSingleton<IPhotoAi>(site.Ai));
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
            site.Connect();
            await scope.ServiceProvider.GetRequiredService<IDockMappingService>().CreateAsync(camera.Id, "1", "D01", Noon.AddDays(-1), null);
            return site;
        }

        public void Connect() => Db.Provider.GetRequiredService<ICaptureMonitor>()
            .Update(_session, s => s with { Connected = true, LastVerifiedAtUtc = Time.Now });

        /// <summary>Publica a contagem da D01 agora (opcional) e avança o relógio, com o resumo por minuto da câmera.</summary>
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
            Connect();
        }

        public async Task<T> UseAsync<T>(Func<IStayPhotoService, Task<T>> action)
        {
            await using var scope = Db.Scope();
            return await action(scope.ServiceProvider.GetRequiredService<IStayPhotoService>());
        }

        public Task RunAsync() => UseAsync(async s => { await s.RunOnceAsync(); return true; });
        public async Task<DockPhotoView> D01Async() => (await UseAsync(s => s.GetAsync())).Docks.Single(d => d.DockCode == "D01");
        public Task<PhotoOverview> ConfigureAsync(bool enabled = true, bool autoJoin = false, bool liveCheck = false, bool aiCheck = false, bool cloud = false) =>
            UseAsync(s => s.UpdateAsync("d01", new DockPhotoOptions(CameraId, enabled, null, autoJoin, 0.85, liveCheck, aiCheck, cloud)));

        public async Task<List<StayPhotoSet>> SetsAsync()
        {
            await using var scope = Db.Scope();
            return await scope.ServiceProvider.GetRequiredService<CollectorDbContext>().StayPhotoSets.AsNoTracking().Include(s => s.Photos).Include(s => s.Swaps)
                .OrderBy(s => s.StayStartUtc).ToListAsync();
        }

        /// <summary>Roda um ciclo a cada 10 s, como o worker, ao longo de <paramref name="span"/>.</summary>
        public async Task RunForAsync(TimeSpan span, int? total = null)
        {
            var steps = (int)(span.TotalSeconds / 10);
            for (var i = 0; i < steps; i++)
            {
                await DockAsync(TimeSpan.FromSeconds(10), i == 0 ? total : null);
                await RunAsync();
            }
        }

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            await Camera.DisposeAsync();
            _certificate.Dispose();
        }
    }

    [Fact]
    public async Task Without_configuration_takes_no_photos()
    {
        await using var site = await Site.StartAsync();
        await site.RunForAsync(TimeSpan.FromMinutes(3), total: 1);
        Assert.Empty(site.Camera.SnapshotCalls);
        Assert.Empty(await site.SetsAsync());
        var d01 = await site.D01Async();
        Assert.Equal((DockPhotoState.Disabled, true), (d01.State, d01.Occupied));
    }

    [Fact]
    public async Task Keeps_entry_exit_and_the_photos_around_a_suspicious_gap()
    {
        await using var site = await Site.StartAsync();
        await site.ConfigureAsync();
        await site.RunForAsync(TimeSpan.FromMinutes(1), total: 0);
        Assert.Equal(DockPhotoState.Idle, (await site.D01Async()).State);

        var arrival = site.Time.Now;
        await site.RunForAsync(TimeSpan.FromSeconds(150), total: 1);           // a de chegada, a de 30 s e depois uma a cada 60 s; as outras ficam na memória
        var d01 = await site.D01Async();
        Assert.Equal((DockPhotoState.Capturing, 4), (d01.State, d01.CurrentPhotos));
        Assert.Equal("?resolution=1280x720&compression=30", site.Camera.SnapshotCalls[0]);

        var gap = site.Time.Now;
        await site.RunForAsync(TimeSpan.FromSeconds(30), total: 0);           // 30 s vazia: abaixo da tolerância, mas suspeito
        site.Camera.SnapshotTruckColor = new SkiaSharp.SKColor(200, 30, 140);  // e a foto mostra outro caminhão
        await site.RunForAsync(TimeSpan.FromSeconds(150), total: 1);
        var leaving = site.Time.Now;
        await site.RunForAsync(TimeSpan.FromSeconds(90), total: 0);           // saída; a doca fica livre 60 s depois
        await site.RunForAsync(TimeSpan.FromSeconds(30));                     // escolha das fotos
        var taken = site.Camera.SnapshotCalls.Count;

        var set = Assert.Single(await site.SetsAsync());
        Assert.NotNull(set.FinalizedAtUtc);
        Assert.Equal((arrival, leaving), (set.StayStartUtc, set.StayEndUtc));
        Assert.True(set.Suspect);
        Assert.Contains("vaga vazia por 30 s", set.Reasons);
        var kept = set.Photos.OrderBy(p => p.CapturedAtUtc).ToList();
        Assert.Equal(new[] { StayPhotoKind.Arriving, StayPhotoKind.Entry, StayPhotoKind.Suspect, StayPhotoKind.Suspect, StayPhotoKind.Exit, StayPhotoKind.Leaving }, kept.Select(p => p.Kind));
        Assert.True(kept[2].CapturedAtUtc <= gap && kept[3].CapturedAtUtc >= gap.AddSeconds(30));
        Assert.True(kept[4].CapturedAtUtc <= leaving);                         // as fotos da tolerância, com a vaga vazia, saem
        Assert.True(taken > kept.Count);

        // Só os arquivos das fotos guardadas continuam na pasta.
        var files = Directory.EnumerateFiles(site.Store.Root, "*.jpg", SearchOption.AllDirectories).Select(Path.GetFileName).OrderBy(f => f).ToList();
        Assert.Equal(kept.Select(p => Path.GetFileName(p.FileName)).OrderBy(f => f), files);
        Assert.NotNull(await site.UseAsync(s => s.PhotoFileAsync(kept[0].Id)));

        var page = await site.UseAsync(s => s.ListAsync(new StayPhotoQuery("d01", null, null, SuspectOnly: true)));
        var item = Assert.Single(page.Items);
        Assert.Equal((true, 6, "Entrando"), (item.Finalized, item.Photos.Count, item.Photos[0].Note));
        Assert.Equal(DockPhotoState.Idle, (await site.D01Async()).State);
    }

    [Fact]
    public async Task A_normal_stay_keeps_arrival_and_departure_photos_and_no_suspicion()
    {
        await using var site = await Site.StartAsync();
        await site.ConfigureAsync();
        await site.RunForAsync(TimeSpan.FromMinutes(6), total: 1);
        await site.RunForAsync(TimeSpan.FromSeconds(120), total: 0);
        var set = Assert.Single(await site.SetsAsync());
        Assert.False(set.Suspect);
        Assert.Equal(new[] { StayPhotoKind.Arriving, StayPhotoKind.Entry, StayPhotoKind.Exit, StayPhotoKind.LastSeen, StayPhotoKind.Leaving }, set.Photos.OrderBy(p => p.CapturedAtUtc).Select(p => p.Kind));
        Assert.Empty((await site.UseAsync(s => s.ListAsync(new StayPhotoQuery(null, null, null, SuspectOnly: true)))).Items);
    }

    [Fact]
    public async Task Camera_failure_is_reported_and_does_not_stop_the_stay()
    {
        await using var site = await Site.StartAsync();
        await site.ConfigureAsync();
        site.Camera.SnapshotFailure = 403;
        await site.RunForAsync(TimeSpan.FromSeconds(60), total: 1);
        var d01 = await site.D01Async();
        Assert.Equal(DockPhotoState.Failed, d01.State);
        Assert.Contains("perfil Visualizador", d01.LastError);
        await Assert.ThrowsAsync<StayPhotoException>(() => site.UseAsync(s => s.TestAsync("D01")));

        site.Camera.SnapshotFailure = null;
        site.Camera.SnapshotTextError = "Error: Invalid resolution";
        await Assert.ThrowsAsync<StayPhotoException>(() => site.UseAsync(s => s.TestAsync("D01")));
        site.Camera.SnapshotTextError = null;
        Assert.Equal(0xFF, (await site.UseAsync(s => s.TestAsync("D01")))[0]);
    }

    [Fact]
    public async Task Configuration_is_validated_and_removal_keeps_the_photos()
    {
        await using var site = await Site.StartAsync();
        await Assert.ThrowsAsync<ArgumentException>(() => site.UseAsync(s => s.UpdateAsync("D99", new DockPhotoOptions(site.CameraId, true))));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => site.UseAsync(s => s.UpdateAsync("D01", new DockPhotoOptions(999, true))));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => site.UseAsync(s => s.TestAsync("D01")));

        await site.ConfigureAsync();
        await site.RunForAsync(TimeSpan.FromMinutes(2), total: 1);
        await site.UseAsync(s => s.RemoveAsync("D01"));
        Assert.Null((await site.D01Async()).Options);
        await site.RunForAsync(TimeSpan.FromSeconds(30));
        var set = Assert.Single(await site.SetsAsync());
        Assert.NotNull(set.FinalizedAtUtc);                                     // encerrada e com as fotos escolhidas
        Assert.NotEmpty(set.Photos);
    }

    [Fact]
    public async Task Photos_older_than_the_retention_are_deleted()
    {
        await using var site = await Site.StartAsync();
        await site.ConfigureAsync();
        await site.RunForAsync(TimeSpan.FromMinutes(3), total: 1);
        await site.RunForAsync(TimeSpan.FromSeconds(120), total: 0);
        Assert.Single(await site.SetsAsync());

        site.Time.Now += TimeSpan.FromDays(31);
        await site.RunAsync();
        Assert.Empty(await site.SetsAsync());
        Assert.Empty(Directory.EnumerateFiles(site.Store.Root, "*.jpg", SearchOption.AllDirectories));
    }

    // ---------- Comparação das fotos e decisões (1.0.28) ----------

    private static readonly SKColor White = new(240, 240, 240);
    private static readonly SKColor Pink = new(200, 30, 140);

    [Fact]
    public void Similarity_is_high_for_the_same_truck_and_low_for_another()
    {
        var white = FakeAxisHttpsCamera.Snapshot(White);
        var whiteAgain = FakeAxisHttpsCamera.Snapshot(new SKColor(235, 236, 238));
        var pink = FakeAxisHttpsCamera.Snapshot(Pink);
        Assert.True(StayPhotoSimilarity.Score(white, whiteAgain, PhotoRegion.Default) >= 0.9);
        Assert.True(StayPhotoSimilarity.Score(white, pink, PhotoRegion.Default) < 0.68);
        Assert.Null(StayPhotoSimilarity.Score(new byte[] { 1, 2, 3 }, white, PhotoRegion.Default));
        var clamped = new PhotoRegion(0.9, 0.5, 0.5, 0.9).Clamp();               // não passa da borda da foto
        Assert.Equal((0.9, 0.5, 0.1, 0.5), (clamped.X, clamped.Y, Math.Round(clamped.Width, 6), Math.Round(clamped.Height, 6)));
        Assert.Null(PhotoRegion.From(0.1, 0.1, null, 0.5));
    }

    /// <summary>Caminhão de 3 min, vaga vazia por 3 min (passa da tolerância) e caminhão de 3 min da cor <paramref name="second"/>.</summary>
    private static async Task TwoStaysAsync(Site site, SKColor second)
    {
        await site.RunForAsync(TimeSpan.FromMinutes(1), total: 0);
        site.Camera.SnapshotTruckColor = White;
        await site.RunForAsync(TimeSpan.FromMinutes(3), total: 1);
        await site.RunForAsync(TimeSpan.FromMinutes(3), total: 0);
        site.Camera.SnapshotTruckColor = second;
        await site.RunForAsync(TimeSpan.FromMinutes(3), total: 1);
        await site.RunForAsync(TimeSpan.FromMinutes(2), total: 0);
    }

    [Fact]
    public async Task Marks_the_same_truck_and_the_administrator_decides()
    {
        await using var site = await Site.StartAsync();
        await site.ConfigureAsync();
        await TwoStaysAsync(site, White);

        var sets = await site.SetsAsync();
        Assert.Equal(2, sets.Count);
        var (first, second) = (sets[0], sets[1]);
        Assert.Null(first.SameTruckScore);
        Assert.Equal(first.Id, second.SameTruckSetId);
        Assert.True(second.SameTruckScore >= 0.68);
        Assert.Equal(first.StayEndUtc, second.PreviousEndUtc);
        Assert.Equal((StayDecision.None, false), (second.Decision, second.DecisionPending));

        var marked = await site.UseAsync(s => s.ListAsync(new StayPhotoQuery(null, null, null, false, Filter: "same")));
        var item = Assert.Single(marked.Items);
        Assert.True(item.CanJoin);
        Assert.Equal(first.Photos.Single(p => p.Kind == StayPhotoKind.Exit).Id, item.SameTruckPhotoId);

        // Sem a conexão com o Supabase, a decisão fica guardada e pendente.
        var joined = await site.UseAsync(s => s.DecideAsync(second.Id, StayDecisionAction.Join));
        Assert.Equal((StayDecision.Joined, false, true), (joined.Decision, joined.DecisionAutomatic, joined.DecisionPending));
        Assert.Contains("Configure a conexão com o Supabase", joined.DecisionError);
        var kept = await site.UseAsync(s => s.DecideAsync(second.Id, StayDecisionAction.KeepSeparate));
        Assert.Equal(StayDecision.KeptSeparate, kept.Decision);
        Assert.Equal(StayDecision.None, (await site.UseAsync(s => s.DecideAsync(second.Id, StayDecisionAction.Undo))).Decision);

        await Assert.ThrowsAsync<ArgumentException>(() => site.UseAsync(s => s.DecideAsync(second.Id, StayDecisionAction.AdjustStart)));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => site.UseAsync(s => s.DecideAsync(999, StayDecisionAction.Join)));
        // A primeira também pode ser juntada à mão, mas não há permanência antes dela.
        await Assert.ThrowsAsync<ArgumentException>(() => site.UseAsync(s => s.DecideAsync(first.Id, StayDecisionAction.Join)));
    }

    [Fact]
    public async Task Another_truck_is_not_marked_and_auto_join_needs_the_option()
    {
        await using (var site = await Site.StartAsync())
        {
            await site.ConfigureAsync(autoJoin: true);
            await TwoStaysAsync(site, Pink);
            var second = (await site.SetsAsync())[1];
            Assert.Null(second.SameTruckScore);
            Assert.Equal(StayDecision.None, second.Decision);
        }
        await using (var site = await Site.StartAsync())
        {
            await site.ConfigureAsync(autoJoin: true);
            await TwoStaysAsync(site, White);
            var second = (await site.SetsAsync())[1];
            Assert.Equal((StayDecision.Joined, true, true), (second.Decision, second.DecisionAutomatic, second.DecisionPending));
            var overview = await site.UseAsync(s => s.GetAsync());
            Assert.Equal((true, 0.85), (overview.Docks.Single(d => d.DockCode == "D01").Options!.AutoJoin, overview.Docks.Single(d => d.DockCode == "D01").Options!.AutoJoinThreshold));
        }
    }

    [Fact]
    public async Task Marks_when_the_truck_was_already_at_the_dock()
    {
        await using var site = await Site.StartAsync();
        await site.ConfigureAsync();
        await site.RunForAsync(TimeSpan.FromMinutes(1), total: 0);
        var seen = site.Time.Now;
        await site.RunForAsync(TimeSpan.FromSeconds(40), total: 1);           // relance de 40 s: não vira permanência
        await site.RunForAsync(TimeSpan.FromMinutes(3), total: 0);
        await site.RunForAsync(TimeSpan.FromMinutes(3), total: 1);
        await site.RunForAsync(TimeSpan.FromMinutes(2), total: 0);

        var sets = await site.SetsAsync();
        Assert.Equal(2, sets.Count);
        Assert.Null(sets[0].Level);                                              // a presença curta guarda a foto, sem permanência
        var stay = sets[1];
        Assert.Equal(seen, stay.AlreadySinceUtc);
        Assert.Equal(sets[0].Photos.Single(p => p.Kind == StayPhotoKind.Entry).Id, stay.AlreadyPhotoId);
        Assert.Null(stay.SameTruckScore);                                        // a anterior não é permanência

        await Assert.ThrowsAsync<ArgumentException>(() => site.UseAsync(s => s.DecideAsync(sets[0].Id, StayDecisionAction.Join)));
        var adjusted = await site.UseAsync(s => s.DecideAsync(stay.Id, StayDecisionAction.AdjustStart));
        Assert.Equal(StayDecision.StartAdjusted, adjusted.Decision);
        var page = await site.UseAsync(s => s.ListAsync(new StayPhotoQuery(null, null, null, false, Filter: "already")));
        Assert.Equal(stay.Id, Assert.Single(page.Items).Id);
        Assert.Equal(2, (await site.UseAsync(s => s.ListAsync(new StayPhotoQuery(null, null, null, false, Filter: "all")))).Total);
    }

    /// <summary>
    /// Presença curta de antes da saída do caminhão anterior não marca "já estava": era o anterior. Caso real da D05 em 22/12/2026:
    /// relances às 13:49 e 13:51, permanência até 13:57 e outro caminhão às 14:07, parecido com o dos relances.
    /// </summary>
    [Fact]
    public async Task A_glance_before_the_previous_truck_left_does_not_mark_already_present()
    {
        await using var site = await Site.StartAsync();
        await site.ConfigureAsync();
        await site.RunForAsync(TimeSpan.FromMinutes(1), total: 0);
        site.Camera.SnapshotTruckColor = Pink;
        await site.RunForAsync(TimeSpan.FromSeconds(40), total: 1);           // relance, antes da permanência seguinte
        await site.RunForAsync(TimeSpan.FromMinutes(2), total: 0);
        site.Camera.SnapshotTruckColor = White;
        await site.RunForAsync(TimeSpan.FromMinutes(3), total: 1);            // caminhão branco
        await site.RunForAsync(TimeSpan.FromMinutes(3), total: 0);
        site.Camera.SnapshotTruckColor = Pink;
        await site.RunForAsync(TimeSpan.FromMinutes(3), total: 1);            // outro caminhão, parecido com o do relance
        await site.RunForAsync(TimeSpan.FromMinutes(2), total: 0);

        var sets = await site.SetsAsync();
        Assert.Equal(3, sets.Count);
        Assert.Null(sets[0].Level);
        Assert.Null(sets[1].AlreadySinceUtc);                                    // relance rosa × caminhão branco: diferentes
        Assert.NotNull(sets[1].Level);
        var last = sets[2];
        Assert.Null(last.AlreadySinceUtc);                                       // o relance é de antes da saída do branco
        Assert.Null(last.SameTruckScore);                                        // branco × rosa: outro caminhão
    }

    // ---------- Conferência por foto antes de liberar a doca (1.0.30) ----------

    /// <summary>Cor do piso na foto simulada: a vaga sem caminhão.</summary>
    private static readonly SKColor EmptyBay = new(120, 120, 125);

    private static async Task<List<DockPresenceProof>> ProofsAsync(Site site)
    {
        await using var scope = site.Db.Scope();
        return await scope.ServiceProvider.GetRequiredService<CollectorDbContext>().DockPresenceProofs.AsNoTracking().OrderBy(p => p.AtUtc).ToListAsync();
    }

    [Fact]
    public async Task Photo_of_the_same_truck_keeps_the_dock_occupied_while_the_camera_misses_it()
    {
        await using var site = await Site.StartAsync();
        await site.ConfigureAsync(liveCheck: true);
        await site.RunForAsync(TimeSpan.FromMinutes(1), total: 0);
        site.Camera.SnapshotTruckColor = White;
        var arrival = site.Time.Now;
        await site.RunForAsync(TimeSpan.FromMinutes(3), total: 1);
        await site.RunForAsync(TimeSpan.FromSeconds(10), total: 0);
        for (var i = 0; i < 24; i++)                                             // 4 min sem detecção: nunca libera
        {
            await site.RunForAsync(TimeSpan.FromSeconds(10));
            Assert.True((await site.D01Async()).Occupied);
        }
        await site.RunForAsync(TimeSpan.FromMinutes(2), total: 1);
        site.Camera.SnapshotTruckColor = EmptyBay;
        var leaving = site.Time.Now;
        await site.RunForAsync(TimeSpan.FromSeconds(60), total: 0);
        await site.RunForAsync(TimeSpan.FromSeconds(10));
        Assert.False((await site.D01Async()).Occupied);                          // com a vaga vazia na foto, libera no prazo de sempre
        await site.RunForAsync(TimeSpan.FromSeconds(30));

        var set = Assert.Single(await site.SetsAsync());
        Assert.Equal((arrival, leaving), (set.StayStartUtc, set.StayEndUtc));
        var proofs = await ProofsAsync(site);
        Assert.True(proofs.Count >= 20);
        Assert.All(proofs, p => Assert.True(p.AtUtc < leaving && p.Score >= 0.85));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Another_truck_or_a_failed_photo_releases_the_dock_as_before(bool anotherTruck)
    {
        await using var site = await Site.StartAsync();
        await site.ConfigureAsync(liveCheck: true);
        await site.RunForAsync(TimeSpan.FromMinutes(1), total: 0);
        site.Camera.SnapshotTruckColor = White;
        await site.RunForAsync(TimeSpan.FromMinutes(3), total: 1);
        var leaving = site.Time.Now;
        if (anotherTruck)
            site.Camera.SnapshotTruckColor = Pink;
        else
            site.Camera.SnapshotFailure = 500;
        await site.RunForAsync(TimeSpan.FromSeconds(60), total: 0);
        await site.RunForAsync(TimeSpan.FromSeconds(10));
        Assert.False((await site.D01Async()).Occupied);
        Assert.Empty(await ProofsAsync(site));
        site.Camera.SnapshotFailure = null;
        await site.RunForAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(leaving, Assert.Single(await site.SetsAsync()).StayEndUtc);
    }

    [Fact]
    public async Task Without_a_photo_of_the_parked_truck_the_dock_is_not_held()
    {
        await using var site = await Site.StartAsync();
        await site.ConfigureAsync(liveCheck: true);
        await site.RunForAsync(TimeSpan.FromMinutes(1), total: 0);
        site.Camera.SnapshotTruckColor = EmptyBay;                               // só uma foto antes da queda: sem par para confirmar
        await site.RunForAsync(TimeSpan.FromSeconds(40), total: 1);
        await site.RunForAsync(TimeSpan.FromSeconds(80), total: 0);
        Assert.Empty(await ProofsAsync(site));
        Assert.False((await site.D01Async()).Occupied);
    }

    /// <summary>
    /// Caminhão saindo devagar: cada foto parece com a anterior, mas não com o caminhão parado. A doca libera no prazo de sempre. Até a 1.0.35, cada
    /// foto se comparava também com a última confirmada, e a vaga vazia se confirmava sozinha (D05 em 26/12/2026, 07:09:57 a 07:24:31).
    /// </summary>
    [Fact]
    public async Task A_truck_leaving_slowly_does_not_confirm_itself()
    {
        await using var site = await Site.StartAsync();
        await site.ConfigureAsync(liveCheck: true);
        await site.RunForAsync(TimeSpan.FromMinutes(1), total: 0);
        site.Camera.SnapshotTruckColor = White;
        await site.RunForAsync(TimeSpan.FromMinutes(3), total: 1);
        var leaving = site.Time.Now;
        for (var i = 1; i <= 8; i++)                                             // notas com a foto anterior de 0,85 a 0,90; com o parado, de 0,90 a 0,21
        {
            site.Camera.SnapshotTruckShift = i / 10f;
            await site.RunForAsync(TimeSpan.FromSeconds(10), total: 0);
        }
        await site.RunForAsync(TimeSpan.FromSeconds(60), total: 0);
        Assert.False((await site.D01Async()).Occupied);
        Assert.All(await ProofsAsync(site), p => Assert.True(p.AtUtc <= leaving.AddSeconds(15)));  // só a primeira foto, quase igual ao parado
        await site.RunForAsync(TimeSpan.FromSeconds(30));
        Assert.True(Assert.Single(await site.SetsAsync()).StayEndUtc <= leaving.AddSeconds(45));
    }

    // ---------- Claude nas dúvidas (1.0.30) ----------

    private static async Task<Site> StartWithAiAsync(PhotoAiVerdict verdict, bool autoJoin = false, bool liveCheck = false)
    {
        var site = await Site.StartAsync();
        site.Ai.Answer = new PhotoAiAnswer(verdict, "Mesma cabine e mesmo baú.");
        await site.UseAsync(s => s.SetAiKeyAsync(" chave-de-teste "));
        await site.ConfigureAsync(autoJoin: autoJoin, liveCheck: liveCheck, aiCheck: true);
        await site.RunForAsync(TimeSpan.FromMinutes(1), total: 0);
        return site;
    }

    [Fact]
    public async Task Claude_key_is_checked_encrypted_and_required_to_turn_the_dock_on()
    {
        await using var site = await Site.StartAsync();
        await Assert.ThrowsAsync<ArgumentException>(() => site.ConfigureAsync(aiCheck: true));
        site.Ai.KeyProblem = "Chave recusada.";
        await Assert.ThrowsAsync<ArgumentException>(() => site.UseAsync(s => s.SetAiKeyAsync("errada")));
        Assert.False((await site.UseAsync(s => s.GetAsync())).Ai.HasKey);
        site.Ai.KeyProblem = null;
        var saved = await site.UseAsync(s => s.SetAiKeyAsync("chave-de-teste"));
        Assert.Equal((true, "claude-opus-5-6"), (saved.Ai.HasKey, saved.Ai.Model));
        await using (var scope = site.Db.Scope())
        {
            var stored = Assert.Single(await scope.ServiceProvider.GetRequiredService<CollectorDbContext>().PhotoAiKeys.ToListAsync());
            Assert.DoesNotContain("chave-de-teste", System.Text.Encoding.UTF8.GetString(stored.ProtectedApiKey));
        }
        Assert.True((await site.ConfigureAsync(aiCheck: true)).Docks.Single(d => d.DockCode == "D01").Options!.AiCheck);
        var removed = await site.UseAsync(s => s.SetAiKeyAsync(null));
        Assert.Equal((false, false), (removed.Ai.HasKey, removed.Docks.Single(d => d.DockCode == "D01").Options!.AiCheck));
    }

    [Fact]
    public async Task Claude_confirms_the_truck_when_the_local_score_is_in_doubt()
    {
        await using var site = await StartWithAiAsync(PhotoAiVerdict.SameTruck, liveCheck: true);
        site.Camera.SnapshotTruckColor = White;
        await site.RunForAsync(TimeSpan.FromMinutes(3), total: 1);
        site.Camera.SnapshotTruckColor = Pink;                                   // a imagem muda: a nota cai abaixo de 0,85
        await site.RunForAsync(TimeSpan.FromSeconds(10), total: 0);
        for (var i = 0; i < 30; i++)
        {
            await site.RunForAsync(TimeSpan.FromSeconds(10));
            Assert.True((await site.D01Async()).Occupied);
        }
        Assert.InRange(site.Ai.Calls, 2, 4);                                      // uma no começo e outra a cada 2 min, não uma por foto
        Assert.All(site.Ai.Keys, k => Assert.Equal("chave-de-teste", k));
        Assert.All(await ProofsAsync(site), p => Assert.True(p.ByAi));

        site.Ai.Answer = new PhotoAiAnswer(PhotoAiVerdict.EmptyBay, "Vaga vazia.");  // na pergunta seguinte, corrige-se e a doca libera
        await site.RunForAsync(TimeSpan.FromMinutes(4));
        Assert.False((await site.D01Async()).Occupied);
    }

    /// <summary>
    /// Com o Claude confirmando o caminhão, a conferência vai além dos 15 min (até 60 min). Na D05 em 30/12/2026, caixas na frente da cabine deixaram a
    /// câmera 46 min sem detectar o caminhão parado (13:42:16 a 14:28:42), e a permanência foi cortada com saída falsa às 13:42:15.
    /// </summary>
    [Fact]
    public async Task Claude_keeps_the_truck_beyond_fifteen_minutes_while_it_confirms_it()
    {
        await using var site = await StartWithAiAsync(PhotoAiVerdict.SameTruck, liveCheck: true);
        site.Camera.SnapshotTruckColor = White;
        await site.RunForAsync(TimeSpan.FromMinutes(3), total: 1);
        site.Camera.SnapshotTruckColor = Pink;                                   // caixas na frente: a imagem muda e o Claude confirma o caminhão
        await site.RunForAsync(TimeSpan.FromSeconds(10), total: 0);
        await site.RunForAsync(TimeSpan.FromMinutes(30));
        Assert.True((await site.D01Async()).Occupied);                           // até a 1.0.41, livre depois de 15 min
        await site.RunForAsync(TimeSpan.FromMinutes(31));
        Assert.False((await site.D01Async()).Occupied);                          // o limite continua existindo
    }

    /// <summary>
    /// D05 em 31/12/2026: a câmera contou um caminhão às 07:27:34 com a vaga vazia, e as fotos "do caminhão parado" dessa permanência eram da vaga
    /// vazia. Quando a detecção caiu, cada foto da vaga vazia se pareceu com a referência (notas 0,89 a 0,99): 13 confirmações mantiveram a doca
    /// ocupada e juntaram o caminhão seguinte. Com o Claude ligado, a referência agora precisa mostrar um caminhão para ele.
    /// </summary>
    [Fact]
    public async Task An_empty_bay_counted_as_a_truck_does_not_confirm_itself()
    {
        await using var site = await StartWithAiAsync(PhotoAiVerdict.Uncertain, liveCheck: true);
        site.Camera.SnapshotTruckColor = EmptyBay;                               // contado como caminhão, mas a foto mostra a vaga vazia
        await site.RunForAsync(TimeSpan.FromMinutes(5), total: 1);
        await site.RunForAsync(TimeSpan.FromSeconds(10), total: 0);
        await site.RunForAsync(TimeSpan.FromSeconds(90));

        Assert.False((await site.D01Async()).Occupied);                          // até a 1.0.41, ocupada pelas confirmações da vaga vazia
        Assert.DoesNotContain(await ProofsAsync(site), p => !p.ByAi);
        Assert.True(site.Ai.BayCalls >= 1);
    }

    /// <summary>Com um caminhão de verdade na referência, o Claude o confirma uma vez e a conferência pela nota continua como antes.</summary>
    [Fact]
    public async Task A_real_truck_reference_is_confirmed_once_and_photos_keep_the_dock()
    {
        await using var site = await StartWithAiAsync(PhotoAiVerdict.Uncertain, liveCheck: true);
        site.Camera.SnapshotTruckColor = White;
        await site.RunForAsync(TimeSpan.FromMinutes(5), total: 1);
        await site.RunForAsync(TimeSpan.FromSeconds(10), total: 0);
        for (var i = 0; i < 12; i++)                                             // 2 min sem detecção, com o caminhão na foto
        {
            await site.RunForAsync(TimeSpan.FromSeconds(10));
            Assert.True((await site.D01Async()).Occupied);
        }
        Assert.Contains(await ProofsAsync(site), p => !p.ByAi);
        Assert.Equal(1, site.Ai.BayCalls);
    }

    /// <summary>
    /// Sem foto de referência do caminhão parado, a queda não era conferida e a doca liberava na tolerância. Agora o coletor pergunta ao Claude se há
    /// caminhão na vaga: "caminhão na vaga" confirma e vira a referência; depois, "vaga vazia" libera a doca.
    /// </summary>
    [Fact]
    public async Task Without_a_reference_Claude_is_asked_whether_a_truck_is_in_the_bay()
    {
        await using var site = await StartWithAiAsync(PhotoAiVerdict.EmptyBay, liveCheck: true);
        site.Ai.BayAnswer = new PhotoAiAnswer(PhotoAiVerdict.TruckInBay, "Caminhão parado na vaga.");
        site.Camera.SnapshotTruckColor = White;
        await site.RunForAsync(TimeSpan.FromSeconds(40), total: 1);              // só uma foto antes da queda: não há referência
        await site.RunForAsync(TimeSpan.FromSeconds(10), total: 0);
        for (var i = 0; i < 30; i++)                                             // 5 min sem detecção, com o caminhão na foto
        {
            await site.RunForAsync(TimeSpan.FromSeconds(10));
            Assert.True((await site.D01Async()).Occupied);
        }
        Assert.Equal(1, site.Ai.BayCalls);
        Assert.Contains(await ProofsAsync(site), p => p.ByAi);

        site.Camera.SnapshotTruckColor = EmptyBay;                               // o caminhão sai: comparado com a foto confirmada, o Claude vê a vaga vazia
        await site.RunForAsync(TimeSpan.FromSeconds(60));
        Assert.False((await site.D01Async()).Occupied);
    }

    [Theory]
    [InlineData(PhotoAiVerdict.EmptyBay, 1)]
    [InlineData(PhotoAiVerdict.DifferentTruck, 1)]
    [InlineData(PhotoAiVerdict.Uncertain, 3)]
    public async Task Any_other_answer_from_Claude_releases_the_dock_on_time(PhotoAiVerdict verdict, int maxCalls)
    {
        await using var site = await StartWithAiAsync(verdict, liveCheck: true);
        site.Camera.SnapshotTruckColor = White;
        await site.RunForAsync(TimeSpan.FromMinutes(3), total: 1);
        site.Camera.SnapshotTruckColor = Pink;
        await site.RunForAsync(TimeSpan.FromSeconds(70), total: 0);
        Assert.False((await site.D01Async()).Occupied);
        Assert.InRange(site.Ai.Calls, 1, maxCalls);
        Assert.Empty(await ProofsAsync(site));
    }

    /// <summary>
    /// O caminhão sai, mas a câmera continua contando um caminhão (outro, passando perto da vaga): as fotos "com detecção" já mostram a vaga vazia.
    /// Elas não viram referência, porque não se parecem com o caminhão parado do começo, e a vaga vazia não confirma nada. Até a 1.0.36, a
    /// referência era a vaga vazia e a saída ficava 40 s depois (D05 em 27/12/2026, 06:52:16 a 06:52:56).
    /// </summary>
    [Fact]
    public async Task An_empty_bay_seen_while_another_truck_is_counted_is_not_the_reference()
    {
        await using var site = await Site.StartAsync();
        await site.ConfigureAsync(liveCheck: true);
        await site.RunForAsync(TimeSpan.FromMinutes(1), total: 0);
        site.Camera.SnapshotTruckColor = White;
        await site.RunForAsync(TimeSpan.FromMinutes(3), total: 1);
        site.Camera.SnapshotTruckColor = EmptyBay;                               // o caminhão saiu; outro, perto da vaga, segue contado
        await site.RunForAsync(TimeSpan.FromMinutes(3), total: 1);
        var dropped = site.Time.Now;
        await site.RunForAsync(TimeSpan.FromSeconds(60), total: 0);
        await site.RunForAsync(TimeSpan.FromSeconds(10));
        Assert.False((await site.D01Async()).Occupied);
        Assert.Empty(await ProofsAsync(site));
        await site.RunForAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(dropped, Assert.Single(await site.SetsAsync()).StayEndUtc);
    }

    /// <summary>
    /// "Vaga vazia" do Claude encerra a conferência da queda: mesmo que uma foto volte a parecer com o caminhão, ela não confirma mais nada, e as
    /// confirmações de depois da foto analisada são apagadas. Até a 1.0.35, a resposta só parava as perguntas (D05 em 26/12/2026, 07:10:31).
    /// </summary>
    [Fact]
    public async Task Claude_saying_the_bay_is_empty_ends_the_photo_check_of_the_gap()
    {
        await using var site = await StartWithAiAsync(PhotoAiVerdict.EmptyBay, liveCheck: true);
        site.Camera.SnapshotTruckColor = White;
        await site.RunForAsync(TimeSpan.FromMinutes(3), total: 1);
        var dropped = site.Time.Now;
        await site.RunForAsync(TimeSpan.FromSeconds(20), total: 0);              // fotos iguais ao parado: confirmam
        site.Camera.SnapshotTruckColor = Pink;                                   // em dúvida: pergunta ao Claude, que diz "vaga vazia"
        var asked = site.Time.Now;
        await site.RunForAsync(TimeSpan.FromSeconds(20), total: 0);
        site.Camera.SnapshotTruckColor = White;                                  // a foto volta a parecer com o caminhão
        await site.RunForAsync(TimeSpan.FromSeconds(60), total: 0);
        Assert.False((await site.D01Async()).Occupied);
        Assert.True(site.Ai.Calls >= 1);
        var proofs = await ProofsAsync(site);
        Assert.NotEmpty(proofs);
        Assert.All(proofs, p => Assert.True(p.AtUtc >= dropped && p.AtUtc <= asked));   // nenhuma depois da foto em dúvida
    }

    /// <summary>
    /// Depois de o Claude dizer "vaga vazia", um relance curto da empilhadeira não estica a permanência, e a saída fica na queda (D05 em 27/12/2026,
    /// saída às 23:28:29 e relances até 23:30:20, foto "Saindo" com a empilhadeira).
    /// </summary>
    [Fact]
    public async Task A_glance_after_Claude_saw_the_bay_empty_does_not_extend_the_stay()
    {
        await using var site = await StartWithAiAsync(PhotoAiVerdict.EmptyBay, liveCheck: true);
        site.Camera.SnapshotTruckColor = White;
        await site.RunForAsync(TimeSpan.FromMinutes(3), total: 1);
        var left = site.Time.Now;
        site.Camera.SnapshotTruckColor = EmptyBay;
        await site.RunForAsync(TimeSpan.FromSeconds(40), total: 0);              // o Claude vê a vaga vazia
        await site.DockAsync(TimeSpan.FromSeconds(4), total: 1);                 // a empilhadeira, contada como caminhão por 4 s
        await site.DockAsync(TimeSpan.FromSeconds(6), total: 0);
        await site.RunAsync();
        await site.RunForAsync(TimeSpan.FromSeconds(90));
        await site.RunForAsync(TimeSpan.FromSeconds(30));
        Assert.True(site.Ai.Calls >= 1);
        await using (var scope = site.Db.Scope())
            Assert.NotEmpty(await scope.ServiceProvider.GetRequiredService<CollectorDbContext>().DockVacancyProofs.ToListAsync());
        Assert.Equal(left, Assert.Single(await site.SetsAsync()).StayEndUtc);
    }

    /// <summary>
    /// Um relance logo depois da pergunta ao Claude, antes de a resposta chegar, começa outra queda; a resposta continua valendo, com o horário da foto
    /// dela, e o relance não estica a permanência. Até a 1.0.38 a pergunta era descartada (D05 em 28/12/2026: saída às 00:35:16, relances de uma
    /// máquina de limpeza até 00:35:56 e "vaga vazia" só às 00:36:27).
    /// </summary>
    [Fact]
    public async Task Claude_answer_still_counts_after_a_glance_starts_another_gap()
    {
        await using var site = await StartWithAiAsync(PhotoAiVerdict.EmptyBay, liveCheck: true);
        site.Camera.SnapshotTruckColor = White;
        await site.RunForAsync(TimeSpan.FromMinutes(3), total: 1);
        var left = site.Time.Now;
        site.Camera.SnapshotTruckColor = EmptyBay;
        await site.RunForAsync(TimeSpan.FromSeconds(20), total: 0);              // 15 s sem detecção: pergunta ao Claude
        await site.DockAsync(TimeSpan.FromSeconds(2), total: 1);                 // relance antes de a resposta ser lida
        await site.DockAsync(TimeSpan.FromSeconds(8), total: 0);
        await site.RunAsync();
        await site.RunForAsync(TimeSpan.FromSeconds(90));
        await using (var scope = site.Db.Scope())                                 // a prova é da foto de antes do relance
            Assert.Contains(await scope.ServiceProvider.GetRequiredService<CollectorDbContext>().DockVacancyProofs.ToListAsync(), v => v.AtUtc <= left.AddSeconds(20));
        Assert.Equal(left, Assert.Single(await site.SetsAsync()).StayEndUtc);
    }

    /// <summary>
    /// Troca rápida: o caminhão sai, o Claude vê a vaga vazia e outro entra antes da tolerância (60 s). A doca libera com a resposta, e são duas
    /// permanências, cada uma com as suas fotos; a primeira tem a foto "Saindo". Até a 1.0.40 a tolerância juntava os dois, e a separação só vinha
    /// no fim, pela comparação das fotos, que achou parecidos dois Scania da mesma empresa (D05 em 31/12/2026: 1486 saiu às 03:41:19, 816 entrou às
    /// 03:42:09, uma permanência de 1 h 42 min).
    /// </summary>
    [Fact]
    public async Task Claude_seeing_the_bay_empty_splits_a_quick_swap()
    {
        await using var site = await StartWithAiAsync(PhotoAiVerdict.EmptyBay, liveCheck: true);
        site.Camera.SnapshotTruckColor = White;
        await site.RunForAsync(TimeSpan.FromMinutes(3), total: 1);
        var left = site.Time.Now;
        site.Camera.SnapshotTruckColor = EmptyBay;
        await site.RunForAsync(TimeSpan.FromSeconds(40), total: 0);              // 15 s sem detecção: o Claude vê a vaga vazia
        await site.RunForAsync(TimeSpan.FromSeconds(10));
        Assert.False((await site.D01Async()).Occupied);                          // livre antes dos 60 s da tolerância
        var arrived = site.Time.Now;
        site.Camera.SnapshotTruckColor = Pink;                                   // outro caminhão, 50 s depois da saída
        await site.RunForAsync(TimeSpan.FromMinutes(3), total: 1);
        await site.RunForAsync(TimeSpan.FromSeconds(70), total: 0);
        await site.RunForAsync(TimeSpan.FromSeconds(30));
        var sets = await site.SetsAsync();
        Assert.Equal(2, sets.Count);
        Assert.Equal((left, arrived), (sets[0].StayEndUtc, sets[1].StayStartUtc));
        Assert.Contains(sets[0].Photos, p => p.Kind == StayPhotoKind.Leaving);
        Assert.Contains(sets[1].Photos, p => p.Kind == StayPhotoKind.Arriving);
    }

    [Theory]
    [InlineData(PhotoAiVerdict.SameTruck, true, StayDecision.Joined)]
    [InlineData(PhotoAiVerdict.SameTruck, false, StayDecision.None)]
    [InlineData(PhotoAiVerdict.DifferentTruck, true, StayDecision.None)]
    public async Task Claude_reviews_two_stays_that_the_local_score_does_not_settle(PhotoAiVerdict verdict, bool autoJoin, StayDecision expected)
    {
        await using var site = await StartWithAiAsync(verdict, autoJoin);
        await TwoStaysAsync(site, Pink);
        await site.RunForAsync(TimeSpan.FromSeconds(30));
        var second = (await site.SetsAsync())[1];
        Assert.Equal((1, verdict.ToString(), "Mesma cabine e mesmo baú."), (site.Ai.Calls, second.AiVerdict, second.AiReason));
        Assert.Equal(expected, second.Decision);
        Assert.Equal(verdict == PhotoAiVerdict.SameTruck, second.SameTruckScore is not null && second.PreviousEndUtc is not null);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Clear_scores_and_docks_without_the_option_do_not_call_Claude(bool autoJoin)
    {
        await using var site = await StartWithAiAsync(PhotoAiVerdict.SameTruck, autoJoin, liveCheck: true);
        await TwoStaysAsync(site, White);
        Assert.Equal(0, site.Ai.Calls);
        await site.ConfigureAsync(liveCheck: true);
        await TwoStaysAsync(site, Pink);
        Assert.Equal(0, site.Ai.Calls);
    }

    /// <summary>Um caminhão de 4 min, a vaga vazia por 40 s (dentro da tolerância) e outro de 4 min da cor <paramref name="second"/>.</summary>
    private static async Task<StayPhotoSet> SwapWithinToleranceAsync(Site site, SKColor second)
    {
        await site.RunForAsync(TimeSpan.FromMinutes(1), total: 0);
        site.Camera.SnapshotTruckColor = White;
        await site.RunForAsync(TimeSpan.FromMinutes(4), total: 1);
        site.Camera.SnapshotTruckColor = second;
        await site.RunForAsync(TimeSpan.FromSeconds(40), total: 0);
        await site.RunForAsync(TimeSpan.FromMinutes(4), total: 1);
        await site.RunForAsync(TimeSpan.FromMinutes(2), total: 0);
        await site.RunForAsync(TimeSpan.FromSeconds(30));
        return (await site.SetsAsync())[^1];
    }

    /// <summary>D05 em 23/12/2026, 15:34:57 a 16:55:51: saiu um caminhão branco e entrou um amarelo com a vaga vazia por 56 s.</summary>
    [Fact]
    public async Task Another_color_after_a_gap_splits_the_stay_and_can_be_undone()
    {
        await using var site = await Site.StartAsync();
        await site.ConfigureAsync();
        var set = await SwapWithinToleranceAsync(site, Pink);
        var swap = Assert.Single(set.Swaps);
        Assert.Equal((StaySwapState.Split, true, true, 40d), (swap.State, swap.Automatic, swap.Pending, (swap.ToUtc - swap.FromUtc).TotalSeconds));
        Assert.True(swap.ColorScore < 0.70);
        Assert.Contains("Configure a conexão com o Supabase", swap.Error);
        var before = set.Photos.Single(p => p.Id == swap.BeforePhotoId);
        var after = set.Photos.Single(p => p.Id == swap.AfterPhotoId);
        Assert.True(before.CapturedAtUtc <= swap.FromUtc && after.CapturedAtUtc >= swap.ToUtc);

        var pieces = StayPhotoUploader.PiecesOf(set, set.StayEndUtc!.Value);
        Assert.Equal(new[] { (set.StayStartUtc, swap.FromUtc), (swap.ToUtc, set.StayEndUtc.Value) }, pieces.Select(p => (p.Start, p.End)));
        Assert.Equal(new[] { "entry", "parked", "exit" }, pieces[0].Photos.Select(p => p.Name));
        Assert.Equal(new[] { "entry", "exit", "leaving" }, pieces[1].Photos.Select(p => p.Name));
        Assert.Equal((before.Id, after.Id), (pieces[0].Photos[2].Photo.Id, pieces[1].Photos[0].Photo.Id));

        var undone = await site.UseAsync(s => s.DecideSwapAsync(set.Id, swap.Id, StaySwapAction.Undo));
        Assert.Equal((StaySwapState.Open, false, true), (undone.Swaps[0].State, undone.Swaps[0].Automatic, undone.Swaps[0].Pending));
        Assert.Single(StayPhotoUploader.PiecesOf((await site.SetsAsync())[0], set.StayEndUtc.Value));
        Assert.Single((await site.UseAsync(s => s.ListAsync(new StayPhotoQuery(null, null, null, false, Filter: "marked")))).Items);
        Assert.Empty((await site.UseAsync(s => s.ListAsync(new StayPhotoQuery(null, null, null, false, Filter: "decided")))).Items);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => site.UseAsync(s => s.DecideSwapAsync(set.Id, 999, StaySwapAction.Split)));
    }

    [Fact]
    public async Task The_same_truck_after_a_gap_is_not_split()
    {
        await using var site = await Site.StartAsync();
        await site.ConfigureAsync();
        var set = await SwapWithinToleranceAsync(site, White);
        Assert.Equal((false, 0), (set.Suspect, set.Swaps.Count));
    }

    /// <summary>Sem a separação por cor (limite 0), o Claude decide: só a resposta segura de outro caminhão separa.</summary>
    [Theory]
    [InlineData(PhotoAiVerdict.DifferentTruck, 1, StaySwapState.Split)]
    [InlineData(PhotoAiVerdict.Uncertain, 1, StaySwapState.Open)]
    [InlineData(PhotoAiVerdict.EmptyBay, 1, StaySwapState.Open)]
    [InlineData(PhotoAiVerdict.SameTruck, 0, StaySwapState.Open)]
    public async Task Claude_decides_a_gap_that_color_does_not_settle(PhotoAiVerdict verdict, int swaps, StaySwapState state)
    {
        await using var site = await StartWithAiAsync(verdict);
        site.Db.Provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<StayPhotoSettings>>().Value.SwapColorThreshold = 0;
        var set = await SwapWithinToleranceAsync(site, Pink);
        Assert.Equal(1, site.Ai.Calls);
        Assert.Equal((swaps, swaps == 1), (set.Swaps.Count, set.Suspect));
        if (swaps == 1)
            Assert.Equal((state, verdict.ToString()), (set.Swaps[0].State, set.Swaps[0].AiVerdict));
    }

    /// <summary>
    /// D05 em 29/12/2026: a empilhadeira foi contada como caminhão por 36 s (06:10:43), a vaga ficou vazia por 55 s, abaixo da tolerância, e o
    /// caminhão entrou às 06:12:44. As fotos de entrada mostravam só a empilhadeira. Sem caminhão parado antes do vazio, o Claude diz se há caminhão
    /// na foto: sem caminhão, separa sozinho, e o começo vira "Não é caminhão"; com caminhão (ele entrando, como em 23/12/2026, 15:34:57) ou em
    /// dúvida, fica o botão.
    /// </summary>
    [Theory]
    [InlineData(PhotoAiVerdict.EmptyBay, true, StaySwapState.Split)]
    [InlineData(PhotoAiVerdict.TruckInBay, true, StaySwapState.Open)]
    [InlineData(PhotoAiVerdict.Uncertain, true, StaySwapState.Open)]
    [InlineData(PhotoAiVerdict.EmptyBay, false, StaySwapState.Open)]
    public async Task Claude_takes_off_a_start_with_no_truck_in_the_photo(PhotoAiVerdict verdict, bool aiCheck, StaySwapState state)
    {
        await using var site = await StartWithAiAsync(PhotoAiVerdict.Uncertain);
        if (!aiCheck)
            await site.ConfigureAsync();
        site.Ai.BayAnswer = new PhotoAiAnswer(verdict, "Só uma empilhadeira na vaga.");
        var forklift = site.Time.Now;
        site.Camera.SnapshotTruckColor = Pink;                                   // a empilhadeira andando: as fotos não se repetem
        await site.RunForAsync(TimeSpan.FromSeconds(20), total: 1);
        site.Camera.SnapshotTruckColor = new SKColor(40, 160, 60);
        await site.RunForAsync(TimeSpan.FromSeconds(20));
        site.Camera.SnapshotTruckColor = EmptyBay;
        await site.RunForAsync(TimeSpan.FromSeconds(50), total: 0);
        var arrival = site.Time.Now;
        site.Camera.SnapshotTruckColor = White;
        await site.RunForAsync(TimeSpan.FromMinutes(4), total: 1);
        await site.RunForAsync(TimeSpan.FromMinutes(2), total: 0);
        await site.RunForAsync(TimeSpan.FromSeconds(30));

        var set = (await site.SetsAsync())[^1];
        Assert.Equal(forklift, set.StayStartUtc);
        var swap = Assert.Single(set.Swaps);
        Assert.Equal((arrival, state, state == StaySwapState.Split), (swap.ToUtc, swap.State, swap.Automatic));
        Assert.Equal(aiCheck ? 1 : 0, site.Ai.BayCalls);
        Assert.Equal(aiCheck ? verdict.ToString() : null, swap.AiVerdict);
        Assert.Equal(0, site.Ai.Calls);                                          // sem caminhão parado antes, não há o que comparar
        var pieces = StayPhotoUploader.PiecesOf(set, set.StayEndUtc!.Value);
        Assert.Equal(state == StaySwapState.Split ? arrival : forklift, pieces[^1].Start);
    }

    /// <summary>Um começo maior que <see cref="StayPhotoSettings.FalseStartMaxSeconds"/> não é perguntado: fica para o administrador.</summary>
    [Fact]
    public async Task A_long_start_without_a_parked_truck_is_left_to_the_administrator()
    {
        await using var site = await StartWithAiAsync(PhotoAiVerdict.Uncertain);
        site.Db.Provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<StayPhotoSettings>>().Value.FalseStartMaxSeconds = 30;
        site.Ai.BayAnswer = new PhotoAiAnswer(PhotoAiVerdict.EmptyBay, "Só uma empilhadeira na vaga.");
        site.Camera.SnapshotTruckColor = Pink;
        await site.RunForAsync(TimeSpan.FromSeconds(20), total: 1);
        site.Camera.SnapshotTruckColor = new SKColor(40, 160, 60);
        await site.RunForAsync(TimeSpan.FromSeconds(20));
        site.Camera.SnapshotTruckColor = EmptyBay;
        await site.RunForAsync(TimeSpan.FromSeconds(50), total: 0);
        site.Camera.SnapshotTruckColor = White;
        await site.RunForAsync(TimeSpan.FromMinutes(4), total: 1);
        await site.RunForAsync(TimeSpan.FromMinutes(2), total: 0);
        await site.RunForAsync(TimeSpan.FromSeconds(30));

        var swap = Assert.Single((await site.SetsAsync())[^1].Swaps);
        Assert.Equal((StaySwapState.Open, 0), (swap.State, site.Ai.BayCalls));
    }

    /// <summary>Permanência marcada por uma versão anterior: o vazio aparece para o administrador separar, sem separar sozinho.</summary>
    [Fact]
    public async Task Stays_marked_before_this_version_get_the_split_button()
    {
        await using var site = await Site.StartAsync();
        await site.ConfigureAsync();
        var set = await SwapWithinToleranceAsync(site, Pink);
        await using (var scope = site.Db.Scope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<CollectorDbContext>();
            await ctx.StaySwaps.ExecuteDeleteAsync();
            await ctx.StayPhotoSets.ExecuteUpdateAsync(u => u.SetProperty(s => s.SwapsChecked, false));
        }
        await site.RunAsync();
        var found = Assert.Single((await site.SetsAsync())[0].Swaps);
        Assert.Equal((set.Swaps[0].FromUtc, set.Swaps[0].ToUtc, StaySwapState.Open, false), (found.FromUtc, found.ToUtc, found.State, found.Pending));
        Assert.Equal((set.Swaps[0].BeforePhotoId, set.Swaps[0].AfterPhotoId), (found.BeforePhotoId, found.AfterPhotoId));
        Assert.Equal(StaySwapState.Split, (await site.UseAsync(s => s.DecideSwapAsync(set.Id, found.Id, StaySwapAction.Split))).Swaps[0].State);
    }

    /// <summary>Contra um Postgres real: as fotos de cada caminhão mudam de permanência ao separar e voltam ao desfazer.</summary>
    [Fact]
    public async Task Split_moves_the_photos_in_postgres()
    {
        var cs = Environment.GetEnvironmentVariable("ARGUS_TEST_PG_FOTOS");
        if (string.IsNullOrEmpty(cs))
            return;
        await using var site = await Site.StartAsync();
        await site.UseAsync(async _ =>
        {
            await using var scope = site.Db.Scope();
            await scope.ServiceProvider.GetRequiredService<IReplicationService>().UpdateAsync(false, cs, null, false);
            return true;
        });
        await site.ConfigureAsync(cloud: true);
        var set = await SwapWithinToleranceAsync(site, Pink);
        await UploadAsync(site);
        Guid collector;
        await using (var scope = site.Db.Scope())
            collector = (await scope.ServiceProvider.GetRequiredService<CollectorDbContext>().ReplicationTargets.SingleAsync()).CollectorId;
        await using var check = new NpgsqlConnection(cs);
        await check.OpenAsync();
        async Task<string> Rows() => (string)(await new NpgsqlCommand($"""
            select string_agg(kinds || ':' || round(extract(epoch from stay_end_utc - stay_start_utc)), ' | ' order by stay_start_utc)
            from (select stay_start_utc, stay_end_utc, string_agg(kind, ',' order by captured_at_utc) kinds from argus.stay_photos
                  where collector_id = '{collector}' group by 1, 2) x
            """, check).ExecuteScalarAsync())!;
        Assert.Equal("entry,parked,exit:240 | entry,exit,leaving:240", await Rows());
        await site.UseAsync(s => s.DecideSwapAsync(set.Id, set.Swaps[0].Id, StaySwapAction.Undo));
        await UploadAsync(site);
        Assert.Equal("entry,parked,exit,leaving:520", await Rows());
        await site.UseAsync(s => s.DecideSwapAsync(set.Id, set.Swaps[0].Id, StaySwapAction.Split));
        await UploadAsync(site);
        Assert.Equal("entry,parked,exit:240 | entry,exit,leaving:240", await Rows());
    }

    /// <summary>
    /// As fotos de uma presença com menos de 1 min não vão para a permanência seguinte. Caso real da D05 em 23/12/2026: a presença das 03:12
    /// ficou com as fotos na permanência das 03:13.
    /// </summary>
    [Fact]
    public async Task Photos_of_a_short_presence_are_not_given_to_the_next_stay()
    {
        await using var site = await Site.StartAsync();
        await site.ConfigureAsync();
        await site.RunForAsync(TimeSpan.FromMinutes(1), total: 0);
        await site.RunForAsync(TimeSpan.FromSeconds(40), total: 1);
        await site.RunForAsync(TimeSpan.FromSeconds(80), total: 0);
        var arrival = site.Time.Now;
        await site.RunForAsync(TimeSpan.FromMinutes(3), total: 1);
        await site.RunForAsync(TimeSpan.FromMinutes(2), total: 0);

        var sets = await site.SetsAsync();
        Assert.Equal(2, sets.Count);
        Assert.Null(sets[0].Level);
        Assert.Equal(arrival, sets[1].StayStartUtc);
        Assert.NotNull(sets[1].Level);
    }

    // ---------- Fotos para o painel (1.0.31) ----------

    private static async Task UploadAsync(Site site)
    {
        await using var scope = site.Db.Scope();
        await scope.ServiceProvider.GetRequiredService<StayPhotoUploader>().RunOnceAsync();
    }

    private static async Task<(int Pending, string? Error)> QueueAsync(Site site)
    {
        var view = (await site.UseAsync(s => s.GetAsync())).Upload;
        return (view.Pending, view.LastError);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Keeps_the_truck_arriving_parked_and_leaving(bool liveCheck)
    {
        await using var site = await Site.StartAsync();
        await site.ConfigureAsync(liveCheck: liveCheck);
        await site.RunForAsync(TimeSpan.FromMinutes(1), total: 0);
        var arrived = site.Time.Now;
        await site.RunForAsync(TimeSpan.FromMinutes(3), total: 1);
        await site.RunForAsync(TimeSpan.FromSeconds(10), total: 0);                // queda curta: a foto dela não é a da saída
        await site.RunForAsync(TimeSpan.FromMinutes(2), total: 1);
        var left = site.Time.Now;
        site.Camera.SnapshotTruckColor = Pink;
        await site.RunForAsync(TimeSpan.FromMinutes(2), total: 0);

        var set = Assert.Single(await site.SetsAsync());
        var photos = set.Photos.OrderBy(p => p.CapturedAtUtc).ToList();
        // O painel mostra o caminhão chegando, parado, segundos antes da saída (o usuário reclamou de 54 s em 23/12/2026) e saindo.
        var shown = StayPhotoUploader.ForPanel(set.Photos.ToList()).ToList();
        Assert.Equal(new[] { "entry", "parked", "exit", "leaving" }, shown.Select(p => p.Name));
        Assert.InRange(shown[0].Photo.CapturedAtUtc, arrived, arrived.AddSeconds(15));
        Assert.InRange(shown[1].Photo.CapturedAtUtc, arrived.AddSeconds(25), arrived.AddSeconds(45));
        Assert.InRange(shown[2].Photo.CapturedAtUtc, left.AddSeconds(-15), left.AddMilliseconds(1));
        Assert.InRange(shown[3].Photo.CapturedAtUtc, left, left.AddSeconds(15));
        Assert.False(set.UploadPending);
        // Só os arquivos das fotos guardadas ficam no disco.
        await using var scope = site.Db.Scope();
        var root = scope.ServiceProvider.GetRequiredService<StayPhotoStore>().Root;
        Assert.Equal(photos.Count, Directory.GetFiles(root, "*.jpg", SearchOption.AllDirectories).Length);
    }

    /// <summary>A câmera perde o caminhão, as fotos o confirmam por 3 min e só então ele sai: a foto da saída é a desse momento, não a da queda.</summary>
    [Fact]
    public async Task Leaving_photo_follows_the_truck_confirmed_by_photos()
    {
        await using var site = await Site.StartAsync();
        await site.ConfigureAsync(liveCheck: true);
        await site.RunForAsync(TimeSpan.FromMinutes(1), total: 0);
        await site.RunForAsync(TimeSpan.FromMinutes(4), total: 1);
        await site.RunForAsync(TimeSpan.FromMinutes(3), total: 0);
        var left = site.Time.Now;
        site.Camera.SnapshotTruckColor = Pink;
        await site.RunForAsync(TimeSpan.FromMinutes(3));

        var set = Assert.Single(await site.SetsAsync());
        Assert.NotNull(set.FinalizedAtUtc);
        var photo = Assert.Single(set.Photos, p => p.Kind == StayPhotoKind.Leaving);
        Assert.InRange(photo.CapturedAtUtc, left, left.AddSeconds(15));
        Assert.True(set.Photos.Single(p => p.Kind == StayPhotoKind.Exit).CapturedAtUtc < photo.CapturedAtUtc);
    }

    /// <summary>D05, 24/12/2026: o caminhão saiu às 05:46:19 e, 49 s depois, um relance de 1 s trocou a foto da saída por uma da vaga vazia.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_glimpse_after_the_departure_does_not_replace_the_leaving_photo(bool liveCheck)
    {
        await using var site = await Site.StartAsync();
        await site.ConfigureAsync(liveCheck: liveCheck);
        await site.RunForAsync(TimeSpan.FromMinutes(1), total: 0);
        await site.RunForAsync(TimeSpan.FromMinutes(4), total: 1);
        var left = site.Time.Now;
        site.Camera.SnapshotTruckColor = Pink;
        await site.RunForAsync(TimeSpan.FromSeconds(50), total: 0);
        await site.DockAsync(TimeSpan.FromSeconds(1), 1);
        await site.DockAsync(TimeSpan.FromSeconds(9), 0);
        await site.RunAsync();
        // Sem outro evento até a escolha das fotos: o relance só é isolado se o cálculo souber que horas são.
        for (var i = 0; i < 12; i++)
        {
            site.Time.Now += TimeSpan.FromSeconds(10);
            site.Connect();
            await site.RunAsync();
        }

        var set = Assert.Single(await site.SetsAsync());
        Assert.NotNull(set.FinalizedAtUtc);
        Assert.Equal(left, set.StayEndUtc);
        var shown = StayPhotoUploader.ForPanel(set.Photos.ToList()).ToDictionary(p => p.Name, p => p.Photo.CapturedAtUtc);
        Assert.InRange(shown["leaving"], left, left.AddSeconds(15));
        Assert.InRange(shown["exit"], left.AddSeconds(-15), left.AddMilliseconds(1));
        await using var scope = site.Db.Scope();
        var root = scope.ServiceProvider.GetRequiredService<StayPhotoStore>().Root;
        Assert.Equal(set.Photos.Count, Directory.GetFiles(root, "*.jpg", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public async Task Photos_wait_for_the_supabase_and_leave_the_queue_when_the_option_is_off()
    {
        await using var site = await Site.StartAsync();
        await site.ConfigureAsync(cloud: true);
        await TwoStaysAsync(site, Pink);
        await UploadAsync(site);
        var (pending, error) = await QueueAsync(site);
        Assert.Equal(2, pending);
        Assert.Contains("Configure a conexão", error);
        await site.ConfigureAsync(cloud: false);
        await UploadAsync(site);
        Assert.Equal(0, (await QueueAsync(site)).Pending);
    }

    /// <summary>
    /// Contra um Postgres real: ligar o envio manda as permanências já guardadas, inclusive as da 1.0.27 (sem a câmera gravada), e um arquivo
    /// estragado não trava as outras. Ligar de novo não repete o envio.
    /// </summary>
    [Fact]
    public async Task Turning_the_upload_on_sends_the_stored_photos_in_postgres()
    {
        var cs = Environment.GetEnvironmentVariable("ARGUS_TEST_PG_FOTOS");
        if (string.IsNullOrEmpty(cs))
            return;
        await using var site = await Site.StartAsync();
        await site.ConfigureAsync();
        await TwoStaysAsync(site, Pink);
        Guid collector;
        await using (var scope = site.Db.Scope())
        {
            await scope.ServiceProvider.GetRequiredService<IReplicationService>().UpdateAsync(false, cs, null, false);
            var ctx = scope.ServiceProvider.GetRequiredService<CollectorDbContext>();
            collector = (await ctx.ReplicationTargets.SingleAsync()).CollectorId;
            var first = await ctx.StayPhotoSets.Include(s => s.Photos).OrderBy(s => s.StayStartUtc).FirstAsync();
            first.StayCameraId = null;
            await ctx.SaveChangesAsync();
            File.WriteAllBytes(site.Store.FullPath(first.Photos.Single(p => p.Kind == StayPhotoKind.Arriving).FileName)!, Array.Empty<byte>());
        }
        await UploadAsync(site);
        Assert.Equal(0, (await QueueAsync(site)).Pending);

        await site.ConfigureAsync(cloud: true);
        Assert.Equal(2, (await QueueAsync(site)).Pending);
        await UploadAsync(site);
        Assert.Equal((0, (string?)null), await QueueAsync(site));
        await using var check = new NpgsqlConnection(cs);
        await check.OpenAsync();
        Assert.Equal($"7 {site.CameraId}", (string)(await new NpgsqlCommand(
            $"select count(*) || ' ' || string_agg(distinct camera_id::text, ',') from argus.stay_photos where collector_id = '{collector}'", check).ExecuteScalarAsync())!);
        await site.ConfigureAsync(cloud: true);
        Assert.Equal(0, (await QueueAsync(site)).Pending);
    }

    /// <summary>Contra um Postgres real (ARGUS_TEST_PG_FOTOS, com docs/fotos-permanencias.sql aplicado): as fotos chegam a argus.stay_photos.</summary>
    [Fact]
    public async Task Photos_reach_the_supabase_table_in_postgres()
    {
        var cs = Environment.GetEnvironmentVariable("ARGUS_TEST_PG_FOTOS");
        if (string.IsNullOrEmpty(cs))
            return;
        await using var site = await Site.StartAsync();
        await site.UseAsync(async _ =>
        {
            await using var scope = site.Db.Scope();
            await scope.ServiceProvider.GetRequiredService<IReplicationService>().UpdateAsync(false, cs, null, false);
            return true;
        });
        await site.ConfigureAsync(cloud: true);
        await TwoStaysAsync(site, Pink);
        await UploadAsync(site);
        Assert.Equal((0, (string?)null), await QueueAsync(site));
        await using var scope = site.Db.Scope();
        var collector = (await scope.ServiceProvider.GetRequiredService<CollectorDbContext>().ReplicationTargets.SingleAsync()).CollectorId;
        await using var check = new NpgsqlConnection(cs);
        await check.OpenAsync();
        Assert.Equal("entry,parked,exit,leaving", (string)(await new NpgsqlCommand($"""
            select string_agg(kind, ',' order by captured_at_utc) from argus.stay_photos p
            where collector_id = '{collector}' and get_byte(jpeg, 0) = 255
              and stay_start_utc = (select max(stay_start_utc) from argus.stay_photos x where x.collector_id = p.collector_id)
            """, check).ExecuteScalarAsync())!);
    }

    /// <summary>Contra um Postgres real (ARGUS_TEST_PG): a decisão vai para argus.stay_decisions e desfazer a desativa.</summary>
    [Fact]
    public async Task Decisions_reach_the_supabase_table_in_postgres()
    {
        var cs = Environment.GetEnvironmentVariable("ARGUS_TEST_PG");
        if (string.IsNullOrEmpty(cs))
            return;
        await using (var conn = new NpgsqlConnection(cs))
        {
            await conn.OpenAsync();
            await new NpgsqlCommand("drop schema if exists argus cascade", conn).ExecuteNonQueryAsync();
        }
        await using var site = await Site.StartAsync();
        await site.UseAsync(async _ =>
        {
            await using var scope = site.Db.Scope();
            await scope.ServiceProvider.GetRequiredService<IReplicationService>().UpdateAsync(false, cs, null, false);
            return true;
        });
        await site.ConfigureAsync();
        await TwoStaysAsync(site, White);
        var second = (await site.SetsAsync())[1];

        var joined = await site.UseAsync(s => s.DecideAsync(second.Id, StayDecisionAction.Join));
        Assert.Equal((false, (string?)null), (joined.DecisionPending, joined.DecisionError));
        await using var check = new NpgsqlConnection(cs);
        await check.OpenAsync();
        async Task<string> Row() => (string)(await new NpgsqlCommand(
            "select string_agg(kind || ':' || active::text || ':' || coalesce(previous_end_utc::text, '-'), ',') from argus.stay_decisions", check).ExecuteScalarAsync())!;
        Assert.StartsWith("join:true:", await Row());

        await site.UseAsync(s => s.DecideAsync(second.Id, StayDecisionAction.Undo));
        Assert.StartsWith("join:false:", await Row());

        // Sem docs/separar-caminhoes.sql, a separação espera; com ele, vai na tentativa seguinte.
        await new NpgsqlCommand("delete from argus.stay_decisions", check).ExecuteNonQueryAsync();
        await SwapWithinToleranceAsync(site, Pink);
        var swap = (await site.SetsAsync()).Last(s => s.Swaps.Count > 0).Swaps[0];
        Assert.True(swap.Pending);
        Assert.Contains("separar-caminhoes.sql", swap.Error);
        await new NpgsqlCommand("""
            alter table argus.stay_decisions drop constraint stay_decisions_kind_check;
            alter table argus.stay_decisions add constraint stay_decisions_kind_check check (kind in ('join', 'start', 'split'))
            """, check).ExecuteNonQueryAsync();
        await site.RunForAsync(TimeSpan.FromSeconds(80));
        Assert.StartsWith("split:true:", await Row());
        Assert.True((bool)(await new NpgsqlCommand("select stay_start_utc = new_start_utc and new_start_utc - previous_end_utc = interval '40 seconds' from argus.stay_decisions", check).ExecuteScalarAsync())!);
        await site.UseAsync(s => s.DecideSwapAsync(swap.StayPhotoSetId, swap.Id, StaySwapAction.Undo));
        Assert.StartsWith("split:false:", await Row());
    }
}
