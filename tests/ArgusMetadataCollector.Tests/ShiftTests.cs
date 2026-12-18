using System.Net;
using System.Net.Http.Json;
using Npgsql;
using RMTecnologia.ArgusMetadataCollector.Core.Docks;
using RMTecnologia.ArgusMetadataCollector.Core.Helpers;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Replication;
using RMTecnologia.ArgusMetadataCollector.Core.Shifts;
using Xunit;

namespace RMTecnologia.ArgusMetadataCollector.Tests;

public class ShiftTests
{
    private static readonly DateOnly Reference = new(2026, 12, 17);
    private static readonly ShiftConfig TwoShifts = ShiftCalculator.Default(Reference);
    private static readonly ShiftConfigVersion[] Versions = { new(new DateOnly(2026, 12, 1), TwoShifts, DateTime.UnixEpoch) };
    private static readonly ShiftOverride[] NoOverrides = Array.Empty<ShiftOverride>();

    private static DateTime Local(string value) => DateTime.Parse(value, System.Globalization.CultureInfo.InvariantCulture);

    private static string Describe(ShiftAssignment? a) => a is null ? "-" : $"{a.ShiftDate:yyyy-MM-dd} {a.ShiftCode} {string.Join("+", a.Teams)}";

    [Theory]
    [InlineData("2026-12-17 06:00", "2026-12-17 D A")]
    [InlineData("2026-12-17 17:59", "2026-12-17 D A")]
    [InlineData("2026-12-17 18:00", "2026-12-17 N C")]
    [InlineData("2026-12-18 02:30", "2026-12-17 N C")] // noite vale pela data em que começou
    [InlineData("2026-12-18 05:59", "2026-12-17 N C")]
    [InlineData("2026-12-18 06:00", "2026-12-18 D B")] // revezamento dia sim, dia não
    [InlineData("2026-12-18 23:00", "2026-12-18 N D")]
    [InlineData("2026-12-19 12:00", "2026-12-19 D A")]
    [InlineData("2026-12-16 12:00", "2026-12-16 D B")] // antes da data de referência o ciclo continua para trás
    [InlineData("2026-12-15 20:00", "2026-12-15 N C")]
    [InlineData("2026-11-30 12:00", "-")]              // antes da primeira versão não há turno
    public void Two_twelve_hour_shifts_alternate_teams_daily(string local, string expected) =>
        Assert.Equal(expected, Describe(ShiftCalculator.Resolve(Versions, NoOverrides, Local(local))));

    [Fact]
    public void Rotation_can_keep_each_team_for_several_days_and_teams_can_work_together()
    {
        var config = ShiftCalculator.Normalize(new ShiftConfig(new[]
        {
            new ShiftDefinition("d", " Dia ", "6:00", new[] { "A", "B" }, ShiftTeamMode.Alternate, Reference, 2),
            new ShiftDefinition("N", "Noite", "18:00", new[] { "C", "D" }, ShiftTeamMode.Together, null, 0),
        }));
        Assert.Equal(("D", "Dia", "06:00", 1), (config.Shifts[0].Code, config.Shifts[0].Name, config.Shifts[0].Start, config.Shifts[1].DaysPerTeam));

        var versions = new[] { new ShiftConfigVersion(Reference, config, DateTime.UnixEpoch) };
        var days = Enumerable.Range(0, 5).Select(i => Describe(ShiftCalculator.Resolve(versions, NoOverrides, Local("2026-12-17 12:00").AddDays(i))));
        Assert.Equal(new[] { "2026-12-17 D A", "2026-12-18 D A", "2026-12-19 D B", "2026-12-20 D B", "2026-12-21 D A" }, days);
        Assert.Equal("2026-12-17 N C+D", Describe(ShiftCalculator.Resolve(versions, NoOverrides, Local("2026-12-18 01:00"))));
    }

    [Fact]
    public void Day_override_wins_and_a_new_version_only_applies_from_its_date()
    {
        var manual = new ShiftConfig(new[] { new ShiftDefinition("U", "Único", "00:00", new[] { "X", "Y" }, ShiftTeamMode.Manual, null, 1) });
        var versions = Versions.Append(new ShiftConfigVersion(new DateOnly(2027, 1, 1), manual, DateTime.UnixEpoch)).ToArray();
        var overrides = new[]
        {
            new ShiftOverride(new DateOnly(2026, 12, 18), "D", new[] { "A" }, "troca", DateTime.UnixEpoch),
            new ShiftOverride(new DateOnly(2027, 1, 2), "U", new[] { "Y" }, null, DateTime.UnixEpoch),
        };

        Assert.Equal("2026-12-18 D A", Describe(ShiftCalculator.Resolve(versions, overrides, Local("2026-12-18 10:00"))));
        Assert.True(ShiftCalculator.Resolve(versions, overrides, Local("2026-12-18 10:00"))!.Overridden);
        Assert.Equal("2026-12-18 N D", Describe(ShiftCalculator.Resolve(versions, overrides, Local("2026-12-18 20:00"))));
        Assert.Equal("2026-12-31 N C", Describe(ShiftCalculator.Resolve(versions, overrides, Local("2026-12-31 23:00"))));
        Assert.Equal("2027-01-01 U ", Describe(ShiftCalculator.Resolve(versions, overrides, Local("2027-01-01 03:00")))); // sem turma: informada dia a dia
        Assert.Equal("2027-01-02 U Y", Describe(ShiftCalculator.Resolve(versions, overrides, Local("2027-01-02 03:00"))));

        var preview = ShiftCalculator.Preview(versions, overrides, new DateOnly(2026, 12, 31), 2);
        Assert.Equal(new[] { "2026-12-31 D A", "2026-12-31 N C", "2027-01-01 U " }, preview.Select(Describe));
        Assert.Equal(("06:00", "18:00"), (preview[0].Start, preview[0].End));
        Assert.Equal(("18:00", "06:00"), (preview[1].Start, preview[1].End));
    }

    [Theory]
    [InlineData("", "Dia", "06:00", "A", "código")]
    [InlineData("D", "", "06:00", "A", "nome")]
    [InlineData("D", "Dia", "25:00", "A", "Início")]
    [InlineData("D", "Dia", "06:00", "", "ao menos uma turma")]
    [InlineData("D", "Dia", "06:00", "A,a", "repetida")]
    public void Invalid_shift_is_refused_with_a_message(string code, string name, string start, string teams, string expected)
    {
        var config = new ShiftConfig(new[]
        {
            new ShiftDefinition(code, name, start, teams.Split(',', StringSplitOptions.RemoveEmptyEntries), ShiftTeamMode.Together, null, 1),
        });
        Assert.Contains(expected, Assert.Throws<ArgumentException>(() => ShiftCalculator.Normalize(config)).Message);
    }

    [Fact]
    public void Config_as_a_whole_is_checked()
    {
        ShiftDefinition Shift(string code, string start, ShiftTeamMode mode = ShiftTeamMode.Together, DateOnly? reference = null) =>
            new(code, "Turno " + code, start, new[] { "A", "B" }, mode, reference, 1);

        Assert.Contains("ao menos um turno", Assert.Throws<ArgumentException>(() => ShiftCalculator.Normalize(new ShiftConfig(Array.Empty<ShiftDefinition>()))).Message);
        Assert.Contains("mesmo código", Assert.Throws<ArgumentException>(() => ShiftCalculator.Normalize(new ShiftConfig(new[] { Shift("D", "06:00"), Shift("d", "18:00") }))).Message);
        Assert.Contains("mesmo horário", Assert.Throws<ArgumentException>(() => ShiftCalculator.Normalize(new ShiftConfig(new[] { Shift("D", "06:00"), Shift("N", "6:00") }))).Message);
        Assert.Contains("data de referência", Assert.Throws<ArgumentException>(() =>
            ShiftCalculator.Normalize(new ShiftConfig(new[] { Shift("D", "06:00", ShiftTeamMode.Alternate) }))).Message);
        // Turnos saem em ordem de início.
        Assert.Equal(new[] { "D", "N" }, ShiftCalculator.Normalize(new ShiftConfig(new[] { Shift("N", "18:00"), Shift("D", "06:00") })).Shifts.Select(s => s.Code));
    }

    /// <summary>
    /// Contra um Postgres real (ARGUS_TEST_PG, como em ReplicationTests): grava a configuração pelo coletor, aplica docs/turnos-turmas.sql e
    /// confere que a função SQL classifica cada instante igual ao coletor, e que as pesquisas filtram por data, hora, turno e turma.
    /// </summary>
    [Fact]
    public async Task Supabase_classifies_and_searches_like_the_collector_in_postgres()
    {
        var cs = Environment.GetEnvironmentVariable("ARGUS_TEST_PG");
        if (string.IsNullOrEmpty(cs))
            return;
        await using var source = PostgresTarget.CreateDataSource(cs, null, 30);
        async Task Sql(string sql)
        {
            await using var command = source.CreateCommand(sql);
            await command.ExecuteNonQueryAsync();
        }
        async Task<List<string>> Rows(string sql)
        {
            var rows = new List<string>();
            await using var command = source.CreateCommand(sql);
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                rows.Add(reader.GetString(0));
            return rows;
        }

        await Sql("drop schema if exists argus cascade; drop view if exists public.v_dock_stays cascade;");
        var collector = Guid.NewGuid();
        var writer = new ReplicaWriter(source, collector);
        await writer.EnsureSchemaAsync(default);
        await writer.UpsertCollectorAsync("teste", "0", DateTime.UtcNow, default);
        await writer.SyncCamerasAsync(new[] { new Camera { Id = 1, Name = "Doca", Host = "10.0.0.1" } }, default);
        // O mínimo do painel de que as pesquisas dependem.
        await Sql("""
            create view public.v_dock_stays as
            select s.collector_id, s.camera_id, c.name as camera_name, s.dock_code, s.start_utc, s.end_utc, round(s.duration_seconds)::integer as duration_seconds,
                   s.level, s.end_status, true as counts
            from argus.dock_stays s left join argus.cameras c on c.collector_id = s.collector_id and c.id = s.camera_id
            """);

        var store = new ShiftStore(source, collector);
        Assert.True(await store.IsReadyAsync(default));
        var second = ShiftCalculator.Normalize(new ShiftConfig(new[]
        {
            new ShiftDefinition("M", "Manhã", "05:30", new[] { "A", "B", "E" }, ShiftTeamMode.Alternate, new DateOnly(2027, 1, 3), 2),
            new ShiftDefinition("T", "Tarde", "13:30", new[] { "C", "D" }, ShiftTeamMode.Together, null, 1),
            new ShiftDefinition("X", "Madrugada", "21:30", new[] { "F", "G" }, ShiftTeamMode.Manual, null, 1),
        }));
        await store.SaveVersionAsync(new DateOnly(2026, 12, 1), TwoShifts, default);
        await store.SaveVersionAsync(new DateOnly(2027, 1, 1), second, default);
        await store.SaveOverrideAsync(new DateOnly(2026, 12, 18), "D", new[] { "A" }, "troca", default);
        await store.SaveOverrideAsync(new DateOnly(2027, 1, 2), "X", new[] { "G" }, null, default);
        await store.SaveOverrideAsync(new DateOnly(2026, 12, 25), "N", new[] { "C" }, null, default);
        Assert.True(await store.DeleteOverrideAsync(new DateOnly(2026, 12, 25), "N", default));
        Assert.False(await store.DeleteOverrideAsync(new DateOnly(2026, 12, 25), "N", default));

        var versions = await store.LoadVersionsAsync(default);
        var overrides = await store.LoadOverridesAsync(new DateOnly(2026, 1, 1), default);
        Assert.Equal(new[] { TwoShifts.Shifts.Count, second.Shifts.Count }, versions.Select(v => v.Config.Shifts.Count));
        Assert.Equal(second.Shifts[0], versions[1].Config.Shifts[0] with { Teams = second.Shifts[0].Teams });
        Assert.Equal(new[] { "A", "B", "E" }, versions[1].Config.Shifts[0].Teams);
        Assert.Equal(2, overrides.Count);
        Assert.Equal(new[] { "override-deleted", "override-saved", "override-saved", "override-saved", "config-saved", "config-saved" },
            (await store.LoadLogAsync(default)).Select(l => l.Action));

        await Sql(await File.ReadAllTextAsync(DocsFile("turnos-turmas.sql")));
        await Sql(await File.ReadAllTextAsync(DocsFile("turnos-turmas.sql"))); // pode ser rodado de novo

        // Mesma classificação nos dois lados, de 25/11/2026 a 20/01/2027, a cada 97 minutos.
        var first = new DateTime(2026, 11, 25, 0, 0, 0, DateTimeKind.Utc);
        var instants = Enumerable.Range(0, 850).Select(i => first.AddMinutes(97 * i)).ToArray();
        var expected = instants.Select(t => Describe(ShiftCalculator.Resolve(versions, overrides, TimeZoneInfo.ConvertTimeFromUtc(t, BrazilTime.SaoPaulo)))).ToList();
        var actual = new List<string>();
        await using (var command = source.CreateCommand("""
            select coalesce((select to_char(t.shift_date, 'YYYY-MM-DD') || ' ' || t.shift_code || ' ' || array_to_string(t.teams, '+')
                             from public.turno_turma(@c, i.ts) t), '-')
            from unnest(@ts) with ordinality as i(ts, n) order by i.n
            """))
        {
            command.Parameters.Add(new NpgsqlParameter<Guid>("c", collector));
            command.Parameters.Add(new NpgsqlParameter<DateTime[]>("ts", instants));
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
                actual.Add(reader.GetString(0));
        }
        Assert.Equal(expected, actual);
        Assert.Contains("-", actual);
        Assert.Contains("2026-12-18 D A", actual);
        Assert.Contains(actual, x => x.EndsWith(" T C+D", StringComparison.Ordinal));
        Assert.Contains(actual, x => x.EndsWith(" X ", StringComparison.Ordinal));
        Assert.Contains("2027-01-02 X G", actual);

        // Permanências (horário de Brasília = UTC-3): dia 17 com a turma A, noite do dia 17 com a C (uma delas já no dia 18) e dia 18 ajustado para A.
        DockStay Stay(string dock, string startUtc, int minutes, string level, DockStayEnd end = DockStayEnd.Closed)
        {
            var start = DateTime.SpecifyKind(Local(startUtc), DateTimeKind.Utc);
            return new DockStay(1, dock, start, start.AddMinutes(minutes), minutes * 60, level, end, false, 0, 0);
        }
        await writer.ReplaceStaysAsync(new ReplicaStayBatch(first, Array.Empty<DockReplaceFrom>(), new[]
        {
            Stay("D01", "2026-12-17 13:00", 30, "Amarelo"),   // 10:00 local
            Stay("D01", "2026-12-17 20:40", 80, "Roxo"),      // 17:40 local: entra no turno do dia e sai no da noite
            Stay("D02", "2026-12-17 22:00", 45, "Laranja"),   // 19:00 local
            Stay("D01", "2026-12-18 05:30", 60, "Vermelho"),  // 02:30 local do dia 18: noite do dia 17
            Stay("D01", "2026-12-18 12:00", 20, "Amarelo", DockStayEnd.Open), // 09:00 local do dia 18
        }, new DockStayParameters(60, 60, 120, "total", RMTecnologia.ArgusMetadataCollector.Core.Configuration.DockStaySettings.DefaultLevels)),
            DateTime.UtcNow, default);

        const string Columns = "doca || ' ' || to_char(entrada, 'DD HH24:MI') || ' ' || to_char(data_turno, 'DD') || ' ' || turno || ' ' || array_to_string(turmas, '+')";
        Assert.Equal(new[] { "D01 17 10:00 17 D A", "D01 17 17:40 17 D A", "D02 17 19:00 17 N C", "D01 18 02:30 17 N C" },
            await Rows($"select {Columns} from public.pesquisa_permanencias('2026-12-17', '2026-12-17')"));
        Assert.Equal(new[] { "D01 18 09:00 18 D A" }, await Rows($"select {Columns} from public.pesquisa_permanencias('2026-12-18', '2026-12-18')"));
        Assert.Equal(new[] { "D02 17 19:00 17 N C", "D01 18 02:30 17 N C" },
            await Rows($"select {Columns} from public.pesquisa_permanencias('2026-12-17', '2026-12-18', p_turno => 'n')"));
        Assert.Equal(new[] { "D01 17 10:00 17 D A", "D01 17 17:40 17 D A", "D01 18 09:00 18 D A" },
            await Rows($"select {Columns} from public.pesquisa_permanencias('2026-12-17', '2026-12-18', p_turma => 'a')"));
        Assert.Empty(await Rows($"select {Columns} from public.pesquisa_permanencias('2026-12-17', '2026-12-18', p_turma => 'B')"));
        Assert.Equal(new[] { "D02 17 19:00 17 N C" },
            await Rows($"select {Columns} from public.pesquisa_permanencias('2026-12-17', '2026-12-18', p_doca => 'd02')"));
        Assert.Equal(new[] { "D01 17 17:40 17 D A", "D02 17 19:00 17 N C" },
            await Rows($"select {Columns} from public.pesquisa_permanencias('2026-12-17', '2026-12-18', p_hora_de => '17:00', p_hora_ate => '20:00')"));
        Assert.Equal(new[] { "D02 17 19:00 17 N C", "D01 18 02:30 17 N C" }, // faixa que atravessa a meia-noite
            await Rows($"select {Columns} from public.pesquisa_permanencias('2026-12-17', '2026-12-18', p_hora_de => '18:00', p_hora_ate => '05:59')"));
        Assert.Contains("93 dias", (await Assert.ThrowsAsync<PostgresException>(() =>
            Rows("select doca from public.pesquisa_permanencias('2026-01-01', '2026-12-31')"))).MessageText);

        Assert.Equal(new[]
        {
            "Todos Todas 5 4 52.5 3 2 1", "D Todas 3 2 55.0 1 1 1", "D A 3 2 55.0 1 1 1", "N Todas 2 2 52.5 2 1 0", "N C 2 2 52.5 2 1 0",
        }, await Rows("""
            select turno || ' ' || turma || ' ' || permanencias || ' ' || concluidas || ' ' || mediana_min || ' ' || acima_laranja || ' ' || acima_vermelho
                   || ' ' || acima_roxo
            from public.resumo_turnos('2026-12-17', '2026-12-18')
            """));

        // Legenda do painel: a configuração em vigor hoje (a de 2027 só vale depois), com o fim de cada turno e a turma de hoje.
        var todayLocal = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, BrazilTime.SaoPaulo);
        var inForce = ShiftCalculator.VersionFor(versions, DateOnly.FromDateTime(todayLocal))?.Config.Shifts ?? Array.Empty<ShiftDefinition>();
        var legend = inForce.Select((s, i) =>
            $"{s.Code} {s.Name} {s.Start}-{inForce[(i + 1) % inForce.Count].Start} {string.Join("+", s.Teams)} {s.Mode.ToString().ToLowerInvariant()} " +
            $"{s.ReferenceDate:yyyy-MM-dd} {s.DaysPerTeam} hoje " +
            string.Join("+", ShiftCalculator.Resolve(versions, overrides, todayLocal.Date + TimeOnly.Parse(s.Start).ToTimeSpan())!.Teams)).ToList();
        Assert.NotEmpty(legend);
        Assert.Equal(legend, await Rows("""
            select turno || ' ' || turno_nome || ' ' || inicio || '-' || fim || ' ' || array_to_string(turmas, '+') || ' ' || modo || ' '
                   || coalesce(to_char(referencia, 'YYYY-MM-DD'), '') || ' ' || dias_por_turma || ' hoje ' || array_to_string(turmas_hoje, '+')
            from public.turnos_configurados()
            """));

        await Sql(await File.ReadAllTextAsync(DocsFile("turnos-turmas-desfazer.sql")));
        Assert.Equal(new[] { "false" }, await Rows("select (to_regprocedure('public.turno_turma(uuid, timestamptz)') is not null)::text"));
        Assert.Equal(2, (await store.LoadVersionsAsync(default)).Count); // desfazer não apaga a configuração
    }

    [Fact]
    public async Task Api_reports_unavailable_without_supabase_and_refuses_to_save()
    {
        await using var host = await ApiHost.StartAsync();
        var body = await (await host.Client.GetAsync("/api/shifts")).Content.ReadAsStringAsync();
        Assert.Contains("\"available\":false", body);
        Assert.Contains("Configure a conexão com o Supabase", body);

        var save = await host.Client.PutAsJsonAsync("/api/shifts/versions/2026-12-01", new { shifts = new[] { new { code = "D", name = "Dia", start = "06:00", teams = new[] { "A" }, mode = "Together" } } });
        Assert.Equal(HttpStatusCode.Conflict, save.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await host.Client.PutAsJsonAsync("/api/shifts/versions/01-12-2026", new { shifts = Array.Empty<object>() })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await host.Client.PutAsJsonAsync("/api/shifts/versions/2026-12-01", new { shifts = Array.Empty<object>() })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await host.Client.GetAsync("/api/shifts?from=ontem")).StatusCode);
    }

    /// <summary>Mesma variável ARGUS_TEST_PG: a API grava e lê a configuração no Postgres, criando as tabelas quando tem permissão.</summary>
    [Fact]
    public async Task Api_saves_and_reads_shifts_in_postgres()
    {
        var cs = Environment.GetEnvironmentVariable("ARGUS_TEST_PG");
        if (string.IsNullOrEmpty(cs))
            return;
        await using (var conn = new NpgsqlConnection(cs))
        {
            await conn.OpenAsync();
            await new NpgsqlCommand("drop schema if exists argus cascade", conn).ExecuteNonQueryAsync();
        }
        await using var host = await ApiHost.StartAsync();
        Assert.Equal(HttpStatusCode.OK, (await host.Client.PutAsJsonAsync("/api/replication", new { enabled = false, connectionString = cs })).StatusCode);

        var shifts = new object[]
        {
            new { code = "n", name = "Turno da noite", start = "18:00", teams = new[] { "C", "D" }, mode = "Together" },
            new { code = "d", name = "Turno do dia", start = "06:00", teams = new[] { "A", "B" }, mode = "Alternate", referenceDate = "2026-12-17", daysPerTeam = 1 },
        };
        var saved = await host.Client.PutAsJsonAsync("/api/shifts/versions/2026-12-01", new { shifts });
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());
        var missingReference = await host.Client.PutAsJsonAsync("/api/shifts/versions/2026-12-01",
            new { shifts = new[] { new { code = "D", name = "Dia", start = "06:00", teams = new[] { "A", "B" }, mode = "Alternate" } } });
        Assert.Equal(HttpStatusCode.BadRequest, missingReference.StatusCode);
        Assert.Contains("revezamento do turno D", await missingReference.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, (await host.Client.PutAsJsonAsync("/api/shifts/overrides/2026-12-18/d", new { teams = new[] { "a" }, note = " troca " })).StatusCode);
        var wrongTeam = await host.Client.PutAsJsonAsync("/api/shifts/overrides/2026-12-18/D", new { teams = new[] { "C" } });
        Assert.Equal(HttpStatusCode.BadRequest, wrongTeam.StatusCode);
        Assert.Contains("pertence ao turno Turno do dia", await wrongTeam.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await host.Client.PutAsJsonAsync("/api/shifts/overrides/2026-11-01/D", new { teams = new[] { "A" } })).StatusCode);

        var view = await host.Client.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/shifts?from=2026-12-17&days=2");
        var data = view.GetProperty("data");
        Assert.True(data.GetProperty("available").GetBoolean());
        Assert.Equal("Alternate", data.GetProperty("versions")[0].GetProperty("config").GetProperty("shifts")[0].GetProperty("mode").GetString());
        Assert.Equal(new[] { "2026-12-17 D A False", "2026-12-17 N C+D False", "2026-12-18 D A True", "2026-12-18 N C+D False" },
            data.GetProperty("preview").EnumerateArray().Select(p => $"{p.GetProperty("shiftDate").GetString()} {p.GetProperty("shiftCode").GetString()} " +
                $"{string.Join("+", p.GetProperty("teams").EnumerateArray().Select(t => t.GetString()))} {p.GetProperty("overridden").GetBoolean()}"));
        Assert.Equal("troca", data.GetProperty("overrides")[0].GetProperty("note").GetString());
        Assert.Equal(new[] { "override-saved", "config-saved" }, data.GetProperty("log").EnumerateArray().Select(l => l.GetProperty("action").GetString()));

        Assert.Equal(HttpStatusCode.OK, (await host.Client.DeleteAsync("/api/shifts/overrides/2026-12-18/D")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.DeleteAsync("/api/shifts/overrides/2026-12-18/D")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.DeleteAsync("/api/shifts/versions/2026-12-01")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await host.Client.DeleteAsync("/api/shifts/versions/2026-12-01")).StatusCode);
    }

    private static string DocsFile(string name)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "docs", name);
            if (File.Exists(path))
                return path;
        }
        throw new FileNotFoundException(name);
    }
}
