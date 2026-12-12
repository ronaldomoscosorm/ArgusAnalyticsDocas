namespace RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

/// <summary>Credencial de acesso à câmera, com a senha cifrada.</summary>
/// <remarks>A senha em claro nunca é gravada; ver <c>ISecretProtector</c>.</remarks>
public class CameraCredential
{
    public int CameraId { get; set; }
    public Camera? Camera { get; set; }
    public string UserName { get; set; } = string.Empty;
    public byte[] ProtectedSecret { get; set; } = Array.Empty<byte>();
    public DateTime UpdatedAtUtc { get; set; }
}
