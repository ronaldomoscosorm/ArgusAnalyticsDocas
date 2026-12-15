using System.Text.Json;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Overlay;

namespace RMTecnologia.ArgusMetadataCollector.Core.Signals;

/// <summary>Regras de qual perfil acender, sem acesso a aparelho nem banco.</summary>
public static class SignalPlan
{
    public const string FreeSituation = "Livre";
    public const string NoDataSituation = "Sem dados";
    public const string DisabledSituation = "Desativada";

    public const int MaxProfileLength = 100;

    /// <summary>Perfil padrão de uma faixa: "&lt;faixa&gt; fixo", como os criados no D4200-VE.</summary>
    public static string DefaultLevelProfile(string level) => $"{level} fixo";

    /// <summary>Situação exibida: Livre, nome da faixa, Sem dados ou Desativada.</summary>
    public static string SituationOf(DockNow? dock) => dock switch
    {
        null => NoDataSituation,
        { Enabled: false } => DisabledSituation,
        { HasData: false } => NoDataSituation,
        { Level: null } => FreeSituation,
        { Level: { } level } => level
    };

    /// <summary>Perfil que deve estar aceso; nulo = apagado.</summary>
    /// <remarks>Sinalizador desligado ou doca desativada: apagado. Sem dados: <see cref="DockSignal.NoDataProfile"/>.</remarks>
    public static string? DesiredProfile(DockSignal signal, DockNow? dock)
    {
        if (!signal.Enabled)
            return null;
        return dock switch
        {
            { Enabled: false } => null,
            null or { HasData: false } => Blank(signal.NoDataProfile),
            { Level: null } => signal.FreeProfile,
            { Level: { } level } => LevelProfile(signal, level)
        };
    }

    public static string LevelProfile(DockSignal signal, string level) =>
        ParseLevels(signal.LevelProfiles).TryGetValue(level, out var profile) && !string.IsNullOrWhiteSpace(profile)
            ? profile
            : DefaultLevelProfile(level);

    /// <summary>Todos os perfis que o coletor pode ter acendido neste sinalizador, para apagar os que não valem agora.</summary>
    public static IReadOnlySet<string> ManagedProfiles(DockSignal signal, IEnumerable<string> levels)
    {
        var set = new HashSet<string>(StringComparer.Ordinal) { signal.FreeProfile };
        if (Blank(signal.NoDataProfile) is { } noData)
            set.Add(noData);
        foreach (var level in levels)
            set.Add(LevelProfile(signal, level));
        foreach (var profile in ParseLevels(signal.LevelProfiles).Values.Where(p => !string.IsNullOrWhiteSpace(p)))
            set.Add(profile);
        if (signal.AppliedProfile is { } applied)
            set.Add(applied);
        return set;
    }

    /// <summary>Perfis do teste de cores, na ordem: livre, faixas e sem dados, sem repetir.</summary>
    public static IReadOnlyList<string> DemoProfiles(DockSignal signal, IEnumerable<string> levels)
    {
        var list = new List<string> { signal.FreeProfile };
        list.AddRange(levels.Select(l => LevelProfile(signal, l)));
        if (Blank(signal.NoDataProfile) is { } noData)
            list.Add(noData);
        return list.Distinct(StringComparer.Ordinal).ToList();
    }

    public static Dictionary<string, string> ParseLevels(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            return new Dictionary<string, string>(JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new(), StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public static string SerializeLevels(IReadOnlyDictionary<string, string> levels) =>
        JsonSerializer.Serialize(levels.Where(l => !string.IsNullOrWhiteSpace(l.Value))
            .ToDictionary(l => l.Key, l => l.Value.Trim(), StringComparer.OrdinalIgnoreCase));

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
