namespace RMTecnologia.ArgusMetadataCollector.Core.Configuration;

/// <summary>Parâmetros de operação dos sinalizadores das docas (seção <c>Signals</c>). Aparelhos e perfis ficam na tela Sinalizadores.</summary>
public class SignalSettings
{
    /// <summary>Intervalo de verificação da cor das docas (padrão 2 s).</summary>
    public int UpdateIntervalSeconds { get; set; } = 2;

    /// <summary>Intervalo para conferir o aparelho e reenviar o perfil, mesmo sem mudança (padrão 60 s). Recupera o aparelho reiniciado.</summary>
    public int RefreshIntervalSeconds { get; set; } = 60;

    /// <summary>Tempo limite de cada requisição ao aparelho (padrão 5 s).</summary>
    public int RequestTimeoutSeconds { get; set; } = 5;

    /// <summary>Tempo sem conexão com a coleta da câmera da doca até ela ser tratada como sem dados (padrão 30 s).</summary>
    public int StaleAfterSeconds { get; set; } = 30;

    /// <summary>Tempo de cada cor no teste de cores (padrão 5 s).</summary>
    public int DemoStepSeconds { get; set; } = 5;

    /// <summary>Aparelhos atualizados ao mesmo tempo (padrão 10).</summary>
    public int MaxConcurrentDevices { get; set; } = 10;

    /// <summary>Maior espera entre tentativas após falhas seguidas (padrão 60 s).</summary>
    public int MaxRetryDelaySeconds { get; set; } = 60;
}
