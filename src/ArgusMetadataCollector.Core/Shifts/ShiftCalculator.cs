using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RMTecnologia.ArgusMetadataCollector.Core.Shifts;

/// <summary>Regras de turno e turma. A função SQL <c>public.turno_turma</c> (docs/turnos-turmas.sql) aplica as mesmas regras no Supabase.</summary>
public static class ShiftCalculator
{
    public const int MaxShifts = 6;
    public const int MaxTeamsPerShift = 8;

    /// <summary>Formato gravado no Supabase: camelCase, modo em minúsculas e datas <c>yyyy-MM-dd</c>.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>Dois turnos de 12 horas, com as turmas A/B de dia e C/D à noite, revezando dia sim, dia não.</summary>
    public static ShiftConfig Default(DateOnly referenceDate) => new(new[]
    {
        new ShiftDefinition("D", "Turno do dia", "06:00", new[] { "A", "B" }, ShiftTeamMode.Alternate, referenceDate, 1),
        new ShiftDefinition("N", "Turno da noite", "18:00", new[] { "C", "D" }, ShiftTeamMode.Alternate, referenceDate, 1),
    });

    /// <summary>Confere e devolve a configuração limpa: textos aparados e turnos em ordem de início.</summary>
    /// <exception cref="ArgumentException">Configuração inválida; a mensagem diz o que corrigir.</exception>
    public static ShiftConfig Normalize(ShiftConfig? config)
    {
        if (config?.Shifts is not { Count: > 0 } shifts)
            throw new ArgumentException("Informe ao menos um turno.");
        if (shifts.Count > MaxShifts)
            throw new ArgumentException($"São aceitos até {MaxShifts} turnos.");

        var result = new List<ShiftDefinition>();
        foreach (var shift in shifts)
        {
            var code = (shift.Code ?? "").Trim().ToUpperInvariant();
            var name = (shift.Name ?? "").Trim();
            if (code.Length is 0 or > 10 || code.Any(char.IsWhiteSpace))
                throw new ArgumentException("O código do turno deve ter de 1 a 10 caracteres, sem espaços.");
            if (name.Length is 0 or > 60)
                throw new ArgumentException($"Informe o nome do turno {code} (até 60 caracteres).");
            if (!TryParseStart(shift.Start, out var start))
                throw new ArgumentException($"Início do turno {code} inválido: use HH:mm, por exemplo 06:00.");

            var teams = (shift.Teams ?? Array.Empty<string>()).Select(t => (t ?? "").Trim()).Where(t => t.Length > 0).ToList();
            if (teams.Count == 0)
                throw new ArgumentException($"Informe ao menos uma turma para o turno {code}.");
            if (teams.Count > MaxTeamsPerShift || teams.Any(t => t.Length > 30))
                throw new ArgumentException($"O turno {code} aceita até {MaxTeamsPerShift} turmas, com nomes de até 30 caracteres.");
            if (teams.Distinct(StringComparer.OrdinalIgnoreCase).Count() != teams.Count)
                throw new ArgumentException($"O turno {code} tem turma repetida.");

            var days = shift.DaysPerTeam <= 0 ? 1 : shift.DaysPerTeam;
            DateOnly? reference = null;
            if (shift.Mode == ShiftTeamMode.Alternate)
            {
                if (days > 31)
                    throw new ArgumentException($"No turno {code}, cada turma pode ficar no máximo 31 dias seguidos.");
                if (teams.Count > 1 && shift.ReferenceDate is null)
                    throw new ArgumentException($"Informe a data de referência do revezamento do turno {code}: um dia em que a turma {teams[0]} trabalhou.");
                reference = shift.ReferenceDate;
            }
            result.Add(new ShiftDefinition(code, name, start.ToString("HH:mm", CultureInfo.InvariantCulture), teams, shift.Mode, reference, days));
        }

        if (result.Select(s => s.Code).Distinct(StringComparer.Ordinal).Count() != result.Count)
            throw new ArgumentException("Há turnos com o mesmo código.");
        if (result.Select(s => s.Start).Distinct(StringComparer.Ordinal).Count() != result.Count)
            throw new ArgumentException("Há turnos com o mesmo horário de início.");
        return new ShiftConfig(result.OrderBy(s => s.Start, StringComparer.Ordinal).ToList());
    }

    /// <summary>Versão que vale no dia: a mais recente com início de validade até ele.</summary>
    public static ShiftConfigVersion? VersionFor(IEnumerable<ShiftConfigVersion> versions, DateOnly date) =>
        versions.Where(v => v.ValidFrom <= date).MaxBy(v => v.ValidFrom);

    /// <summary>Turno de um horário de Brasília. Antes do primeiro início do dia, vale o último turno, com a data do dia anterior.</summary>
    public static (ShiftDefinition Shift, DateOnly ShiftDate)? ShiftAt(ShiftConfig config, DateTime local)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (config.Shifts.Count == 0)
            return null;
        var date = DateOnly.FromDateTime(local);
        var time = TimeOnly.FromDateTime(local);
        var ordered = config.Shifts.OrderBy(s => s.Start, StringComparer.Ordinal).ToList();
        var current = ordered.LastOrDefault(s => StartOf(s) <= time);
        return current is not null ? (current, date) : (ordered[^1], date.AddDays(-1));
    }

    /// <summary>Turmas do turno no dia, sem considerar ajustes. Vazio quando a turma é informada dia a dia.</summary>
    public static IReadOnlyList<string> ScheduledTeams(ShiftDefinition shift, DateOnly shiftDate)
    {
        ArgumentNullException.ThrowIfNull(shift);
        switch (shift.Mode)
        {
            case ShiftTeamMode.Together:
                return shift.Teams;
            case ShiftTeamMode.Alternate when shift.Teams.Count == 1 || shift.ReferenceDate is null:
                return shift.Teams.Take(1).ToList();
            case ShiftTeamMode.Alternate:
                var count = shift.Teams.Count;
                var turn = (int)Math.Floor((shiftDate.DayNumber - shift.ReferenceDate.Value.DayNumber) / (double)Math.Max(1, shift.DaysPerTeam));
                return new[] { shift.Teams[((turn % count) + count) % count] };
            default:
                return Array.Empty<string>();
        }
    }

    /// <summary>Turno e turma de um horário de Brasília; nulo sem configuração válida para o dia.</summary>
    public static ShiftAssignment? Resolve(IReadOnlyCollection<ShiftConfigVersion> versions, IEnumerable<ShiftOverride> overrides, DateTime local)
    {
        ArgumentNullException.ThrowIfNull(versions);
        ArgumentNullException.ThrowIfNull(overrides);
        if (VersionFor(versions, DateOnly.FromDateTime(local)) is not { } version || ShiftAt(version.Config, local) is not { } found)
            return null;
        return Assign(version.Config, found.Shift, found.ShiftDate, overrides);
    }

    /// <summary>Escala dos próximos dias, um item por turno e data.</summary>
    public static IReadOnlyList<ShiftAssignment> Preview(IReadOnlyCollection<ShiftConfigVersion> versions, IReadOnlyCollection<ShiftOverride> overrides,
        DateOnly from, int days)
    {
        ArgumentNullException.ThrowIfNull(versions);
        ArgumentNullException.ThrowIfNull(overrides);
        var result = new List<ShiftAssignment>();
        for (var i = 0; i < days; i++)
        {
            var date = from.AddDays(i);
            if (VersionFor(versions, date) is not { } version)
                continue;
            result.AddRange(version.Config.Shifts.OrderBy(s => s.Start, StringComparer.Ordinal).Select(s => Assign(version.Config, s, date, overrides)));
        }
        return result;
    }

    private static ShiftAssignment Assign(ShiftConfig config, ShiftDefinition shift, DateOnly date, IEnumerable<ShiftOverride> overrides)
    {
        var ordered = config.Shifts.OrderBy(s => s.Start, StringComparer.Ordinal).ToList();
        var next = ordered[(ordered.FindIndex(s => s.Code == shift.Code) + 1) % ordered.Count];
        var adjusted = overrides.FirstOrDefault(o => o.ShiftDate == date && string.Equals(o.ShiftCode, shift.Code, StringComparison.Ordinal));
        return new ShiftAssignment(date, shift.Code, shift.Name, shift.Start, next.Start, adjusted?.Teams ?? ScheduledTeams(shift, date), adjusted is not null);
    }

    private static TimeOnly StartOf(ShiftDefinition shift) => TryParseStart(shift.Start, out var start) ? start : TimeOnly.MinValue;

    private static bool TryParseStart(string? value, out TimeOnly start) =>
        TimeOnly.TryParseExact((value ?? "").Trim(), new[] { "HH:mm", "H:mm" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out start);
}
