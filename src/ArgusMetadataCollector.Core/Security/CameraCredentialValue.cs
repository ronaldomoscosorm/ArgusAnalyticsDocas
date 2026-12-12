namespace RMTecnologia.ArgusMetadataCollector.Core.Security;

/// <summary>Credencial em memória. <see cref="ToString"/> nunca expõe a senha.</summary>
public sealed class CameraCredentialValue
{
    public CameraCredentialValue(string userName, string password)
    {
        UserName = userName;
        Password = password;
    }

    public string UserName { get; }
    public string Password { get; }

    public override string ToString() => $"{UserName} (senha oculta)";
}
