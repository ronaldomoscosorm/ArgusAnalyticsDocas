using RMTecnologia.ArgusMetadataCollector.Core.Shifts;

namespace RMTecnologia.ArgusMetadataCollector.Api.Models;

/// <summary>Um turno na gravação da configuração.</summary>
public class ShiftDefinitionRequest
{
    public string? Code { get; set; }
    public string? Name { get; set; }

    /// <summary>Início no horário de Brasília, HH:mm.</summary>
    public string? Start { get; set; }

    public List<string>? Teams { get; set; }
    public ShiftTeamMode Mode { get; set; }

    /// <summary>yyyy-MM-dd. No revezamento: dia em que a primeira turma da lista trabalhou.</summary>
    public string? ReferenceDate { get; set; }

    public int DaysPerTeam { get; set; } = 1;
}

public class SaveShiftVersionRequest
{
    public List<ShiftDefinitionRequest>? Shifts { get; set; }
}

public class SaveShiftOverrideRequest
{
    public List<string>? Teams { get; set; }
    public string? Note { get; set; }
}
