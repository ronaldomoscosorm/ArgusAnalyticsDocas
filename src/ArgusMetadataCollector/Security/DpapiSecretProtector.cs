using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using RMTecnologia.ArgusMetadataCollector.Core.Security;

namespace RMTecnologia.ArgusMetadataCollector.Security;

/// <summary>Cifra segredos com DPAPI no escopo da máquina.</summary>
/// <remarks>
/// Escopo LocalMachine porque o cadastro (linha de comando, usuário administrador) e o serviço
/// (LocalSystem ou conta de serviço) rodam em contas diferentes; o Credential Manager é por usuário.
/// O segredo só pode ser decifrado nesta máquina. Proteja o arquivo do banco com ACL restrita.
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed class DpapiSecretProtector : ISecretProtector
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("RMTecnologia.ArgusMetadataCollector.CameraCredential.v1");

    /// <inheritdoc />
    public byte[] Protect(byte[] plaintext) =>
        ProtectedData.Protect(plaintext, Entropy, DataProtectionScope.LocalMachine);

    /// <inheritdoc />
    public byte[] Unprotect(byte[] protectedData) =>
        ProtectedData.Unprotect(protectedData, Entropy, DataProtectionScope.LocalMachine);
}
