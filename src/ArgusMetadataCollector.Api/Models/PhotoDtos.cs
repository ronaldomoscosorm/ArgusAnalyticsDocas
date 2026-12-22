namespace RMTecnologia.ArgusMetadataCollector.Api.Models;

public class UpdateDockPhotoRequest
{
    /// <summary>Câmera que tira as fotos.</summary>
    public int CameraId { get; set; }

    public bool Enabled { get; set; }

    /// <summary>Região da vaga, de 0 a 1 (esquerda, topo, largura, altura). Vazia: região padrão.</summary>
    public double? RegionX { get; set; }
    public double? RegionY { get; set; }
    public double? RegionWidth { get; set; }
    public double? RegionHeight { get; set; }

    /// <summary>Junta sozinho os casos de "provável mesmo caminhão" com nota de pelo menos <see cref="AutoJoinThreshold"/>.</summary>
    public bool AutoJoin { get; set; }

    public double AutoJoinThreshold { get; set; } = 0.85;
}

public class StayDecisionRequest
{
    /// <summary><c>Join</c>, <c>KeepSeparate</c>, <c>AdjustStart</c>, <c>KeepStart</c> ou <c>Undo</c>.</summary>
    public RMTecnologia.ArgusMetadataCollector.Core.Photos.StayDecisionAction Action { get; set; }
}

public class StayPhotoFilterRequest
{
    /// <summary>Doca (vazio = todas).</summary>
    public string? Dock { get; set; }

    /// <summary>Entrada a partir de (ISO 8601).</summary>
    public DateTime? From { get; set; }

    /// <summary>Entrada antes de (ISO 8601).</summary>
    public DateTime? To { get; set; }

    /// <summary>Só as permanências com possível troca de caminhão.</summary>
    public bool SuspectOnly { get; set; }

    /// <summary><c>marked</c>, <c>suspect</c>, <c>same</c>, <c>already</c>, <c>decided</c> ou <c>all</c>.</summary>
    public string? Filter { get; set; }

    public int Page { get; set; } = 1;

    public int PageSize { get; set; } = 20;
}
