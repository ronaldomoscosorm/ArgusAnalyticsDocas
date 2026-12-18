namespace RMTecnologia.ArgusMetadataCollector.Core.Shifts;

/// <summary>Como a turma de um turno é definida em cada dia.</summary>
public enum ShiftTeamMode
{
    /// <summary>As turmas se revezam em ciclo fixo a partir da data de referência.</summary>
    Alternate,

    /// <summary>Todas as turmas do turno trabalham todos os dias.</summary>
    Together,

    /// <summary>Sem padrão: a turma é informada dia a dia, nos ajustes.</summary>
    Manual,
}

/// <summary>Um turno e as turmas responsáveis por ele.</summary>
/// <param name="Code">Código curto, usado nas pesquisas (ex.: <c>D</c>).</param>
/// <param name="Start">Início no horário de Brasília, <c>HH:mm</c>. O turno vai até o início do próximo.</param>
/// <param name="Teams">Turmas do turno, na ordem do revezamento.</param>
/// <param name="ReferenceDate">No revezamento: dia em que a primeira turma da lista trabalhou.</param>
/// <param name="DaysPerTeam">No revezamento: dias seguidos de cada turma.</param>
public sealed record ShiftDefinition(string Code, string Name, string Start, IReadOnlyList<string> Teams, ShiftTeamMode Mode,
    DateOnly? ReferenceDate, int DaysPerTeam);

/// <summary>Configuração de turnos e turmas. Gravada como JSON em <c>argus.shift_configs</c>, no Supabase.</summary>
public sealed record ShiftConfig(IReadOnlyList<ShiftDefinition> Shifts);

/// <summary>Uma versão da configuração: vale a partir de <paramref name="ValidFrom"/> até a versão seguinte.</summary>
public sealed record ShiftConfigVersion(DateOnly ValidFrom, ShiftConfig Config, DateTime UpdatedAtUtc);

/// <summary>Ajuste de um dia: a turma que de fato trabalhou naquele turno (troca ou folga).</summary>
public sealed record ShiftOverride(DateOnly ShiftDate, string ShiftCode, IReadOnlyList<string> Teams, string? Note, DateTime UpdatedAtUtc);

/// <summary>Registro de uma alteração da configuração.</summary>
public sealed record ShiftLogEntry(DateTime ChangedAtUtc, string Action, string Detail);

/// <summary>Turma de um turno em um dia, como as pesquisas vão classificar.</summary>
/// <param name="ShiftDate">Data em que o turno começou.</param>
/// <param name="End">Início do turno seguinte.</param>
/// <param name="Overridden">Verdadeiro quando vale um ajuste do dia.</param>
public sealed record ShiftAssignment(DateOnly ShiftDate, string ShiftCode, string ShiftName, string Start, string End, IReadOnlyList<string> Teams,
    bool Overridden);

/// <summary>Tudo o que a tela de Turnos e Turmas mostra.</summary>
/// <param name="Available">Falso quando a configuração não pôde ser lida do Supabase; <paramref name="Reason"/> diz por quê.</param>
public sealed record ShiftConfigView(bool Available, string? Reason, IReadOnlyList<ShiftConfigVersion> Versions, IReadOnlyList<ShiftOverride> Overrides,
    IReadOnlyList<ShiftLogEntry> Log, IReadOnlyList<ShiftAssignment> Preview);
