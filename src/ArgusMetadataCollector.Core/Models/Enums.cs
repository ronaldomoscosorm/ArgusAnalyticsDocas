namespace RMTecnologia.ArgusMetadataCollector.Core.Models;

/// <summary>Origem de uma mensagem bruta armazenada.</summary>
public enum MessageOrigin
{
    /// <summary>Recebida ao vivo de uma câmera durante uma sessão de coleta.</summary>
    Capture = 1,

    /// <summary>Importada de arquivo (ex.: XML exportado pelo AXIS Metadata Monitor).</summary>
    Import = 2
}

/// <summary>Estado do processamento (parsing) de uma mensagem bruta.</summary>
public enum ParseStatus
{
    Pending = 0,
    Parsed = 1,

    /// <summary>Payload preservado, mas não foi possível interpretá-lo.</summary>
    Failed = 2
}

/// <summary>Tipo de registro normalizado extraído de uma mensagem.</summary>
public enum MetadataEventKind
{
    /// <summary>Notificação de evento ONVIF (wsnt:NotificationMessage).</summary>
    Notification = 1,

    /// <summary>Frame de cena (tt:VideoAnalytics/tt:Frame).</summary>
    SceneFrame = 2
}

/// <summary>Valor normalizado do atributo PropertyOperation.</summary>
/// <remarks>
/// <see cref="Absent"/> significa que o atributo não veio na mensagem — não indica erro
/// nem mudança de estado. O valor original é sempre preservado em <c>OperationRaw</c>.
/// </remarks>
public enum PropertyOperation
{
    Absent = 0,
    Initialized = 1,
    Changed = 2,
    Deleted = 3,

    /// <summary>Valor presente porém não reconhecido.</summary>
    Unknown = 9
}

/// <summary>Grupo de um item dentro de tt:Message.</summary>
public enum MessageItemGroup
{
    Source = 1,
    Key = 2,
    Data = 3
}

/// <summary>Estado de uma sessão de coleta.</summary>
public enum CaptureSessionState
{
    Scheduled = 0,
    Running = 1,
    Completed = 2,
    Stopped = 3,

    /// <summary>Serviço reiniciou após o prazo final; a coleta não foi reaberta.</summary>
    Interrupted = 4,
    Failed = 5
}

/// <summary>Modo de término de uma sessão de coleta.</summary>
public enum CaptureDurationMode
{
    Duration = 1,
    UntilTime = 2,
    Continuous = 3
}

/// <summary>Tipo de incidente registrado durante a coleta.</summary>
public enum CaptureIncidentType
{
    NetworkFailure = 1,
    AuthenticationFailure = 2,
    CertificateRejected = 3,
    ApiNotSupported = 4,
    InvalidXml = 5,
    StorageUnavailable = 6,
    QueueOverflow = 7,
    HostSuspended = 8,
    ServiceRestart = 9
}

/// <summary>Saúde de uma sessão de coleta.</summary>
public enum CaptureHealth
{
    Healthy = 0,

    /// <summary>Captura continua, mas houve possível perda de dados.</summary>
    Degraded = 1,

    /// <summary>Falha ativa (ex.: armazenamento indisponível).</summary>
    Failed = 2
}

/// <summary>Situação do envio de um alerta.</summary>
public enum NotificationStatus
{
    Pending = 0,
    Sent = 1,

    /// <summary>Tentativas esgotadas ou envio não configurado.</summary>
    Failed = 2,

    /// <summary>Doca sem destinatários e sem lista geral.</summary>
    NoRecipients = 3
}

/// <summary>Conteúdo de um overlay.</summary>
public enum OverlayKind
{
    /// <summary>Contagem da própria câmera.</summary>
    Camera = 1,

    /// <summary>Soma de todas as câmeras do site.</summary>
    Summary = 2
}

/// <summary>Tipo de aparelho cadastrado em Câmeras.</summary>
public enum DeviceKind
{
    /// <summary>Câmera com analíticos: coleta, docas, overlay e analíticos.</summary>
    Camera = 0,

    /// <summary>Sinalizador luminoso (ex.: Axis D4200-VE): só recebe a cor das docas, sem coleta.</summary>
    Signal = 1
}
