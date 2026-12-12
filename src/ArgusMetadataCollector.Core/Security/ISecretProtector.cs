namespace RMTecnologia.ArgusMetadataCollector.Core.Security;

/// <summary>Cifra segredos em repouso (no Windows: DPAPI).</summary>
public interface ISecretProtector
{
    byte[] Protect(byte[] plaintext);
    byte[] Unprotect(byte[] protectedData);
}
