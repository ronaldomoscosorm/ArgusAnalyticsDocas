namespace RMTecnologia.ArgusMetadataCollector.Core.Configuration;

/// <summary>Parâmetros das fotos de conferência das permanências (seção <c>Photos</c>). A câmera de cada doca fica na tela Fotos.</summary>
public class StayPhotoSettings
{
    /// <summary>Pasta das fotos; relativa à pasta do serviço (padrão <c>data/photos</c>).</summary>
    public string Directory { get; set; } = "data/photos";

    /// <summary>Intervalo de verificação das docas (padrão 5 s): quanto menor, mais perto da chegada e da saída saem as fotos.</summary>
    public int UpdateIntervalSeconds { get; set; } = 5;

    /// <summary>Intervalo entre fotos enquanto a doca está ocupada (padrão 60 s).</summary>
    public int CaptureIntervalSeconds { get; set; } = 60;

    /// <summary>Resolução pedida à câmera (padrão <c>1280x720</c>); vazio usa a da câmera.</summary>
    public string Resolution { get; set; } = "1280x720";

    /// <summary>Compressão JPEG da Axis, de 0 a 100 (padrão 30; maior = arquivo menor).</summary>
    public int Compression { get; set; } = 30;

    /// <summary>Dias que as fotos ficam guardadas (padrão 30).</summary>
    public int RetentionDays { get; set; } = 30;

    /// <summary>Tempo limite de cada foto (padrão 10 s).</summary>
    public int RequestTimeoutSeconds { get; set; } = 10;

    /// <summary>Tempo sem conexão com a coleta da câmera da doca até ela ser tratada como sem dados (padrão 30 s).</summary>
    public int StaleAfterSeconds { get; set; } = 30;

    /// <summary>Maior espera entre tentativas após falhas seguidas (padrão 60 s).</summary>
    public int MaxRetryDelaySeconds { get; set; } = 60;

    /// <summary>Espera depois que a doca fica livre para escolher as fotos, com os eventos já gravados (padrão 15 s).</summary>
    public int FinalizeAfterSeconds { get; set; } = 15;

    /// <summary>Vaga vazia, abaixo da tolerância, a partir da qual o momento é suspeito de troca (padrão 20 s).</summary>
    public int SuspectGapSeconds { get; set; } = 20;

    /// <summary>
    /// Maior trecho no começo da permanência, antes de um vazio suspeito, que o Claude pode tirar sozinho quando a foto dele não mostra caminhão na
    /// vaga (padrão 300 s; 0 desliga). Caso da D05 em 29/12/2026: empilhadeira contada como caminhão por 36 s, 55 s de vaga vazia e o caminhão depois.
    /// </summary>
    public int FalseStartMaxSeconds { get; set; } = 300;

    /// <summary>Janela usada para contar quedas seguidas (padrão 5 min).</summary>
    public int SuspectWindowMinutes { get; set; } = 5;

    /// <summary>Quedas na janela a partir das quais o trecho é suspeito (padrão 20).</summary>
    public int SuspectDropsPerWindow { get; set; } = 20;

    /// <summary>Nota de semelhança (0 a 1) a partir da qual duas fotos mostram o mesmo caminhão (padrão 0,68; nas fotos da D05 de 21-22/12/2026: mesmo caminhão 0,71 a 0,99, diferentes ou doca vazia 0,28 a 0,65).</summary>
    public double SimilarityThreshold { get; set; } = 0.68;

    /// <summary>Semelhança só de cor abaixo da qual os caminhões de antes e depois de um vazio são diferentes e a permanência é separada sozinha (padrão 0,70; 0 desliga). Nas fotos da D05: mesmo caminhão 0,75 a 0,96; branco e amarelo 0,61 a 0,66; dois brancos diferentes 0,77 a 0,91, que a cor não distingue.</summary>
    public double SwapColorThreshold { get; set; } = 0.70;

    /// <summary>Conferência ao vivo: nota mínima para a foto confirmar que o caminhão continua na vaga (padrão 0,85; nas fotos da D05 de 23/12/2026, caminhões diferentes chegaram a 0,80 e a vaga vazia a 0,69).</summary>
    public double LiveCheckThreshold { get; set; } = 0.85;

    /// <summary>Conferência ao vivo: intervalo entre fotos enquanto a câmera não detecta o caminhão (padrão 10 s).</summary>
    public int LiveCheckIntervalSeconds { get; set; } = 10;

    /// <summary>Conferência ao vivo: tempo máximo sem detecção em que as fotos mantêm a doca ocupada (padrão 15 min; a maior perda medida foi de 7 min 36 s).</summary>
    public int LiveCheckMaxMinutes { get; set; } = 15;

    /// <summary>
    /// Conferência ao vivo: tempo máximo sem detecção depois de o Claude confirmar o caminhão na queda (padrão 60 min; 0 usa <see cref="LiveCheckMaxMinutes"/>).
    /// Na D05 em 30/12/2026, caixas na frente da cabine deixaram a câmera 46 min sem detectar o caminhão parado.
    /// </summary>
    public int LiveCheckAiMaxMinutes { get; set; } = 60;

    /// <summary>Modelo do Claude consultado nas dúvidas. A chave fica cifrada no banco local, pela tela Fotos.</summary>
    public string AiModel { get; set; } = "claude-opus-5-6";

    /// <summary>Tempo limite de cada consulta ao Claude (padrão 20 s).</summary>
    public int AiTimeoutSeconds { get; set; } = 20;

    /// <summary>Máximo de consultas ao Claude por dia, somando as docas (padrão 200). Ao chegar nele, vale a regra sem IA até o dia seguinte.</summary>
    public int AiMaxCallsPerDay { get; set; } = 200;

    /// <summary>Intervalo máximo entre duas permanências para marcar "provável mesmo caminhão" (padrão 15 min).</summary>
    public int SameTruckWindowMinutes { get; set; } = 15;

    /// <summary>Quanto antes da entrada procurar fotos de presença curta para "caminhão já estava na doca" (padrão 30 min).</summary>
    public int AlreadyPresentWindowMinutes { get; set; } = 30;

    /// <summary>Momentos suspeitos guardados por permanência, cada um com a foto de antes e a de depois (padrão 3).</summary>
    public int MaxSuspicions { get; set; } = 3;
}
