using RMTecnologia.ArgusMetadataCollector.Core.Docks;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

namespace RMTecnologia.ArgusMetadataCollector.Core.Plates;

/// <summary>Leituras de placa do AXIS License Plate Verifier e vínculos das câmeras com LPV às docas.</summary>
/// <remarks>
/// Leitura avulsa: sem vínculo, a placa fica registrada só com a câmera. Ligada à doca: o vínculo vigente da câmera (e área) no horário da
/// leitura dá a doca; a placa vai para a permanência da doca (ver <see cref="PlateStayMatcher"/>) e, se o vínculo pede, a coleta das câmeras
/// da doca é iniciada.
/// </remarks>
public interface IPlateService
{
    /// <summary>Leituras do período, mais recentes primeiro.</summary>
    /// <exception cref="ArgumentException">Período inválido.</exception>
    Task<PlateReadPage> ListReadsAsync(PlateReadQuery query, CancellationToken cancellationToken = default);

    /// <summary>Vínculos, mais recentes primeiro; filtra por câmera quando informada.</summary>
    Task<IReadOnlyList<PlateDockLink>> ListLinksAsync(int? cameraId, CancellationToken cancellationToken = default);

    /// <summary>Cria um vínculo e refaz a doca das leituras já gravadas da câmera.</summary>
    /// <exception cref="ArgumentException">Doca vazia ou fim ≤ início.</exception>
    /// <exception cref="BusinessRuleException">Aparelho não é câmera, doca sem câmera vinculada ou vínculo sobreposto da mesma câmera e área.</exception>
    /// <exception cref="KeyNotFoundException">Câmera inexistente.</exception>
    Task<PlateDockLink> CreateLinkAsync(int cameraId, string? area, string dockCode, bool startCapture, DateTime validFromUtc, DateTime? validToUtc,
        CancellationToken cancellationToken = default);

    /// <summary>Liga ou desliga o início automático da coleta.</summary>
    Task<PlateDockLink> SetStartCaptureAsync(int linkId, bool startCapture, CancellationToken cancellationToken = default);

    /// <summary>Encerra um vínculo vigente e refaz a doca das leituras da câmera.</summary>
    Task<PlateDockLink> EndLinkAsync(int linkId, DateTime validToUtc, CancellationToken cancellationToken = default);

    /// <summary>Exclui um vínculo cadastrado por engano; as leituras dele voltam a ser avulsas.</summary>
    Task DeleteLinkAsync(int linkId, CancellationToken cancellationToken = default);

    /// <summary>Áreas já vistas nas leituras da câmera, para ajudar o cadastro.</summary>
    Task<IReadOnlyList<string>> ListAreasAsync(int cameraId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Separa as leituras de placa dos eventos já gravados (por exemplo, coletados antes desta versão). Leituras existentes não mudam.
    /// </summary>
    /// <returns>Leituras novas.</returns>
    Task<int> BackfillAsync(DateTime? fromUtc, CancellationToken cancellationToken = default);

    /// <summary>Placa de cada permanência, pela regra de <see cref="PlateStayMatcher"/>.</summary>
    Task<IReadOnlyDictionary<StayKey, StayPlate>> MatchStaysAsync(IReadOnlyList<DockStay> stays, CancellationToken cancellationToken = default);

    /// <summary>Inicia a coleta das câmeras das docas com leituras novas, quando o vínculo pede. Chamado pelo worker.</summary>
    Task RunTriggersOnceAsync(CancellationToken cancellationToken = default);
}

/// <summary>Filtro das leituras. <c>Linked</c>: verdadeiro só ligadas a docas, falso só avulsas, nulo todas.</summary>
public sealed record PlateReadQuery(DateTime FromUtc, DateTime ToUtc, int? CameraId = null, string? DockCode = null, string? Plate = null,
    bool? Linked = null, int Limit = 500);

/// <summary>Página de leituras. <c>Total</c> conta todas as que atendem ao filtro.</summary>
public sealed record PlateReadPage(int Total, IReadOnlyList<PlateRead> Reads);

/// <summary>Chave de uma permanência.</summary>
public readonly record struct StayKey(int CameraId, string DockCode, DateTime StartUtc);

/// <summary>Placa atribuída a uma permanência e quantas placas diferentes foram lidas na doca durante ela.</summary>
public sealed record StayPlate(string Plate, DateTime ReadAtUtc, long ReadId, int DistinctPlates);
