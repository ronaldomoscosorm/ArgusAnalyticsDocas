using RMTecnologia.ArgusMetadataCollector.Core.Analytics;
using RMTecnologia.ArgusMetadataCollector.Core.Models;

namespace RMTecnologia.ArgusMetadataCollector.Core.Overlay;

/// <summary>Escreve no vídeo das câmeras a contagem de pessoas, a situação das docas e textos livres, só com o banco local.</summary>
public interface IOverlayService
{
    /// <summary>Configuração, contagem do dia e situação por câmera.</summary>
    Task<OverlayOverview> GetAsync(CancellationToken cancellationToken = default);

    /// <summary>Liga ou desliga a função e define o horário em que a contagem recomeça.</summary>
    /// <exception cref="ArgumentException">Horário inválido.</exception>
    Task<OverlayOverview> UpdateAsync(bool enabled, string resetTime, CancellationToken cancellationToken = default);

    /// <summary>Zera entradas e saídas de todas as câmeras a partir de agora. Eventos gravados e contadores das câmeras não mudam.</summary>
    Task<OverlayOverview> ResetAsync(CancellationToken cancellationToken = default);

    /// <summary>Define as regras contadas e o overlay da própria câmera.</summary>
    /// <exception cref="ArgumentException">Regra ou texto inválido.</exception>
    /// <exception cref="BusinessRuleException">Slot ou posição já usados pelo resumo na mesma câmera.</exception>
    /// <exception cref="KeyNotFoundException">Câmera inexistente.</exception>
    Task<OverlayOverview> UpdateCameraAsync(int cameraId, OverlayOptions options, IReadOnlyList<CounterRule> rules, CancellationToken cancellationToken = default);

    /// <summary>Escolhe a câmera que exibe o resumo do site; nula = nenhuma.</summary>
    Task<OverlayOverview> UpdateSummaryAsync(int? cameraId, OverlayOptions options, CancellationToken cancellationToken = default);

    /// <summary>
    /// Cenários recebidos na coleta (passagem ou resumo por minuto) e os declarados na última consulta de eventos da câmera.
    /// Nenhum é escolhido automaticamente.
    /// </summary>
    Task<IReadOnlyList<CountingRuleOption>> ListRulesAsync(int cameraId, CancellationToken cancellationToken = default);

    /// <summary>Testa a comunicação com a API de overlay e, com a função ligada, atualiza a câmera na hora.</summary>
    /// <exception cref="OverlayException">A câmera recusou ou não respondeu.</exception>
    Task<string> TestAsync(int cameraId, CancellationToken cancellationToken = default);

    /// <summary>Executa um ciclo: atualiza a contagem e envia só o que mudou. Falha em uma câmera não afeta as outras.</summary>
    Task RunOnceAsync(CancellationToken cancellationToken = default);
}

/// <summary>Texto e aparência de um overlay.</summary>
public sealed record OverlayOptions(bool Enabled, string Template, string Position, int? FontSize, string TextColor, string BackgroundColor, int FirstSlot);

/// <summary>Regra contada em um sentido.</summary>
public sealed record CounterRule(int Device, string ScenarioKey, CountingDirection Direction);

/// <summary>Cenário da câmera que pode ser contado.</summary>
/// <param name="Device">Canal do Object Analytics.</param>
/// <param name="ScenarioKey">Número do cenário.</param>
/// <param name="Name">Nome dado à regra na câmera.</param>
/// <param name="LastSeenUtc">Último evento recebido; nulo quando só foi declarado pela câmera.</param>
/// <param name="ScenarioType">Tipo publicado; nulo quando ainda não chegou nenhum evento com o tipo.</param>
/// <param name="Countable">Falso quando o tipo conhecido não é cruzamento de linha.</param>
/// <param name="SuggestedDirection">Sentido sugerido pelo nome (IN/OUT, Entrada/Saída); depende de confirmação.</param>
public sealed record CountingRuleOption(int Device, string ScenarioKey, string? Name, DateTime? LastSeenUtc, string? ScenarioType, bool Countable,
    CountingDirection SuggestedDirection);

/// <summary>Situação de um overlay.</summary>
public enum OverlayState
{
    Disabled = 0,

    /// <summary>Ainda não enviado.</summary>
    Pending = 1,
    Updated = 2,
    Failed = 3
}

/// <summary>Configuração e situação de um overlay.</summary>
/// <param name="Options">Configuração gravada.</param>
/// <param name="State">Situação na câmera.</param>
/// <param name="Text">Último texto enviado, com os valores no lugar dos campos.</param>
/// <param name="LastSuccessUtc">Última atualização aceita pela câmera.</param>
/// <param name="LastError">Falha atual; nula após um envio aceito.</param>
/// <param name="NextAttemptUtc">Próxima tentativa após falha.</param>
public sealed record OverlayView(OverlayOptions Options, OverlayState State, string? Text, DateTime? LastSuccessUtc, string? LastError, DateTime? NextAttemptUtc);

/// <summary>Regra contada e o acumulado do dia.</summary>
public sealed record CounterView(int Device, string ScenarioKey, CountingDirection Direction, long Count, DateTime? LastCrossingUtc);

/// <summary>Câmera na tela de overlay.</summary>
/// <param name="CameraId">Câmera.</param>
/// <param name="Name">Nome.</param>
/// <param name="Online">Coleta em andamento e com dados recentes.</param>
/// <param name="Entries">Entradas do dia.</param>
/// <param name="Exits">Saídas do dia.</param>
/// <param name="Total">Entradas menos saídas.</param>
/// <param name="Counters">Regras contadas.</param>
/// <param name="Overlay">Overlay da câmera.</param>
public sealed record OverlayCameraView(int CameraId, string Name, bool Online, long Entries, long Exits, long Total,
    IReadOnlyList<CounterView> Counters, OverlayView Overlay);

/// <summary>Tela de overlay.</summary>
/// <param name="Enabled">Função ligada.</param>
/// <param name="ResetTime">Horário de Brasília em que a contagem recomeça (HH:mm).</param>
/// <param name="PeriodStartUtc">Início da contagem atual.</param>
/// <param name="Entries">Entradas do site.</param>
/// <param name="Exits">Saídas do site.</param>
/// <param name="Total">Total do site; negativo indica contagem inconsistente.</param>
/// <param name="Cameras">Câmeras cadastradas.</param>
/// <param name="SummaryCameraId">Câmera do resumo.</param>
/// <param name="Summary">Overlay do resumo.</param>
/// <param name="Docks">Docas com vínculo vigente, que podem ser usadas em {alarme:DOCA} e {tempo:DOCA}.</param>
public sealed record OverlayOverview(bool Enabled, string ResetTime, DateTime PeriodStartUtc, long Entries, long Exits, long Total,
    IReadOnlyList<OverlayCameraView> Cameras, int? SummaryCameraId, OverlayView Summary, IReadOnlyList<string> Docks);
