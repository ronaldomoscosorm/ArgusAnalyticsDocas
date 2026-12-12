namespace RMTecnologia.ArgusMetadataCollector.Api.Configuration;

/// <summary>Autenticação da API local (seção "Authentication" do appsettings.json).</summary>
public class AuthenticationSettings
{
    /// <summary>Exige token JWT Bearer. Padrão: false.</summary>
    /// <remarks>
    /// Com <c>false</c> a API fica acessível sem token; por isso o Kestrel escuta somente em 127.0.0.1 por padrão.
    /// Antes de expor a API na rede, habilite e configure <see cref="JwtSecret"/> fora do appsettings.json versionado.
    /// </remarks>
    public bool Enabled { get; set; }

    /// <summary>Chave HS256, mínimo 32 caracteres. Deve vir de variável de ambiente ou cofre, nunca do arquivo versionado.</summary>
    public string JwtSecret { get; set; } = string.Empty;

    /// <summary>Emissor validado no token.</summary>
    public string JwtIssuer { get; set; } = "ArgusMetadataCollector";

    /// <summary>Público-alvo validado no token.</summary>
    public string JwtAudience { get; set; } = "ArgusMetadataCollector.Clients";
}
