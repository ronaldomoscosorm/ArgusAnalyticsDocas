namespace RMTecnologia.ArgusMetadataCollector.Core.Configuration;

/// <summary>Cálculo de permanência por doca (seção "DockStays" do appsettings.json).</summary>
/// <remarks>
/// A permanência é calculada pelo coletor a partir da contagem de objetos dos cenários vinculados à doca,
/// sem depender das regras de tempo configuradas na câmera. Os parâmetros usados acompanham cada resultado.
/// </remarks>
public class DockStaySettings
{
    /// <summary>Queda máxima da contagem a zero, em segundos, que não encerra a permanência. Padrão: 60.</summary>
    /// <remarks>
    /// Absorve perdas momentâneas de detecção do veículo parado: em 17/12/2026 a câmera perdeu o caminhão parado por 32 a 39 s e, com 30 s,
    /// a permanência era cortada. Custo: a doca só é dada como livre 60 s depois da saída, e trocas de veículo em menos de 60 s são unidas.
    /// </remarks>
    public int GapToleranceSeconds { get; set; } = 60;

    /// <summary>
    /// Presença de relance: uma presença mais curta que este tempo, isolada na vaga vazia, é ignorada (empilhadeira ou veículo cruzando
    /// a área). Padrão: 3 s; 0 desliga.
    /// </summary>
    /// <remarks>Só é ignorada se a vaga já estava vazia além da tolerância antes dela, ou continua vazia além da tolerância depois dela.</remarks>
    public int IsolatedMaxSeconds { get; set; } = 3;

    /// <summary>Vaga vazia mínima, antes e depois, para a presença de relance ser considerada isolada. Padrão: 15 s.</summary>
    public int IsolatedGapSeconds { get; set; } = 15;

    /// <summary>Relances seguidos cujo conjunto dura até isto são avaliados como um só (padrão 15 s; 0 avalia cada um sozinho).</summary>
    public int IsolatedClusterSeconds { get; set; } = 15;

    /// <summary>Quanto tempo uma foto que confirma o caminhão mantém a doca ocupada depois da tolerância (padrão 30 s).</summary>
    public int ProofReachSeconds { get; set; } = 30;

    /// <summary>Depois de o Claude dizer que a vaga está vazia, presenças até este tempo não contam como caminhão (padrão 15 s; 0 desliga).</summary>
    public int VacantGlanceSeconds { get; set; } = 15;

    /// <summary>
    /// "Vaga vazia" ou "outro caminhão" do Claude numa queda encerra a permanência no começo dela, mesmo que o caminhão seguinte chegue antes da
    /// tolerância (padrão: ligado). Desligado, a resposta só tira os relances curtos seguintes (<see cref="VacantGlanceSeconds"/>).
    /// </summary>
    public bool VacancyEndsStay { get; set; } = true;

    /// <summary>
    /// Confere a contagem com o limite (<c>Threshold</c>) do mesmo cenário (padrão 60 s; 0 desliga): quando o limite diz o contrário de uma contagem
    /// com pelo menos este tempo, vale o limite; e o estado repetido pela câmera ao reconectar mantém a permanência se nada mudou enquanto o coletor
    /// esteve parado. Ver <c>ThresholdStateFilter</c>.
    /// </summary>
    public int ThresholdCheckSeconds { get; set; } = 60;

    /// <summary>Duração mínima, em segundos, para uma permanência ser considerada. Padrão: 60.</summary>
    /// <remarks>Descarta detecções curtas de manobra e passagem. As descartadas são contadas no resumo.</remarks>
    public int MinimumDurationSeconds { get; set; } = 60;

    /// <summary>Silêncio máximo, em segundos, entre eventos dos cenários da doca. Padrão: 120.</summary>
    /// <remarks>
    /// O resumo por minuto (EventInterval) chega a cada 60 s; acima deste limite os dados são tratados como interrompidos
    /// e a permanência em andamento é encerrada como "interrompida", sem supor o que aconteceu no intervalo.
    /// </remarks>
    public int MaxSilenceSeconds { get; set; } = 120;

    /// <summary>Item de dados com a quantidade de objetos na área. Padrão: "total".</summary>
    public string CountItemName { get; set; } = "total";

    /// <summary>Faixas de duração. A faixa da permanência é a maior cujo início foi atingido. Vazio = <see cref="DefaultLevels"/>.</summary>
    /// <remarks>Sem valor padrão na propriedade: o binder acrescentaria as faixas do appsettings.json às padrão.</remarks>
    public DockStayLevel[] Levels { get; set; } = Array.Empty<DockStayLevel>();

    /// <summary>Amarelo ≥ 30 s, Laranja ≥ 2460 s, Vermelho ≥ 3360 s, Roxo ≥ 4260 s.</summary>
    public static IReadOnlyList<DockStayLevel> DefaultLevels { get; } = new DockStayLevel[]
    {
        new() { Name = "Amarelo", FromSeconds = 30 },
        new() { Name = "Laranja", FromSeconds = 2460 },
        new() { Name = "Vermelho", FromSeconds = 3360 },
        new() { Name = "Roxo", FromSeconds = 4260 }
    };
}

/// <summary>Faixa de duração de permanência.</summary>
public class DockStayLevel
{
    /// <summary>Nome exibido (ex.: Amarelo).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Duração mínima, em segundos, para a faixa.</summary>
    public int FromSeconds { get; set; }
}
