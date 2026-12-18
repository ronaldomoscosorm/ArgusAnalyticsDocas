using Npgsql;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;
using RMTecnologia.ArgusMetadataCollector.Core.Docks;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Replication;
using RMTecnologia.ArgusMetadataCollector.Core.Shifts;
using Xunit;

namespace RMTecnologia.ArgusMetadataCollector.Tests;

public class IndicatorShiftTests
{
    /// <summary>
    /// Contra um Postgres real (ARGUS_TEST_PG): aplica os indicadores originais, depois docs/indicadores-turnos.sql, e confere que o
    /// período anterior à configuração dos turnos mantém os mesmos números (só o nome do turno muda), que o período configurado sai
    /// por turno e turma, e que desfazer devolve o resultado original.
    /// </summary>
    [Fact]
    public async Task Indicators_follow_configured_shifts_and_teams_in_postgres()
    {
        var cs = Environment.GetEnvironmentVariable("ARGUS_TEST_PG");
        if (string.IsNullOrEmpty(cs))
            return;
        await using var source = PostgresTarget.CreateDataSource(cs, null, 60);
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
                rows.Add(reader.IsDBNull(0) ? "" : reader.GetString(0));
            return rows;
        }
        Task Doc(string name) => DocAsync(Sql, name);

        await Sql("""
            drop schema if exists argus cascade;
            drop function if exists public.kpi_docas(date, date, boolean, text), public.heatmap_docas(date, date, text, boolean, text),
                public.pareto_excessos(date, date, text, integer, boolean, text), public.kpi_docas(date, date, boolean),
                public.heatmap_docas(date, date, text, boolean), public.pareto_excessos(date, date, text, integer, boolean),
                public.dock_hourly(date, date, boolean), public.gerar_relatorio_semanal(date), public.turno_indicador(uuid, timestamptz) cascade;
            drop view if exists public.v_stay_facts, public.v_stays_turno, public.v_dock_stays, public.v_dock_status cascade;
            drop table if exists public.weekly_reports, public.shift_settings cascade;
            """);
        // Os papéis do Supabase que os scripts citam nas permissões.
        await Sql("""
            do $$ begin
              if not exists (select 1 from pg_roles where rolname = 'anon') then create role anon nologin; end if;
              if not exists (select 1 from pg_roles where rolname = 'authenticated') then create role authenticated nologin; end if;
            end $$;
            """);
        var collector = Guid.NewGuid();
        var writer = new ReplicaWriter(source, collector);
        await writer.EnsureSchemaAsync(default);
        await writer.UpsertCollectorAsync("teste", "0", DateTime.UtcNow, default);
        await writer.SyncCamerasAsync(new[] { new Camera { Id = 1, Name = "Doca", Host = "10.0.0.1" } }, default);
        // O mínimo do painel de que os indicadores dependem.
        await Sql("""
            create view public.v_dock_stays as
            select s.collector_id, s.camera_id, c.name as camera_name, s.dock_code, s.start_utc, s.end_utc, round(s.duration_seconds)::integer as duration_seconds,
                   s.level, s.end_status, true as counts
            from argus.dock_stays s left join argus.cameras c on c.collector_id = s.collector_id and c.id = s.camera_id;
            create view public.v_dock_status as select distinct s.dock_code, true as enabled from argus.dock_stays s;
            """);

        // Permanências de 08 a 10/06/2026 (horário de Brasília = UTC-3). Os turnos são configurados a partir de 10/06.
        DockStay Stay(string dock, string startUtc, int minutes)
        {
            var start = DateTime.SpecifyKind(DateTime.Parse(startUtc, System.Globalization.CultureInfo.InvariantCulture), DateTimeKind.Utc);
            var level = minutes >= 71 ? "Roxo" : minutes >= 56 ? "Vermelho" : minutes >= 41 ? "Laranja" : "Amarelo";
            return new DockStay(1, dock, start, start.AddMinutes(minutes), minutes * 60, level, DockStayEnd.Closed, false, 0, 0);
        }
        await writer.ReplaceStaysAsync(new ReplicaStayBatch(new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc), Array.Empty<DockReplaceFrom>(), new[]
        {
            Stay("D01", "2026-06-08 10:00", 30), Stay("D01", "2026-06-08 12:00", 90), Stay("D02", "2026-06-08 19:00", 50),  // 07:00, 09:00 e 16:00 locais
            Stay("D01", "2026-06-09 02:00", 45), Stay("D01", "2026-06-09 14:00", 20), Stay("D02", "2026-06-09 23:30", 75),  // 23:00 (dia 8), 11:00 e 20:30
            Stay("D01", "2026-06-10 10:00", 30), Stay("D01", "2026-06-10 13:00", 100), Stay("D02", "2026-06-10 20:00", 60), // DIA do dia 10 (turma A)
            Stay("D01", "2026-06-10 22:00", 50), Stay("D01", "2026-06-11 05:00", 80),                                       // NOITE do dia 10 (turma C)
            Stay("D01", "2026-06-11 12:00", 44),                                                                            // DIA do dia 11 (turma B)
        }, new DockStayParameters(60, 60, 120, "total", DockStaySettings.DefaultLevels)), DateTime.UtcNow, default);

        await Doc("indicadores-eficiencia.sql");
        await Doc("turnos-turmas.sql");
        // O script de desfazer recria os indicadores como estão no Supabase (mais novos que os de indicadores-eficiencia.sql): é a referência.
        await Doc("indicadores-turnos-desfazer.sql");
        await new ShiftStore(source, collector).SaveVersionAsync(new DateOnly(2026, 6, 10), ShiftCalculator.Default(new DateOnly(2026, 6, 10)), default);

        const string Kpi = "select doca || '|' || turno || '|' || (to_jsonb(k) - 'doca' - 'turno')::text from public.kpi_docas('{0}', '{1}') k order by 1";
        const string Heat = "select to_jsonb(h)::text from public.heatmap_docas('{0}', '{1}') h order by 1";
        const string Pareto = "select to_jsonb(p)::text from public.pareto_excessos('{0}', '{1}', '{2}') p order by 1";
        string Old(string sql) => string.Format(sql, "2026-06-08", "2026-06-09", "doca");
        var kpiBefore = await Rows(Old(Kpi));
        var heatBefore = await Rows(Old(Heat));
        var paretoBefore = await Rows(Old(Pareto));
        Assert.Contains(kpiBefore, r => r.StartsWith("Todas|A|", StringComparison.Ordinal));

        await Doc("indicadores-turnos.sql");
        await Doc("indicadores-turnos.sql"); // pode ser rodado de novo

        // Antes da configuração: mesmos números, com o turno antigo marcado como "(8 h)".
        string Renamed(string row) => System.Text.RegularExpressions.Regex.Replace(row, @"^([^|]+)\|([ABC])\|", "$1|$2 (8 h)|");
        Assert.Equal(kpiBefore.Select(Renamed).Order(StringComparer.Ordinal), (await Rows(Old(Kpi))).Order(StringComparer.Ordinal));
        Assert.Equal(heatBefore, await Rows(Old(Heat)));
        Assert.Equal(paretoBefore, await Rows(Old(Pareto)));

        // Depois da configuração: turnos D (dia) e N (noite), com a permanência das 02:00 do dia 11 no turno da noite do dia 10.
        const string Shifts = "select turno || ' ' || permanencias || ' ' || coalesce(mediana_min::text, '-') || ' ' || acima_laranja from public.kpi_docas('2026-06-10', '2026-06-11'{0}) where doca = 'Todas' order by turno";
        Assert.Equal(new[] { "D 4 52.0 3", "N 2 65.0 2", "Todos 6 55.0 5" }, await Rows(string.Format(Shifts, "")));
        Assert.Equal(new[] { "D 3 60.0 2", "Todos 3 60.0 2" }, await Rows(string.Format(Shifts, ", p_turma => 'a'")));
        Assert.Equal(new[] { "D 1 44.0 1", "Todos 1 44.0 1" }, await Rows(string.Format(Shifts, ", p_turma => 'B'")));
        Assert.Equal(new[] { "N 2 65.0 2", "Todos 2 65.0 2" }, await Rows(string.Format(Shifts, ", p_turma => 'C'")));

        // Ocupação de uma turma: só as horas dos turnos dela. A turma A trabalhou 12 h no dia 10 (06:00 às 18:00).
        Assert.Equal(new[] { "24.0", "12.0" }, await Rows("""
            select horas_observadas::text from public.kpi_docas('2026-06-10', '2026-06-10', p_turma => 'A') where turno = 'Todos' and doca in ('Todas', 'D01')
            order by doca desc
            """));
        Assert.Equal(new[] { "12" }, await Rows("select count(*)::text from public.heatmap_docas('2026-06-10', '2026-06-10', 'D01', p_turma => 'A')"));
        Assert.Equal(new[] { "24" }, await Rows("select count(*)::text from public.heatmap_docas('2026-06-10', '2026-06-10', 'D01')"));

        Assert.Equal(new[] { "Turma A 2 3", "Turma C 2 2", "Turma B 1 1" }, await Rows("""
            select categoria || ' ' || ocorrencias || ' ' || permanencias from public.pareto_excessos('2026-06-10', '2026-06-11', 'turma')
            """));
        Assert.Equal(new[] { "Turno D", "Turno N" },
            (await Rows("select categoria from public.pareto_excessos('2026-06-10', '2026-06-11', 'turno')")).Order(StringComparer.Ordinal));
        Assert.Equal(new[] { "D01" }, await Rows("select categoria from public.pareto_excessos('2026-06-10', '2026-06-11', 'doca', p_turma => 'C')"));
        // Período que atravessa a data da configuração: turnos antigos e novos lado a lado.
        Assert.Equal(new[] { "A (8 h)", "B (8 h)", "C (8 h)", "D", "N", "Todos" },
            await Rows("select turno from public.kpi_docas('2026-06-08', '2026-06-11') where doca = 'Todas' order by turno"));

        // O relatório semanal segue funcionando, agora com os turnos configurados.
        await Sql("select public.gerar_relatorio_semanal('2026-06-10')");
        Assert.Equal(new[] { "true" }, await Rows("""
            select (data->'kpis' @> '[{"turno": "N"}]' and data->'pareto_turno' @> '[{"categoria": "Turno D"}]')::text
            from public.weekly_reports where week_start = '2026-06-08'
            """));

        await Doc("indicadores-turnos-desfazer.sql");
        Assert.Equal(kpiBefore, await Rows(Old(Kpi)));
        Assert.Equal(heatBefore, await Rows(Old(Heat)));
        Assert.Equal(paretoBefore, await Rows(Old(Pareto)));
        await Doc("indicadores-turnos.sql");
        Assert.Equal(new[] { "D 4 52.0 3", "N 2 65.0 2", "Todos 6 55.0 5" }, await Rows(string.Format(Shifts, "")));
    }

    private static async Task DocAsync(Func<string, Task> sql, string name)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "docs", name);
            if (!File.Exists(path))
                continue;
            await sql(await File.ReadAllTextAsync(path));
            return;
        }
        throw new FileNotFoundException(name);
    }
}
