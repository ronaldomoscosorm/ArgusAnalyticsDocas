namespace RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

/// <summary>Sessão de coleta de metadados de uma câmera.</summary>
public class CaptureSession
{
    public int Id { get; set; }
    public int CameraId { get; set; }
    public Camera? Camera { get; set; }

    /// <summary>Perfil escolhido (Operacional, Diagnóstico, Rastreamento).</summary>
    public string Profile { get; set; } = string.Empty;

    /// <summary>Filtros/tópicos selecionados, em JSON.</summary>
    public string FiltersJson { get; set; } = "[]";

    public CaptureDurationMode DurationMode { get; set; }
    public DateTime CreatedAtUtc { get; set; }

    /// <summary>Início confirmado da captura; o prazo conta a partir daqui.</summary>
    public DateTime? StartedAtUtc { get; set; }

    /// <summary>Prazo final absoluto. Nulo em coleta contínua. Reconexões não alteram este valor.</summary>
    public DateTime? EndsAtUtc { get; set; }

    public DateTime? FinishedAtUtc { get; set; }

    /// <summary>Encerramento manual solicitado; o supervisor finaliza a sessão.</summary>
    public DateTime? StopRequestedAtUtc { get; set; }

    /// <summary>Dias de retenção por horário de recebimento. Nulo = sem exclusão automática.</summary>
    public int? RetentionDays { get; set; }

    public CaptureSessionState State { get; set; }
    public string? StateReason { get; set; }

    public long MessagesReceived { get; set; }
    public long MessagesPersisted { get; set; }
    public long EventsNormalized { get; set; }
    public long ParseFailures { get; set; }

    /// <summary>Mensagens descartadas por escolha do usuário (ex.: somente xinternal_data excluído).</summary>
    public long MessagesExcluded { get; set; }

    /// <summary>Mensagens perdidas por fila cheia ou falha de gravação.</summary>
    public long MessagesLost { get; set; }

    public int Reconnections { get; set; }

    /// <summary>Saúde da captura. Uma vez degradada por perda possível, não volta a saudável.</summary>
    public CaptureHealth Health { get; set; }
    public string? HealthMessage { get; set; }
}
