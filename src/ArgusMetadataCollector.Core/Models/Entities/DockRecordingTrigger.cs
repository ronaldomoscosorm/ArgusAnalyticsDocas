namespace RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

/// <summary>Entrada virtual de uma câmera que o coletor mantém ligada enquanto a doca tem permanência, para o gravador gravar.</summary>
public class DockRecordingTrigger
{
    public int Id { get; set; }

    /// <summary>Código da doca, em maiúsculas.</summary>
    public string DockCode { get; set; } = string.Empty;

    /// <summary>Câmera cuja entrada virtual é acionada, cadastrada em Câmeras.</summary>
    public int CameraId { get; set; }

    /// <summary>Número da entrada virtual na câmera (1 a 64).</summary>
    public int Port { get; set; } = 1;

    public bool Enabled { get; set; }

    public DateTime UpdatedAtUtc { get; set; }
}
