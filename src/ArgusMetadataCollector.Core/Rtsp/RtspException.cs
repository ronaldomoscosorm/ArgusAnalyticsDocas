namespace RMTecnologia.ArgusMetadataCollector.Core.Rtsp;

/// <summary>Classificação da falha RTSP, usada para diagnóstico e incidentes.</summary>
public enum RtspFailureKind
{
    Network = 1,
    Authentication = 2,

    /// <summary>Recurso inexistente ou sem track de metadados.</summary>
    NotSupported = 3,
    Protocol = 4,
    Timeout = 5
}

/// <summary>Falha de conexão ou protocolo RTSP.</summary>
public class RtspException : Exception
{
    public RtspException(RtspFailureKind kind, string message, int? statusCode = null, Exception? innerException = null)
        : base(message, innerException)
    {
        Kind = kind;
        StatusCode = statusCode;
    }

    public RtspFailureKind Kind { get; }
    public int? StatusCode { get; }
}
