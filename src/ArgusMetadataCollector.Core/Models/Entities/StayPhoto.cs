namespace RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

/// <summary>Fotos de conferência de uma doca: câmera de onde vêm as fotos e se estão ligadas.</summary>
public class DockPhotoSetting
{
    public int Id { get; set; }

    /// <summary>Código da doca, em maiúsculas.</summary>
    public string DockCode { get; set; } = string.Empty;

    /// <summary>Câmera que tira as fotos, cadastrada em Câmeras.</summary>
    public int CameraId { get; set; }

    public bool Enabled { get; set; }

    /// <summary>Região da vaga na foto, de 0 a 1 (esquerda, topo, largura, altura). Nula: região padrão.</summary>
    public double? RegionX { get; set; }
    public double? RegionY { get; set; }
    public double? RegionWidth { get; set; }
    public double? RegionHeight { get; set; }

    /// <summary>Junta sozinho os casos de "provável mesmo caminhão" com nota de pelo menos <see cref="AutoJoinThreshold"/>. Desligado por padrão.</summary>
    public bool AutoJoin { get; set; }

    public double AutoJoinThreshold { get; set; } = 0.85;

    /// <summary>Confere por foto se o caminhão continua na vaga quando a câmera deixa de detectá-lo, antes de liberar a doca.</summary>
    public bool LiveCheck { get; set; }

    /// <summary>Consulta o Claude quando a comparação das fotos fica em dúvida. Envia o recorte da vaga para a Anthropic. Desligado por padrão.</summary>
    public bool AiCheck { get; set; }

    /// <summary>Envia as fotos de entrada e saída ao Supabase, para o painel. Mostram placas e pessoas. Desligado por padrão.</summary>
    public bool CloudUpload { get; set; }

    public DateTime UpdatedAtUtc { get; set; }
}

/// <summary>Foto que confirmou o caminhão na vaga enquanto a câmera não o detectava. Entra no cálculo das permanências.</summary>
/// <remarks>Fica guardada mesmo depois de a foto ser apagada: sem ela, um novo cálculo voltaria a cortar a permanência.</remarks>
public class DockPresenceProof
{
    public long Id { get; set; }

    /// <summary>Código da doca, em maiúsculas.</summary>
    public string DockCode { get; set; } = string.Empty;

    public DateTime AtUtc { get; set; }

    /// <summary>Nota de semelhança (0 a 1) com a foto do caminhão parado.</summary>
    public double Score { get; set; }

    /// <summary>Confirmada a partir de uma resposta do Claude, com a nota abaixo do limite.</summary>
    public bool ByAi { get; set; }
}

/// <summary>
/// O Claude disse que a vaga estava vazia (ou com outro caminhão) numa queda da detecção. Depois disso, presenças curtas não contam como caminhão
/// até voltar uma presença longa: são a empilhadeira na vaga, não o caminhão (D05 em 27/12/2026, saída às 23:28:29 e relances até 23:30:20).
/// </summary>
public class DockVacancyProof
{
    public long Id { get; set; }

    /// <summary>Código da doca, em maiúsculas.</summary>
    public string DockCode { get; set; } = string.Empty;

    /// <summary>Horário da foto que o Claude analisou.</summary>
    public DateTime AtUtc { get; set; }
}

/// <summary>Chave da API do Claude (uma linha). Cifrada pelo <c>ISecretProtector</c>; nunca é devolvida pela API.</summary>
public class PhotoAiKey
{
    public int Id { get; set; }

    public byte[] ProtectedApiKey { get; set; } = Array.Empty<byte>();

    public DateTime UpdatedAtUtc { get; set; }
}

/// <summary>Decisão do administrador sobre uma permanência com fotos.</summary>
public enum StayDecision
{
    None,

    /// <summary>Mesmo caminhão: a permanência continua a anterior.</summary>
    Joined,

    /// <summary>Caminhões diferentes: as permanências ficam separadas.</summary>
    KeptSeparate,

    /// <summary>O caminhão já estava na doca: a entrada passa a ser a da primeira foto parecida.</summary>
    StartAdjusted,

    /// <summary>A entrada registrada está certa.</summary>
    KeptStart,
}

/// <summary>Fotos de uma permanência. Enquanto <see cref="FinalizedAtUtc"/> é nulo, guarda todas as fotos tiradas; ao final, só as escolhidas.</summary>
public class StayPhotoSet
{
    public int Id { get; set; }

    public string DockCode { get; set; } = string.Empty;

    /// <summary>Câmera que tirou as fotos.</summary>
    public int CameraId { get; set; }

    /// <summary>Entrada do caminhão (estimada durante a permanência; a do cálculo depois de finalizada).</summary>
    public DateTime StayStartUtc { get; set; }

    /// <summary>Saída: a volta a zero que encerrou a permanência. Nula até finalizar.</summary>
    public DateTime? StayEndUtc { get; set; }

    public double? DurationSeconds { get; set; }

    /// <summary>Faixa atingida (Amarelo, Laranja, Vermelho, Roxo).</summary>
    public string? Level { get; set; }

    /// <summary>Verdadeiro quando houve momento suspeito de troca de caminhão.</summary>
    public bool Suspect { get; set; }

    /// <summary>Momentos suspeitos, um por linha, em horário de Brasília.</summary>
    public string? Reasons { get; set; }

    public DateTime? LastCaptureUtc { get; set; }

    /// <summary>A doca ficou livre (ou outra permanência começou): a finalização pode escolher as fotos.</summary>
    public DateTime? ClosedAtUtc { get; set; }

    public DateTime? FinalizedAtUtc { get; set; }

    /// <summary>Câmera da permanência no cálculo do coletor (a do vínculo da doca, a mesma do Supabase).</summary>
    public int? StayCameraId { get; set; }

    /// <summary>Permanência anterior que a comparação indica ser o mesmo caminhão.</summary>
    public int? SameTruckSetId { get; set; }

    /// <summary>Nota de semelhança (0 a 1) entre a última foto da anterior e a primeira desta.</summary>
    public double? SameTruckScore { get; set; }

    /// <summary>Saída da permanência anterior, para juntar.</summary>
    public DateTime? PreviousEndUtc { get; set; }

    /// <summary>Horário provável em que o caminhão já estava na doca (primeira foto parecida de uma presença curta).</summary>
    public DateTime? AlreadySinceUtc { get; set; }

    public double? AlreadyScore { get; set; }

    /// <summary>Foto da presença curta comparada.</summary>
    public long? AlreadyPhotoId { get; set; }

    public StayDecision Decision { get; set; }

    public bool DecisionAutomatic { get; set; }

    public DateTime? DecidedAtUtc { get; set; }

    /// <summary>A decisão ainda não foi gravada no Supabase.</summary>
    public bool DecisionPending { get; set; }

    public string? DecisionError { get; set; }

    /// <summary>Resposta do Claude sobre ser o mesmo caminhão da permanência anterior; nula sem consulta.</summary>
    public string? AiVerdict { get; set; }

    public string? AiReason { get; set; }

    /// <summary>As fotos ainda não foram enviadas ao Supabase.</summary>
    public bool UploadPending { get; set; }

    /// <summary>Quando as fotos foram enviadas ao Supabase; nulo se nunca foram.</summary>
    public DateTime? UploadedAtUtc { get; set; }

    /// <summary>Os vazios desta permanência já foram conferidos. Falso nas permanências finalizadas antes da 1.0.34.</summary>
    public bool SwapsChecked { get; set; }

    public List<StaySwap> Swaps { get; set; } = new();

    public List<StayPhoto> Photos { get; set; } = new();
}

/// <summary>O que vale para um vazio em que o caminhão pode ter sido trocado.</summary>
public enum StaySwapState
{
    /// <summary>Possível troca, sem decisão.</summary>
    Open,

    /// <summary>Dois caminhões: a permanência é separada neste vazio.</summary>
    Split,

    /// <summary>Mesmo caminhão: a permanência continua inteira.</summary>
    Kept,
}

/// <summary>Vazio dentro de uma permanência em que um caminhão pode ter saído e outro entrado.</summary>
public class StaySwap
{
    public int Id { get; set; }

    public int StayPhotoSetId { get; set; }
    public StayPhotoSet? Set { get; set; }

    /// <summary>A vaga ficou vazia: saída do primeiro caminhão, se for separada.</summary>
    public DateTime FromUtc { get; set; }

    /// <summary>A vaga voltou a ser ocupada: entrada do segundo caminhão, se for separada.</summary>
    public DateTime ToUtc { get; set; }

    /// <summary>Texto do momento em <see cref="StayPhotoSet.Reasons"/>.</summary>
    public string? Reason { get; set; }

    public long? BeforePhotoId { get; set; }
    public long? AfterPhotoId { get; set; }

    /// <summary>Semelhança só de cor (0 a 1) entre as duas fotos; nula sem as duas fotos do caminhão parado.</summary>
    public double? ColorScore { get; set; }

    public StaySwapState State { get; set; }
    public bool Automatic { get; set; }
    public DateTime? DecidedAtUtc { get; set; }

    /// <summary>A decisão ainda não foi gravada no Supabase.</summary>
    public bool Pending { get; set; }

    public string? Error { get; set; }

    /// <summary>
    /// Resposta do Claude sobre as duas fotos ou, no começo da permanência sem caminhão parado antes do vazio, sobre a foto de antes
    /// (<c>TruckInBay</c> ou <c>EmptyBay</c>); nula sem consulta.
    /// </summary>
    public string? AiVerdict { get; set; }

    public string? AiReason { get; set; }
}

public enum StayPhotoKind
{
    /// <summary>Tirada durante a permanência; sai na finalização se não for escolhida.</summary>
    Pending,

    /// <summary>Primeira foto com o caminhão.</summary>
    Entry,

    /// <summary>Última foto antes da saída.</summary>
    Exit,

    /// <summary>Antes ou depois de um momento suspeito.</summary>
    Suspect,

    /// <summary>Logo que a câmera deixou de detectar o caminhão: ele saindo. Não entra nas comparações, porque a vaga pode estar vazia.</summary>
    Leaving,

    /// <summary>Caminhão já parado, no começo da permanência.</summary>
    Parked,

    /// <summary>Logo que a câmera detectou o caminhão, antes de a doca ser dada como ocupada: ele entrando. Fora das comparações.</summary>
    Arriving,

    /// <summary>Segundos antes de a câmera deixar de detectar o caminhão. Fora das comparações, porque ele já pode estar em movimento.</summary>
    LastSeen,
}

/// <summary>Uma foto JPEG, guardada em arquivo na pasta de fotos.</summary>
public class StayPhoto
{
    public long Id { get; set; }

    public int StayPhotoSetId { get; set; }
    public StayPhotoSet? Set { get; set; }

    public StayPhotoKind Kind { get; set; }

    public DateTime CapturedAtUtc { get; set; }

    /// <summary>Caminho relativo à pasta de fotos.</summary>
    public string FileName { get; set; } = string.Empty;

    public int Bytes { get; set; }

    /// <summary>Por que foi guardada (ex.: "Antes: vaga vazia por 59 s às 09:30:10").</summary>
    public string? Note { get; set; }
}
