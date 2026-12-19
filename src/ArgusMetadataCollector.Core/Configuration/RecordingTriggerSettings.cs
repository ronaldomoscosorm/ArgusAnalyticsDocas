namespace RMTecnologia.ArgusMetadataCollector.Core.Configuration;

/// <summary>Parâmetros do sinal de gravação das docas (seção <c>Recording</c>). Câmera e entrada de cada doca ficam na tela Gravação.</summary>
public class RecordingTriggerSettings
{
    /// <summary>Intervalo de verificação das docas (padrão 5 s).</summary>
    public int UpdateIntervalSeconds { get; set; } = 5;

    /// <summary>Intervalo para religar a entrada enquanto a doca segue ocupada (padrão 20 s).</summary>
    public int RefreshIntervalSeconds { get; set; } = 20;

    /// <summary>
    /// Prazo, em segundos, que a câmera mantém a entrada ligada depois de cada comando (padrão 90 s). Se o coletor parar, a entrada
    /// desliga sozinha ao fim dele. Deve ser maior que <see cref="RefreshIntervalSeconds"/>.
    /// </summary>
    public int HoldSeconds { get; set; } = 90;

    /// <summary>Duração do teste feito pela tela (padrão 10 s).</summary>
    public int TestSeconds { get; set; } = 10;

    /// <summary>Tempo limite de cada requisição à câmera (padrão 5 s).</summary>
    public int RequestTimeoutSeconds { get; set; } = 5;

    /// <summary>Tempo sem conexão com a coleta da câmera da doca até ela ser tratada como sem dados (padrão 30 s).</summary>
    public int StaleAfterSeconds { get; set; } = 30;

    /// <summary>Maior espera entre tentativas após falhas seguidas (padrão 60 s).</summary>
    public int MaxRetryDelaySeconds { get; set; } = 60;
}
