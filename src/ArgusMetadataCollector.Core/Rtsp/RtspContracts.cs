namespace RMTecnologia.ArgusMetadataCollector.Core.Rtsp;

/// <summary>Parâmetros de uma conexão RTSP de metadados.</summary>
/// <remarks>A URL nunca contém credenciais; elas ficam em <see cref="UserName"/>/<see cref="Password"/>.</remarks>
public sealed class RtspClientOptions
{
    public required Uri Uri { get; init; }
    public string? UserName { get; init; }
    public string? Password { get; init; }
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan ResponseTimeout { get; init; } = TimeSpan.FromSeconds(15);
    public int MaxDocumentBytes { get; init; } = 32 * 1024 * 1024;
    public bool AllowBasicAuthentication { get; init; }

    /// <summary>Intervalo de keepalive; nulo = metade do timeout negociado (mínimo 5 s).</summary>
    public TimeSpan? KeepAliveInterval { get; init; }

    public string UserAgent { get; init; } = "ArgusMetadataCollector/1.0";
}

/// <summary>Dados da sessão RTSP estabelecida (SETUP concluído).</summary>
public sealed record RtspPlayInfo(string SessionId, TimeSpan SessionTimeout, string TrackControlUri, int RtpChannel);

/// <summary>Resultado de uma sondagem (OPTIONS + DESCRIBE) sem iniciar o fluxo.</summary>
public sealed record RtspProbeResult(IReadOnlyList<SdpMediaTrack> Tracks, SdpMediaTrack? MetadataTrack, IReadOnlyList<string> SupportedMethods);

/// <summary>Recebe os eventos de uma conexão em andamento.</summary>
public interface IRtspMetadataObserver
{
    /// <summary>
    /// Chamado após SETUP e antes de PLAY; marca o início de um novo segmento de conexão.
    /// Nenhum documento é entregue antes desta chamada concluir.
    /// </summary>
    ValueTask OnSessionEstablishedAsync(RtspPlayInfo info, CancellationToken cancellationToken);

    /// <summary>Documento XML remontado. Deve retornar rapidamente (não bloquear a leitura do socket).</summary>
    void OnDocument(byte[] payload, DateTime receivedAtUtc);

    /// <summary>Keepalive respondido: a sessão RTSP está viva, independentemente de haver eventos.</summary>
    void OnSessionVerified(DateTime verifiedAtUtc);

    /// <summary>Documentos descartados por lacuna de sequência ou tamanho.</summary>
    void OnDocumentsDiscarded(long totalDiscarded);
}

/// <summary>Cliente RTSP do track de metadados ONVIF.</summary>
public interface IRtspMetadataClient
{
    /// <summary>Conecta, autentica e lê o SDP sem iniciar o fluxo.</summary>
    Task<RtspProbeResult> ProbeAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Executa SETUP/PLAY e entrega documentos até o cancelamento (encerra com TEARDOWN e retorna normalmente)
    /// ou até uma falha (<see cref="RtspException"/>).
    /// </summary>
    Task RunAsync(IRtspMetadataObserver observer, CancellationToken cancellationToken);
}

/// <summary>Cria clientes RTSP (permite substituição em testes).</summary>
public interface IRtspClientFactory
{
    IRtspMetadataClient Create(RtspClientOptions options);
}
