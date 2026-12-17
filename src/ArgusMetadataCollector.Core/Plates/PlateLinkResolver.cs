using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

namespace RMTecnologia.ArgusMetadataCollector.Core.Plates;

/// <summary>Escolhe o vínculo com doca de uma leitura de placa.</summary>
public static class PlateLinkResolver
{
    /// <summary>
    /// Vínculo da câmera vigente no horário da leitura. O vínculo da área da leitura vence o vínculo de qualquer área; nulo quando não há.
    /// </summary>
    public static PlateDockLink? Resolve(IEnumerable<PlateDockLink> links, PlateRead read)
    {
        ArgumentNullException.ThrowIfNull(links);
        ArgumentNullException.ThrowIfNull(read);
        if (read.CameraId is not { } camera)
            return null;
        var candidates = links.Where(l => l.CameraId == camera && l.ValidFromUtc <= read.TimeUtc
                && (l.ValidToUtc is null || read.TimeUtc < l.ValidToUtc)
                && (l.Area is null || string.Equals(l.Area, read.Area, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        return candidates.OrderByDescending(l => l.Area is not null).ThenByDescending(l => l.ValidFromUtc).FirstOrDefault();
    }

    /// <summary>Preenche doca e vínculo da leitura.</summary>
    public static void Apply(IEnumerable<PlateDockLink> links, PlateRead read)
    {
        var link = Resolve(links, read);
        read.DockCode = link?.DockCode;
        read.PlateDockLinkId = link?.Id;
    }
}
