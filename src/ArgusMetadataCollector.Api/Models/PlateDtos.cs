using RMTecnologia.ArgusMetadataCollector.Core.Docks;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Plates;

namespace RMTecnologia.ArgusMetadataCollector.Api.Models;

/// <summary>Filtro da lista de leituras. Datas em dd/MM/yyyy HH:mm (Brasília) ou ISO 8601 com offset; padrão: últimas 24 h.</summary>
public sealed record PlateReadRequest
{
    public string? From { get; init; }
    public string? To { get; init; }
    public int? CameraId { get; init; }
    public string? DockCode { get; init; }

    /// <summary>Trecho da placa (sem diferenciar maiúsculas, hífen e espaço).</summary>
    public string? Plate { get; init; }

    /// <summary>true: só ligadas a docas; false: só avulsas; vazio: todas.</summary>
    public bool? Linked { get; init; }

    public int Limit { get; init; } = 500;
}

public sealed record PlateReadDto(long Id, int? CameraId, string? CameraName, DateTime TimeUtc, string Plate, string? EventType, string? Country,
    string? Region, string? Area, string? Direction, string? ListName, double? Confidence, string? VehicleId, string? DockCode, string? Topic)
{
    public static PlateReadDto From(PlateRead r, IReadOnlyDictionary<int, string> cameras) => new(r.Id, r.CameraId,
        r.CameraId is { } c && cameras.TryGetValue(c, out var name) ? name : null, r.TimeUtc, r.Plate, r.EventType, r.Country, r.Region,
        r.Area, r.Direction, r.ListName, r.Confidence, r.VehicleId, r.DockCode, r.Topic);
}

public sealed record PlateReadPageDto(int Total, IReadOnlyList<PlateReadDto> Reads);

public sealed record PlateDockLinkDto(int Id, int CameraId, string? Area, string DockCode, bool StartCapture, DateTime ValidFromUtc,
    DateTime? ValidToUtc, bool Active)
{
    public static PlateDockLinkDto From(PlateDockLink l, DateTime now) => new(l.Id, l.CameraId, l.Area, l.DockCode, l.StartCapture,
        l.ValidFromUtc, l.ValidToUtc, l.ValidFromUtc <= now && (l.ValidToUtc is null || now < l.ValidToUtc));
}

public sealed record CreatePlateDockLinkRequest
{
    public int CameraId { get; init; }

    /// <summary>Área de interesse do LPV; vazio = qualquer área.</summary>
    public string? Area { get; init; }

    public string DockCode { get; init; } = string.Empty;
    public bool StartCapture { get; init; } = true;
    public string? ValidFrom { get; init; }
    public string? ValidTo { get; init; }
}

public sealed record EndPlateDockLinkRequest(string? ValidTo);

public sealed record SetPlateStartCaptureRequest(bool StartCapture);

public sealed record PlateBackfillRequest(string? From);

/// <summary>Permanência com a placa atribuída (ver <see cref="PlateStayMatcher"/>).</summary>
public sealed record DockStayWithPlate(int CameraId, string DockCode, DateTime StartUtc, DateTime EndUtc, double DurationSeconds, string? Level,
    DockStayEnd End, bool StartUncertain, int DropsMerged, double LongestDropSeconds, string? Plate, DateTime? PlateReadAtUtc, int DistinctPlates)
{
    public static DockStayWithPlate From(DockStay s, IReadOnlyDictionary<StayKey, StayPlate> plates)
    {
        plates.TryGetValue(new StayKey(s.CameraId, s.DockCode, s.StartUtc), out var p);
        return new(s.CameraId, s.DockCode, s.StartUtc, s.EndUtc, s.DurationSeconds, s.Level, s.End, s.StartUncertain, s.DropsMerged,
            s.LongestDropSeconds, p?.Plate, p?.ReadAtUtc, p?.DistinctPlates ?? 0);
    }
}

/// <summary>Resultado do cálculo de permanências com as placas.</summary>
public sealed record DockStayReportDto(DateTime FromUtc, DateTime ToUtc, DockStayParameters Parameters, IReadOnlyList<DockStaySummary> Docks,
    IReadOnlyList<DockStayWithPlate> Stays);
