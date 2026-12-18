namespace RMTecnologia.ArgusMetadataCollector.Api.Models;

public class UpdateRecordingTriggerRequest
{
    /// <summary>Câmera cuja entrada virtual é acionada.</summary>
    public int CameraId { get; set; }

    /// <summary>Entrada virtual, de 1 a 64.</summary>
    public int Port { get; set; } = 1;

    public bool Enabled { get; set; }
}
