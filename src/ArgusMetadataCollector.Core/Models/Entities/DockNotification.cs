using RMTecnologia.ArgusMetadataCollector.Core.Models;

namespace RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

/// <summary>Alerta de troca de faixa de uma permanência, com o resultado do envio.</summary>
/// <remarks>(CameraId, DockCode, StayStartUtc, Level) é único: cada troca gera no máximo um e-mail, inclusive após reinício.</remarks>
public class DockNotification
{
    public long Id { get; set; }
    public int CameraId { get; set; }
    public string DockCode { get; set; } = string.Empty;

    /// <summary>Início da permanência.</summary>
    public DateTime StayStartUtc { get; set; }

    /// <summary>Faixa atingida (Amarelo, Laranja...) ou <see cref="Released"/> quando a doca liberou.</summary>
    public string Level { get; set; } = string.Empty;

    /// <summary>Faixa máxima da permanência, para o alerta de liberação.</summary>
    public string? ReachedLevel { get; set; }

    /// <summary>Momento da troca: início + limite da faixa, ou fim da permanência.</summary>
    public DateTime TriggeredAtUtc { get; set; }

    /// <summary>Duração da permanência no momento da troca.</summary>
    public double DurationSeconds { get; set; }

    public DateTime CreatedAtUtc { get; set; }
    public NotificationStatus Status { get; set; }
    public int Attempts { get; set; }
    public DateTime? NextAttemptAtUtc { get; set; }
    public DateTime? SentAtUtc { get; set; }
    public string? Recipients { get; set; }
    public string? LastError { get; set; }

    /// <summary>Valor de <see cref="Level"/> para doca liberada.</summary>
    public const string Released = "Livre";
}
