using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Docks;
using RMTecnologia.ArgusMetadataCollector.Core.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Notifications;
using RMTecnologia.ArgusMetadataCollector.Core.Replication;
using RMTecnologia.ArgusMetadataCollector.Core.Services;
using Xunit;

namespace RMTecnologia.ArgusMetadataCollector.Tests;

public class ReplicationTests
{
    private const string Secret = "s3nh@-F0rte/x";
    private static readonly string SupabaseUri =
        $"postgresql://postgres.abcdefghijklmnopqrst:{Uri.EscapeDataString(Secret)}@aws-0-sa-east-1.pooler.supabase.com:5432/postgres";

    [Fact]
    public void Parses_supabase_uri_and_forces_verified_tls()
    {
        var b = PostgresTarget.Parse(SupabaseUri);
        Assert.Equal("aws-0-sa-east-1.pooler.supabase.com", b.Host);
        Assert.Equal(5432, b.Port);
        Assert.Equal("postgres.abcdefghijklmnopqrst", b.Username);
        Assert.Equal(Secret, b.Password);
        Assert.Equal("postgres", b.Database);
        Assert.Equal(SslMode.VerifyFull, b.SslMode);
        Assert.DoesNotContain(Secret, PostgresTarget.Describe(b));

        Assert.Equal(SslMode.VerifyFull, PostgresTarget.Parse($"Host=db.x.supabase.co;Username=postgres;Password={Secret};SSL Mode=Disable").SslMode);
        Assert.Equal(SslMode.Disable, PostgresTarget.Parse($"Host=127.0.0.1;Username=postgres;Password={Secret};SSL Mode=Disable").SslMode);
    }

    [Theory]
    [InlineData("postgresql://postgres.abc:[YOUR-PASSWORD]@aws-0-sa-east-1.pooler.supabase.com:5432/postgres")]
    [InlineData("postgresql://postgres.abc@aws-0-sa-east-1.pooler.supabase.com:5432/postgres")]
    [InlineData("Host=;Username=x;Password=y")]
    [InlineData("isto não é uma connection string")]
    public void Rejects_incomplete_connection_strings_without_echoing_them(string value)
    {
        var ex = Assert.Throws<ArgumentException>(() => PostgresTarget.Parse(value));
        Assert.DoesNotContain("supabase.com", ex.Message);
        Assert.DoesNotContain("isto", ex.Message);
        Assert.Equal("ok ***", PostgresTarget.Sanitize($"ok {Secret}", SupabaseUri));
    }

    [Fact]
    public async Task Api_never_returns_the_password()
    {
        await using var host = await ApiHost.StartAsync();
        Assert.Equal(HttpStatusCode.Conflict, (await host.Client.PostAsync("/api/replication/test", null)).StatusCode);

        var invalid = await host.Client.PutAsJsonAsync("/api/replication", new { enabled = true, connectionString = SupabaseUri.Replace(Uri.EscapeDataString(Secret), "[YOUR-PASSWORD]") });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await host.Client.PutAsJsonAsync("/api/replication", new { enabled = true })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await host.Client.PutAsJsonAsync("/api/replication", new { enabled = false, connectionString = SupabaseUri, rootCertificatePem = "abc" })).StatusCode);

        var saved = await host.Client.PutAsJsonAsync("/api/replication", new { enabled = false, connectionString = SupabaseUri });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var body = await (await host.Client.GetAsync("/api/replication")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("s3nh", body);
        Assert.Contains("\"hasConnectionString\":true", body);
        Assert.Contains("aws-0-sa-east-1.pooler.supabase.com:5432/postgres (usuário postgres.abcdefghijklmnopqrst)", body);
    }

    /// <summary>Contra um Postgres real: defina ARGUS_TEST_PG (ex.: Host=127.0.0.1;Port=55432;Username=postgres;Password=…;Database=postgres). Sem a variável, não executa.</summary>
    [Fact]
    public async Task Replicates_incrementally_and_idempotently_to_postgres()
    {
        var cs = Environment.GetEnvironmentVariable("ARGUS_TEST_PG");
        if (string.IsNullOrEmpty(cs))
            return;
        await using (var conn = new NpgsqlConnection(cs))
        {
            await conn.OpenAsync();
            await new NpgsqlCommand("drop schema if exists argus cascade", conn).ExecuteNonQueryAsync();
        }

        var t0 = DateTime.UtcNow.AddMinutes(-30);
        await using var db = await TestDatabase.CreateAsync();
        int cameraId;
        await using (var scope = db.Scope())
        {
            var sp = scope.ServiceProvider;
            cameraId = (await sp.GetRequiredService<ICameraService>().CreateAsync("Doca P3285", "127.0.0.1", 554, 443)).Id;
            await sp.GetRequiredService<IDockMappingService>().CreateAsync(cameraId, "1", "D01", t0.AddHours(-1), null);
            var ctx = sp.GetRequiredService<CollectorDbContext>();
            AddEvents(ctx, cameraId, t0, 0, 1500);
            ctx.DockNotifications.Add(new DockNotification
            {
                CameraId = cameraId, DockCode = "D01", StayStartUtc = t0, Level = "Amarelo", TriggeredAtUtc = t0.AddSeconds(60), DurationSeconds = 60,
                CreatedAtUtc = t0.AddSeconds(61), Status = NotificationStatus.Sent, Attempts = 1, Recipients = "a@empresa.com.br"
            });
            await ctx.SaveChangesAsync();

            var replication = sp.GetRequiredService<IReplicationService>();
            await replication.UpdateAsync(true, cs, null, false);
            Assert.True((await replication.TestAsync()).Success);
            var first = await replication.RunOnceAsync();
            Assert.NotNull(first);
            Assert.Equal(1500, first.Events);
        }

        await using (var scope = db.Scope())
        {
            var ctx = scope.ServiceProvider.GetRequiredService<CollectorDbContext>();
            AddEvents(ctx, cameraId, t0, 1500, 1520);
            await ctx.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<IDockMappingService>().SetDockEnabledAsync("d01", false);
            var replication = scope.ServiceProvider.GetRequiredService<IReplicationService>();
            Assert.Equal(20, (await replication.RunOnceAsync())!.Events);
            Assert.Equal(0, (await replication.RunOnceAsync())!.Events);
            var status = await replication.GetStatusAsync();
            Assert.Equal(1520, status.EventsReplicated);
            Assert.Equal(0, status.PendingEvents);
            Assert.Null(status.LastError);
        }

        await using var check = new NpgsqlConnection(cs);
        await check.OpenAsync();
        async Task<long> Count(string sql) => (long)(await new NpgsqlCommand(sql, check).ExecuteScalarAsync())!;
        Assert.Equal(1520, await Count("select count(*) from argus.metadata_events"));
        Assert.Equal(1, await Count("select count(*) from argus.cameras"));
        Assert.Equal(1, await Count("select count(*) from argus.dock_mappings"));
        Assert.Equal(1, await Count("select count(*) from argus.dock_notifications"));
        Assert.Equal(1, await Count("select count(*) from argus.dock_stays where dock_code = 'D01' and level = 'Amarelo'"));
        Assert.Equal(1520, await Count("select count(*) from argus.metadata_events where items @> '[{\"name\":\"total\"}]'"));
        Assert.Equal(1, await Count("select count(*) from argus.docks where dock_code = 'D01' and not enabled"));
        Assert.Equal(15, await Count("select count(*) from pg_tables where schemaname = 'argus' and rowsecurity"));
    }

    /// <summary>Mesma variável ARGUS_TEST_PG: permanências mais longas que a janela recalculada continuam em uma linha só até o fechamento.</summary>
    [Fact]
    public async Task Stays_longer_than_the_recalculated_window_keep_a_single_row_in_postgres()
    {
        var cs = Environment.GetEnvironmentVariable("ARGUS_TEST_PG");
        if (string.IsNullOrEmpty(cs))
            return;
        await using (var conn = new NpgsqlConnection(cs))
        {
            await conn.OpenAsync();
            await new NpgsqlCommand("drop schema if exists argus cascade", conn).ExecuteNonQueryAsync();
        }

        await using var yard = await LongStayYard.CreateAsync();
        for (var minutes = 60; minutes <= 30 * 60; minutes += 30)
        {
            yard.Time.Now = yard.T0.AddMinutes(minutes);
            await using var scope = yard.Db.Scope();
            var replication = scope.ServiceProvider.GetRequiredService<IReplicationService>();
            if (minutes == 60)
            {
                await replication.UpdateAsync(true, cs, null, false);
                Assert.True((await replication.TestAsync()).Success);
            }
            Assert.True(await replication.RunOnceAsync() is not null, (await replication.GetStatusAsync()).LastError);
        }

        await using var check = new NpgsqlConnection(cs);
        await check.OpenAsync();
        var rows = new List<string>();
        await using var reader = await new NpgsqlCommand(
            "select dock_code, round(duration_seconds)::int, end_status, drops_merged from argus.dock_stays order by dock_code, start_utc", check).ExecuteReaderAsync();
        while (await reader.ReadAsync())
            rows.Add($"{reader.GetString(0)} {reader.GetInt32(1)} {reader.GetString(2)} {reader.GetInt32(3)}");
        Assert.Equal(LongStayYard.Expected, rows);
    }

    /// <summary>
    /// Mesma variável ARGUS_TEST_PG: quando o início de uma permanência que atravessa o começo da janela muda (D01 em 17/12/2026, de
    /// 05:48:27 para 05:48:45 ao ligar o filtro de registros isolados), a linha com o início antigo sai em vez de ficar duplicada.
    /// </summary>
    [Fact]
    public async Task Stay_whose_entry_moved_replaces_the_row_with_the_old_entry_in_postgres()
    {
        var cs = Environment.GetEnvironmentVariable("ARGUS_TEST_PG");
        if (string.IsNullOrEmpty(cs))
            return;
        await using (var conn = new NpgsqlConnection(cs))
        {
            await conn.OpenAsync();
            await new NpgsqlCommand("drop schema if exists argus cascade", conn).ExecuteNonQueryAsync();
        }

        var day = new DateTime(2026, 12, 17, 0, 0, 0, DateTimeKind.Utc);
        DateTime At(string clock) => day + TimeSpan.Parse(clock);
        DockStay Stay(string dock, string start, string end) =>
            new(1, dock, At(start), At(end), (At(end) - At(start)).TotalSeconds, "Roxo", DockStayEnd.Closed, false, 0, 0);
        var parameters = new DockStayParameters(60, 60, 120, "total", RMTecnologia.ArgusMetadataCollector.Core.Configuration.DockStaySettings.DefaultLevels);
        var none = Array.Empty<DockReplaceFrom>();

        await using var source = PostgresTarget.CreateDataSource(cs, null, 30);
        var writer = new ReplicaWriter(source, Guid.NewGuid());
        await writer.EnsureSchemaAsync(default);
        await writer.UpsertCollectorAsync("teste", "0", At("09:00"), default);
        await writer.SyncCamerasAsync(new[] { new Camera { Id = 1, Name = "Doca", Host = "10.0.0.1" } }, default);

        // Estado gravado pela versão anterior: D01 e D02 com uma permanência encerrada antes e outra que atravessa 06:25.
        await writer.ReplaceStaysAsync(new ReplicaStayBatch(At("00:00"), none, new[]
        {
            Stay("D01", "04:43:40", "05:42:17"), Stay("D01", "05:48:27", "07:13:33"), Stay("D01", "07:17:35", "08:58:48"),
            Stay("D02", "03:00:00", "05:00:00"), Stay("D02", "05:50:00", "07:00:00"),
        }, parameters), At("09:00"), default);

        // Ciclo novo, janela a partir de 06:25. D01 é recalculada desde a entrada, que agora é 05:48:45; D02 não tem a entrada
        // localizada (eventos já excluídos) e fica só com a regra da janela.
        await writer.ReplaceStaysAsync(new ReplicaStayBatch(At("06:27"), new[] { new DockReplaceFrom(1, "D01", At("05:48:45")) }, new[]
        {
            Stay("D01", "05:48:45", "07:13:10"), Stay("D01", "07:17:35", "08:58:48"),
        }, parameters), At("09:05"), default);

        await using var check = new NpgsqlConnection(cs);
        await check.OpenAsync();
        var rows = new List<string>();
        await using var reader = await new NpgsqlCommand(
            "select dock_code, to_char(start_utc at time zone 'UTC', 'HH24:MI:SS') from argus.dock_stays order by dock_code, start_utc", check).ExecuteReaderAsync();
        while (await reader.ReadAsync())
            rows.Add($"{reader.GetString(0)} {reader.GetString(1)}");
        Assert.Equal(new[] { "D01 04:43:40", "D01 05:48:45", "D01 07:17:35", "D02 03:00:00", "D02 05:50:00" }, rows);
    }

    /// <summary>Com acesso restrito (docs/acesso-coletor-restrito.sql): defina ARGUS_TEST_PG_RESTRICTED. O banco deve ter dados de outro coletor.</summary>
    [Fact]
    public async Task Restricted_access_replicates_only_its_own_collector()
    {
        var cs = Environment.GetEnvironmentVariable("ARGUS_TEST_PG_RESTRICTED");
        if (string.IsNullOrEmpty(cs))
            return;
        await using var db = await TestDatabase.CreateAsync();
        await using var scope = db.Scope();
        var sp = scope.ServiceProvider;
        var t0 = DateTime.UtcNow.AddMinutes(-30);
        var cameraId = (await sp.GetRequiredService<ICameraService>().CreateAsync("Portaria", "127.0.0.1", 554, 443)).Id;
        await sp.GetRequiredService<IDockMappingService>().CreateAsync(cameraId, "1", "D01", t0.AddHours(-1), null);
        var ctx = sp.GetRequiredService<CollectorDbContext>();
        AddEvents(ctx, cameraId, t0, 0, 1500);
        ctx.DockNotifications.Add(new DockNotification
        {
            CameraId = cameraId, DockCode = "D01", StayStartUtc = t0, Level = "Amarelo", TriggeredAtUtc = t0.AddSeconds(60), DurationSeconds = 60,
            CreatedAtUtc = t0.AddSeconds(61), Status = NotificationStatus.Sent, Attempts = 1
        });
        await ctx.SaveChangesAsync();

        var replication = sp.GetRequiredService<IReplicationService>();
        await replication.UpdateAsync(true, cs, null, false);
        var test = await replication.TestAsync();
        Assert.True(test.Success, test.Message);
        Assert.Contains("acesso restrito", test.Message);
        for (var cycle = 0; cycle < 2; cycle++)
        {
            var run = await replication.RunOnceAsync();
            Assert.True(run is not null, (await replication.GetStatusAsync()).LastError);
            Assert.Equal(cycle == 0 ? 1500 : 0, run.Events);
        }

        await using var check = new NpgsqlConnection(cs);
        await check.OpenAsync();
        async Task<long> Count(string table) => (long)(await new NpgsqlCommand($"select count(*) from argus.{table}", check).ExecuteScalarAsync())!;
        Assert.Equal(1, await Count("collectors"));
        Assert.Equal(1500, await Count("metadata_events"));
        Assert.Equal(1, await Count("dock_stays"));
        Assert.Equal(1, await Count("docks"));

        await using var other = await TestDatabase.CreateAsync();
        await using var otherScope = other.Scope();
        var intruder = otherScope.ServiceProvider.GetRequiredService<IReplicationService>();
        await intruder.UpdateAsync(true, cs, null, false);
        var refused = await intruder.TestAsync();
        Assert.False(refused.Success);
        Assert.Contains("pertence a outro coletor", refused.Message);
    }

    [Fact]
    public async Task Live_publish_waits_for_configuration_and_the_first_full_cycle()
    {
        await using var db = await TestDatabase.CreateAsync();
        await using (var scope = db.Scope())
        {
            var replication = scope.ServiceProvider.GetRequiredService<IReplicationService>();
            Assert.Null(await replication.PublishLiveAsync());                       // Réplica não configurada.
            await replication.UpdateAsync(true, SupabaseUri, null, false);
            Assert.Null(await replication.PublishLiveAsync());                       // Sem ciclo completo, nada é enviado.
        }

        await using var off = await TestDatabase.CreateAsync(new Dictionary<string, string?> { ["Replication:LiveIntervalSeconds"] = "0" });
        await using var offScope = off.Scope();
        Assert.Null(await offScope.ServiceProvider.GetRequiredService<IReplicationService>().PublishLiveAsync());
    }

    /// <summary>Mesma variável ARGUS_TEST_PG: o envio leve publica a abertura e o fechamento da doca sem esperar o ciclo completo.</summary>
    [Fact]
    public async Task Live_publish_sends_open_and_close_between_full_cycles()
    {
        var cs = Environment.GetEnvironmentVariable("ARGUS_TEST_PG");
        if (string.IsNullOrEmpty(cs))
            return;
        await using (var conn = new NpgsqlConnection(cs))
        {
            await conn.OpenAsync();
            await new NpgsqlCommand("drop schema if exists argus cascade", conn).ExecuteNonQueryAsync();
        }

        await using var db = await TestDatabase.CreateAsync();
        var t0 = DateTime.UtcNow.AddMinutes(-20);
        int cameraId;
        await using (var scope = db.Scope())
        {
            var sp = scope.ServiceProvider;
            cameraId = (await sp.GetRequiredService<ICameraService>().CreateAsync("Doca P3285", "127.0.0.1", 554, 443)).Id;
            await sp.GetRequiredService<IDockMappingService>().CreateAsync(cameraId, "1", "D01", t0.AddHours(-1), null);
            var replication = sp.GetRequiredService<IReplicationService>();
            await replication.UpdateAsync(true, cs, null, false);
            Assert.True(await replication.RunOnceAsync() is not null, (await replication.GetStatusAsync()).LastError);
        }

        await using var check = new NpgsqlConnection(cs);
        await check.OpenAsync();
        async Task<string?> StatusAsync() => (string?)await new NpgsqlCommand(
            "select end_status || ' ' || coalesce(level, '-') from argus.dock_stays where dock_code = 'D01' order by start_utc desc limit 1", check).ExecuteScalarAsync();

        // Eventos em ordem no tempo: de "startAgo" segundos atrás, um por segundo, durante "seconds".
        var now = DateTime.UtcNow;
        async Task<int?> PublishAsync(int startAgo, int seconds, bool occupied)
        {
            await using var scope = db.Scope();
            var ctx = scope.ServiceProvider.GetRequiredService<CollectorDbContext>();
            AddEvents(ctx, cameraId, now.AddSeconds(-startAgo), 0, seconds, occupied);
            await ctx.SaveChangesAsync();
            db.Provider.GetRequiredService<Core.Overlay.DockStatusCache>().ComputedAtUtc = null;
            return await scope.ServiceProvider.GetRequiredService<IReplicationService>().PublishLiveAsync();
        }

        Assert.Equal(1, await PublishAsync(152, 90, occupied: true));                // Ocupada por 90 s: Amarelo, sem ciclo completo.
        Assert.Equal("Open Amarelo", await StatusAsync());
        Assert.Equal(0, await PublishAsync(62, 1, occupied: true));                  // Nada mudou para o painel: nada é enviado.
        Assert.Equal(1, await PublishAsync(61, 60, occupied: false));                // Vazia além da tolerância: fechada.
        Assert.StartsWith("Closed", await StatusAsync());
    }

    private static void AddEvents(CollectorDbContext ctx, int cameraId, DateTime t0, int from, int to, bool occupied)
    {
        for (var i = from; i < to; i++)
        {
            var time = t0.AddSeconds(i);
            var raw = new RawMessage
            {
                CameraId = cameraId, ReceivedAtUtc = time, Format = "xml", Payload = Encoding.UTF8.GetBytes("<x/>"),
                PayloadSha256 = Guid.NewGuid().ToString("N"), ParseStatus = ParseStatus.Parsed
            };
            var e = new MetadataEvent { RawMessage = raw, CameraId = cameraId, ReceivedAtUtc = time, CameraTimeUtc = time, ScenarioKey = "1", AnalyticsEventType = "" };
            e.Items.Add(new MetadataEventItem { Group = MessageItemGroup.Data, Name = "total", Value = occupied ? "1" : "0" });
            ctx.MetadataEvents.Add(e);
        }
    }

    private static void AddEvents(CollectorDbContext ctx, int cameraId, DateTime t0, int from, int to)
    {
        for (var i = from; i < to; i++)
        {
            var time = t0.AddSeconds(i);
            var raw = new RawMessage
            {
                CameraId = cameraId, ReceivedAtUtc = time, Format = "xml", Payload = Encoding.UTF8.GetBytes("<x/>"),
                PayloadSha256 = Guid.NewGuid().ToString("N"), ParseStatus = ParseStatus.Parsed
            };
            var e = new MetadataEvent { RawMessage = raw, CameraId = cameraId, ReceivedAtUtc = time, CameraTimeUtc = time, ScenarioKey = "1", AnalyticsEventType = "" };
            e.Items.Add(new MetadataEventItem { Group = MessageItemGroup.Data, Name = "total", Value = i < 1400 ? "1" : "0" });
            ctx.MetadataEvents.Add(e);
        }
    }
}
