using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

namespace RMTecnologia.ArgusMetadataCollector.Core.Docks;

/// <summary>Vínculos cenário → doca cadastrados pelo usuário, com vigência.</summary>
/// <remarks>
/// Nenhum vínculo é deduzido: cenário 1 não é doca 1. <c>ANY</c> é condição agregada e não pode ser vinculado.
/// Vigência é [início, fim); fim nulo = vigente. Trocar a doca de um cenário = encerrar o vínculo e criar outro,
/// preservando a interpretação dos eventos antigos.
/// </remarks>
public interface IDockMappingService
{
    /// <summary>Vínculos, mais recentes primeiro; filtra por câmera quando informada.</summary>
    Task<IReadOnlyList<DockMapping>> ListAsync(int? cameraId, CancellationToken cancellationToken = default);

    /// <summary>Cria um vínculo.</summary>
    /// <exception cref="ArgumentException">Cenário inválido (inclusive ANY), doca vazia ou fim ≤ início.</exception>
    /// <exception cref="BusinessRuleException">Já existe vínculo do mesmo cenário com vigência sobreposta.</exception>
    /// <exception cref="KeyNotFoundException">Câmera inexistente.</exception>
    Task<DockMapping> CreateAsync(int cameraId, string scenarioKey, string dockCode, DateTime validFromUtc, DateTime? validToUtc,
        CancellationToken cancellationToken = default);

    /// <summary>Encerra um vínculo vigente.</summary>
    /// <exception cref="BusinessRuleException">Vínculo já encerrado.</exception>
    /// <exception cref="ArgumentException">Fim ≤ início.</exception>
    Task<DockMapping> EndAsync(int mappingId, DateTime validToUtc, CancellationToken cancellationToken = default);

    /// <summary>Exclui um vínculo cadastrado por engano. Eventos não são alterados; só deixam de mostrar essa doca.</summary>
    Task DeleteAsync(int mappingId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Cenários conhecidos da câmera para ajudar o cadastro: chaves vistas nos eventos e nomes declarados pela câmera.
    /// Nada é vinculado automaticamente.
    /// </summary>
    Task<IReadOnlyList<KnownScenario>> ListScenariosAsync(int cameraId, CancellationToken cancellationToken = default);

    /// <summary>Docas dos vínculos cadastrados (qualquer vigência) com a situação ativa/desativada.</summary>
    Task<IReadOnlyList<DockInfo>> ListDocksAsync(CancellationToken cancellationToken = default);

    /// <summary>Ativa ou desativa uma doca. Desativada, ela não gera alertas; eventos e permanências continuam gravados.</summary>
    /// <exception cref="KeyNotFoundException">Nenhum vínculo usa esse código de doca.</exception>
    Task<DockInfo> SetDockEnabledAsync(string dockCode, bool enabled, CancellationToken cancellationToken = default);

    /// <summary>Códigos (maiúsculos) das docas desativadas.</summary>
    Task<IReadOnlySet<string>> DisabledDockCodesAsync(CancellationToken cancellationToken = default);

    /// <summary>Carrega os vínculos das câmeras para resolver docas em lote.</summary>
    Task<DockResolver> CreateResolverAsync(IEnumerable<int> cameraIds, CancellationToken cancellationToken = default);
}

/// <summary>Cenário conhecido de uma câmera.</summary>
/// <param name="ScenarioKey">Chave do tópico (1..n ou ANY).</param>
/// <param name="DeclaredNames">Nomes amigáveis declarados pela câmera para tópicos desse cenário.</param>
/// <param name="EventCount">Eventos gravados com esse cenário.</param>
/// <param name="LastSeenUtc">Recebimento mais recente.</param>
/// <param name="Mappable">Falso para ANY (agregado) e para contagem de cruzamentos, que não mede ocupação.</param>
/// <param name="CurrentDockCode">Doca do vínculo vigente agora, se houver.</param>
/// <param name="ScenarioType">Último tipo publicado pela câmera (ex.: OccupancyInArea, CrosslineCounting).</param>
public sealed record KnownScenario(string ScenarioKey, IReadOnlyList<string> DeclaredNames, long EventCount, DateTime? LastSeenUtc,
    bool Mappable, string? CurrentDockCode, string? ScenarioType);

/// <summary>Doca e sua situação.</summary>
/// <param name="DockCode">Código em maiúsculas.</param>
/// <param name="Enabled">Falso quando desativada pelo usuário.</param>
/// <param name="ActiveMappings">Vínculos vigentes agora.</param>
/// <param name="Scenarios">Cenários dos vínculos vigentes, como câmera:cenário.</param>
/// <param name="UpdatedAtUtc">Última ativação/desativação; nula se nunca alterada.</param>
public sealed record DockInfo(string DockCode, bool Enabled, int ActiveMappings, IReadOnlyList<string> Scenarios, DateTime? UpdatedAtUtc);

/// <summary>Resolve a doca de um evento pelos vínculos vigentes no horário do evento.</summary>
public sealed class DockResolver
{
    private readonly ILookup<(int CameraId, string ScenarioKey), DockMapping> _mappings;

    public DockResolver(IEnumerable<DockMapping> mappings) =>
        _mappings = mappings.ToLookup(m => (m.CameraId, m.ScenarioKey));

    /// <summary>
    /// Doca vigente em <paramref name="eventTimeUtc"/>; nula sem vínculo, sem câmera ou para ANY.
    /// </summary>
    public string? Resolve(int? cameraId, string? scenarioKey, DateTime eventTimeUtc)
    {
        if (cameraId is null || string.IsNullOrEmpty(scenarioKey))
            return null;
        return _mappings[(cameraId.Value, scenarioKey)]
            .FirstOrDefault(m => m.ValidFromUtc <= eventTimeUtc && (m.ValidToUtc is null || eventTimeUtc < m.ValidToUtc))
            ?.DockCode;
    }

    /// <summary>Horário usado na resolução: o informado pela câmera; sem ele, o de recebimento.</summary>
    public string? Resolve(MetadataEvent e) => Resolve(e.CameraId, e.ScenarioKey, e.CameraTimeUtc ?? e.ReceivedAtUtc);
}
