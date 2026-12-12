namespace RMTecnologia.ArgusMetadataCollector.Core.Configuration;

/// <summary>Comportamento da captura (seção "Capture" do appsettings.json).</summary>
public class CaptureSettings
{
    /// <summary>Capacidade da fila entre recepção e gravação. Fila cheia = perda sinalizada.</summary>
    public int QueueCapacity { get; set; } = 2000;

    /// <summary>Primeira espera antes de reconectar (dobra a cada falha).</summary>
    public int InitialReconnectDelayMs { get; set; } = 1000;

    /// <summary>Espera máxima entre tentativas de reconexão. Requisito: 30 s.</summary>
    public int MaxReconnectDelayMs { get; set; } = 30000;

    /// <summary>Conexão que durou ao menos este tempo zera a espera progressiva.</summary>
    public int StableConnectionSeconds { get; set; } = 30;

    public int ConnectTimeoutSeconds { get; set; } = 10;
    public int ResponseTimeoutSeconds { get; set; } = 15;

    /// <summary>Intervalo de keepalive; 0 = metade do timeout negociado pela câmera.</summary>
    public int KeepAliveSeconds { get; set; }

    /// <summary>Intervalo do supervisor para iniciar/encerrar sessões.</summary>
    public int SupervisorPollMs { get; set; } = 2000;

    /// <summary>Intervalo de gravação dos contadores e verificações no banco.</summary>
    public int CounterFlushMs { get; set; } = 2000;

    /// <summary>Tentativas de gravação de uma mensagem antes de declarar perda.</summary>
    public int PersistAttempts { get; set; } = 3;

    /// <summary>
    /// Permite autenticação Basic onde a senha ficaria exposta: no RTSP (sem TLS) e no HTTPS com validação do certificado ignorada.
    /// </summary>
    /// <remarks>
    /// <c>false</c> (padrão): RTSP só com Digest; HTTPS aceita Basic apenas com o certificado da câmera validado.
    /// Com <c>true</c>, a senha pode trafegar só codificada em Base64; use somente se a câmera não oferecer alternativa.
    /// </remarks>
    public bool AllowBasicAuthentication { get; set; }
}
