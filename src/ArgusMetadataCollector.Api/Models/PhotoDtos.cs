namespace RMTecnologia.ArgusMetadataCollector.Api.Models;

public class UpdateDockPhotoRequest
{
    /// <summary>Câmera que tira as fotos.</summary>
    public int CameraId { get; set; }

    public bool Enabled { get; set; }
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

    public int Page { get; set; } = 1;

    public int PageSize { get; set; } = 20;
}
