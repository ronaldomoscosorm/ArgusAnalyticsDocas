using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Services;

namespace RMTecnologia.ArgusMetadataCollector.Core.Vapix;

/// <summary>Validação TLS conforme as opções da câmera, guardando o certificado apresentado.</summary>
internal sealed class CertificateValidator
{
    private readonly Camera _camera;

    public CertificateValidator(Camera camera) => _camera = camera;

    public TestStepStatus Status { get; private set; } = TestStepStatus.NotTested;
    public bool Rejected => Status == TestStepStatus.Failed;
    public PresentedCertificate? Presented { get; private set; }

    /// <summary>
    /// Ligado quando a senha Basic é liberada: a partir daí só aceita certificado validado,
    /// mesmo com a validação ignorada na câmera, para a senha não seguir para um certificado não confirmado.
    /// </summary>
    public bool RequireValidated { get; set; }

    private bool IgnoreAllowed => _camera.IgnoreCertificateValidation && !RequireValidated;

    public bool Validate(object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        if (certificate is null)
        {
            Presented = null;
            Status = IgnoreAllowed ? TestStepStatus.Ignored : TestStepStatus.Failed;
            return IgnoreAllowed;
        }

        using var leaf = new X509Certificate2(certificate);
        var problems = Describe(errors, chain);
        var accepted = errors == SslPolicyErrors.None || IsTrustedByCamera(leaf, chain, errors, problems);
        if (accepted)
            problems.Clear();

        Presented = Capture(leaf, problems);
        Status = accepted ? TestStepStatus.Ok : IgnoreAllowed ? TestStepStatus.Ignored : TestStepStatus.Failed;
        return accepted || IgnoreAllowed;
    }

    private bool IsTrustedByCamera(X509Certificate2 leaf, X509Chain? presentedChain, SslPolicyErrors errors, List<string> problems)
    {
        if (string.IsNullOrWhiteSpace(_camera.TrustedCertificatePem))
            return false;

        var trusted = new X509Certificate2Collection();
        trusted.ImportFromPem(_camera.TrustedCertificatePem);
        if (trusted.Any(t => t.RawData.AsSpan().SequenceEqual(leaf.RawData)))
            return true;

        if (errors.HasFlag(SslPolicyErrors.RemoteCertificateNotAvailable) || errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch))
            return false;

        using var custom = new X509Chain();
        custom.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        custom.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        custom.ChainPolicy.CustomTrustStore.AddRange(trusted);
        if (presentedChain is not null)
            foreach (var element in presentedChain.ChainElements)
                custom.ChainPolicy.ExtraStore.Add(element.Certificate);
        if (custom.Build(leaf))
            return true;

        problems.Add("cadeia não fecha no certificado/autoridade cadastrado(a) para esta câmera");
        return false;
    }

    private static List<string> Describe(SslPolicyErrors errors, X509Chain? chain)
    {
        var problems = new List<string>();
        if (errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch))
            problems.Add("nome/IP do certificado não corresponde ao endereço da câmera");
        if (errors.HasFlag(SslPolicyErrors.RemoteCertificateChainErrors))
        {
            var statuses = chain?.ChainStatus.Select(s => s.Status switch
            {
                X509ChainStatusFlags.UntrustedRoot or X509ChainStatusFlags.PartialChain => "emissor não confiável (autoassinado ou CA não cadastrada)",
                X509ChainStatusFlags.NotTimeValid => "certificado expirado ou ainda não válido",
                X509ChainStatusFlags.Revoked => "certificado revogado",
                _ => s.StatusInformation.Trim()
            }).Distinct().ToList();
            problems.AddRange(statuses is { Count: > 0 } ? statuses : new List<string> { "cadeia de certificação inválida" });
        }
        if (errors.HasFlag(SslPolicyErrors.RemoteCertificateNotAvailable))
            problems.Add("a câmera não apresentou certificado");
        return problems;
    }

    private static PresentedCertificate Capture(X509Certificate2 leaf, List<string> problems)
    {
        var sans = leaf.Extensions.OfType<X509SubjectAlternativeNameExtension>()
            .SelectMany(e => e.EnumerateDnsNames().Select(d => "DNS:" + d).Concat(e.EnumerateIPAddresses().Select(ip => "IP:" + ip)))
            .ToList();
        return new PresentedCertificate(
            leaf.Subject,
            leaf.Issuer,
            leaf.NotBefore.ToUniversalTime(),
            leaf.NotAfter.ToUniversalTime(),
            Convert.ToHexString(SHA256.HashData(leaf.RawData)),
            sans,
            problems.ToList(),
            leaf.ExportCertificatePem());
    }
}
