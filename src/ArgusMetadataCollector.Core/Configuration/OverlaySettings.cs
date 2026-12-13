namespace RMTecnologia.ArgusMetadataCollector.Core.Configuration;

/// <summary>Parâmetros de operação do overlay (seção <c>Overlay</c>). A ativação e os textos ficam na tela Overlay.</summary>
public class OverlaySettings
{
    /// <summary>Intervalo de verificação dos valores (padrão 2 s).</summary>
    public int UpdateIntervalSeconds { get; set; } = 2;

    /// <summary>Intervalo para conferir o overlay na câmera e reenviar os valores, mesmo sem mudança (padrão 60 s).</summary>
    public int RefreshIntervalSeconds { get; set; } = 60;

    /// <summary>Tempo limite de cada requisição à câmera (padrão 5 s).</summary>
    public int RequestTimeoutSeconds { get; set; } = 5;

    /// <summary>Tempo sem conexão com a coleta da câmera até o valor ser trocado por <see cref="StaleText"/> (padrão 30 s).</summary>
    public int StaleAfterSeconds { get; set; } = 30;

    /// <summary>Texto exibido sem dados confiáveis.</summary>
    public string StaleText { get; set; } = "SEM DADOS";

    /// <summary>Alarme de uma doca livre.</summary>
    public string DockFreeText { get; set; } = "LIVRE";

    /// <summary>Alarme de uma doca desativada pelo usuário.</summary>
    public string DockDisabledText { get; set; } = "DESATIVADA";

    /// <summary>Nome do alarme por faixa de <c>DockStays:Levels</c>. Faixa ausente aparece com o próprio nome.</summary>
    public Dictionary<string, string> DockLevelTexts { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Amarelo"] = "EM USO",
        ["Laranja"] = "EM ATENÇÃO",
        ["Vermelho"] = "ATRASADO",
        ["Roxo"] = "ATRASADO CRÍTICO"
    };

    /// <summary>Câmeras atualizadas ao mesmo tempo (padrão 10).</summary>
    public int MaxConcurrentCameras { get; set; } = 10;

    /// <summary>Maior espera entre tentativas após falhas seguidas (padrão 60 s).</summary>
    public int MaxRetryDelaySeconds { get; set; } = 60;
}
