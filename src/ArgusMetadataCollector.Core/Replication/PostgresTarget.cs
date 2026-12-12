using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Npgsql;

namespace RMTecnologia.ArgusMetadataCollector.Core.Replication;

/// <summary>Validação da connection string do Postgres e criação da conexão com TLS verificado.</summary>
public static class PostgresTarget
{
    private const string PasswordPlaceholder = "[YOUR-PASSWORD]";

    /// <summary>Converte a connection string (formato chave=valor ou URI <c>postgresql://</c>) e exige servidor, usuário e senha.</summary>
    /// <remarks>As mensagens de erro nunca repetem o valor informado, que contém a senha.</remarks>
    public static NpgsqlConnectionStringBuilder Parse(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException("Informe a connection string do Postgres.");
        value = value.Trim();

        NpgsqlConnectionStringBuilder builder;
        try
        {
            builder = value.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) || value.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase)
                ? FromUri(value)
                : new NpgsqlConnectionStringBuilder(value);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or UriFormatException or KeyNotFoundException)
        {
            throw new ArgumentException("Connection string do Postgres inválida. Use o formato do Supabase (Connect → Session pooler) ou Host=…;Username=…;Password=…;Database=….");
        }

        if (string.IsNullOrWhiteSpace(builder.Host) || string.IsNullOrWhiteSpace(builder.Username))
            throw new ArgumentException("A connection string precisa informar servidor e usuário.");
        if (string.IsNullOrEmpty(builder.Password) || builder.Password.Contains(PasswordPlaceholder, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Informe a senha do banco no lugar de {PasswordPlaceholder}.");
        if (string.IsNullOrWhiteSpace(builder.Database))
            builder.Database = "postgres";

        if (!IsLoopback(builder.Host))
            builder.SslMode = SslMode.VerifyFull;
        builder.ApplicationName = "ArgusMetadataCollector";
        builder.Pooling = true;
        builder.MaxPoolSize = 5;
        return builder;
    }

    /// <summary>Servidor, porta, banco e usuário, sem a senha.</summary>
    public static string Describe(NpgsqlConnectionStringBuilder builder) =>
        $"{builder.Host}:{builder.Port}/{builder.Database} (usuário {builder.Username})";

    /// <summary>Valida o certificado raiz em PEM e devolve o texto normalizado.</summary>
    public static string NormalizeRootCertificate(string pem)
    {
        try
        {
            using var certificate = X509Certificate2.CreateFromPem(pem.Trim());
            return certificate.ExportCertificatePem();
        }
        catch (CryptographicException)
        {
            throw new ArgumentException("Certificado raiz inválido: cole o conteúdo PEM (-----BEGIN CERTIFICATE-----) baixado no Supabase.");
        }
    }

    /// <summary>Cria a fonte de conexões; com certificado raiz informado, o servidor é validado contra ele, senão contra o repositório do sistema.</summary>
    public static NpgsqlDataSource CreateDataSource(string connectionString, string? rootCertificatePem, int commandTimeoutSeconds)
    {
        var builder = Parse(connectionString);
        builder.CommandTimeout = Math.Max(5, commandTimeoutSeconds);
        var dataSource = new NpgsqlDataSourceBuilder(builder.ConnectionString);
        if (!string.IsNullOrWhiteSpace(rootCertificatePem))
            dataSource.UseRootCertificate(X509Certificate2.CreateFromPem(rootCertificatePem));
        return dataSource.Build();
    }

    /// <summary>Remove a senha de uma mensagem de erro, por precaução.</summary>
    public static string Sanitize(string message, string? connectionString)
    {
        if (string.IsNullOrEmpty(connectionString))
            return message;
        try
        {
            var password = Parse(connectionString).Password;
            return string.IsNullOrEmpty(password) ? message : message.Replace(password, "***", StringComparison.Ordinal);
        }
        catch (ArgumentException)
        {
            return message;
        }
    }

    private static NpgsqlConnectionStringBuilder FromUri(string value)
    {
        var uri = new Uri(value);
        var user = uri.UserInfo.Split(':', 2);
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.IsDefaultPort || uri.Port <= 0 ? 5432 : uri.Port,
            Username = Uri.UnescapeDataString(user[0]),
            Password = user.Length > 1 ? Uri.UnescapeDataString(user[1]) : null,
            Database = Uri.UnescapeDataString(uri.AbsolutePath.Trim('/')),
        };
        foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = pair.Split('=', 2);
            if (kv[0].Equals("sslmode", StringComparison.OrdinalIgnoreCase) && kv.Length == 2)
                builder.SslMode = Enum.Parse<SslMode>(kv[1].Replace("-", ""), ignoreCase: true);
        }
        return builder;
    }

    private static bool IsLoopback(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || (IPAddress.TryParse(host, out var ip) && IPAddress.IsLoopback(ip));
}
