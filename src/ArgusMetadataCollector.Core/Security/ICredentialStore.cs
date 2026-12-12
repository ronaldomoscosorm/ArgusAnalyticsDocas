namespace RMTecnologia.ArgusMetadataCollector.Core.Security;

/// <summary>Armazenamento protegido das credenciais das câmeras.</summary>
public interface ICredentialStore
{
    Task SetAsync(int cameraId, string userName, string password, CancellationToken cancellationToken = default);

    /// <returns>Nulo quando a câmera não tem credencial cadastrada.</returns>
    Task<CameraCredentialValue?> GetAsync(int cameraId, CancellationToken cancellationToken = default);

    /// <summary>Usuário cadastrado por câmera, sem decifrar senhas.</summary>
    Task<IReadOnlyDictionary<int, string>> ListUserNamesAsync(CancellationToken cancellationToken = default);
}
