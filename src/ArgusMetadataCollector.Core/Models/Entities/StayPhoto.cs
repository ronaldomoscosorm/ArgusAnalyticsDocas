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

    public DateTime UpdatedAtUtc { get; set; }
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

    public List<StayPhoto> Photos { get; set; } = new();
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
