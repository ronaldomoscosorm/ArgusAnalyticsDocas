using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace RMTecnologia.ArgusMetadataCollector.Core.Rtsp;

/// <summary>Autenticação RTSP Digest (MD5/SHA-256, qop=auth) e, se permitido, Basic.</summary>
/// <remarks>A senha nunca aparece em mensagens de erro, logs ou ToString.</remarks>
public sealed class RtspAuthenticator
{
    private readonly string _userName;
    private readonly string _password;
    private readonly bool _allowBasic;
    private readonly Func<string> _cnonceFactory;
    private Challenge? _challenge;
    private int _nonceCount;

    public RtspAuthenticator(string userName, string password, bool allowBasic, Func<string>? cnonceFactory = null)
    {
        _userName = userName ?? throw new ArgumentNullException(nameof(userName));
        _password = password ?? throw new ArgumentNullException(nameof(password));
        _allowBasic = allowBasic;
        _cnonceFactory = cnonceFactory ?? (() => Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant());
    }

    public bool HasChallenge => _challenge is not null;

    /// <summary>Escolhe o desafio mais forte entre os cabeçalhos WWW-Authenticate.</summary>
    /// <returns>Falso quando nenhum esquema aceitável foi oferecido.</returns>
    /// <exception cref="RtspException">Somente Basic oferecido e Basic desabilitado.</exception>
    public bool AcceptChallenge(IEnumerable<string> wwwAuthenticate, out bool stale)
    {
        stale = false;
        var challenges = wwwAuthenticate.Select(Parse).Where(c => c is not null).Select(c => c!).ToList();

        var digest = challenges
            .Where(c => c.Scheme == "digest" && c.Algorithm is "MD5" or "SHA-256")
            .OrderByDescending(c => c.Algorithm == "SHA-256")
            .FirstOrDefault();

        if (digest is not null)
        {
            stale = digest.Stale;
            if (_challenge?.Nonce != digest.Nonce)
                _nonceCount = 0;
            _challenge = digest;
            return true;
        }

        if (challenges.Any(c => c.Scheme == "basic"))
        {
            if (!_allowBasic)
                throw new RtspException(RtspFailureKind.Authentication,
                    "A câmera ofereceu apenas autenticação Basic, desabilitada nesta configuração.", 401);
            _challenge = new Challenge("basic", null, null, null, null, "MD5", false);
            return true;
        }

        return false;
    }

    /// <summary>Gera o cabeçalho Authorization para a requisição.</summary>
    public string? CreateHeader(string method, string uri)
    {
        if (_challenge is null)
            return null;

        if (_challenge.Scheme == "basic")
            return "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_userName}:{_password}"));

        var c = _challenge;
        var ha1 = Hash(c.Algorithm, $"{_userName}:{c.Realm}:{_password}");
        var ha2 = Hash(c.Algorithm, $"{method}:{uri}");

        var header = new StringBuilder("Digest ");
        header.Append(CultureInfo.InvariantCulture, $"username=\"{_userName}\", realm=\"{c.Realm}\", nonce=\"{c.Nonce}\", uri=\"{uri}\"");

        if (c.Qop is not null && c.Qop.Split(',').Select(q => q.Trim()).Contains("auth"))
        {
            var nc = (++_nonceCount).ToString("x8", CultureInfo.InvariantCulture);
            var cnonce = _cnonceFactory();
            var response = Hash(c.Algorithm, $"{ha1}:{c.Nonce}:{nc}:{cnonce}:auth:{ha2}");
            header.Append(CultureInfo.InvariantCulture, $", response=\"{response}\", qop=auth, nc={nc}, cnonce=\"{cnonce}\"");
        }
        else
        {
            header.Append(CultureInfo.InvariantCulture, $", response=\"{Hash(c.Algorithm, $"{ha1}:{c.Nonce}:{ha2}")}\"");
        }

        if (c.Algorithm != "MD5" || c.AlgorithmExplicit)
            header.Append(CultureInfo.InvariantCulture, $", algorithm={c.Algorithm}");
        if (c.Opaque is not null)
            header.Append(CultureInfo.InvariantCulture, $", opaque=\"{c.Opaque}\"");

        return header.ToString();
    }

    public override string ToString() => $"RtspAuthenticator({_userName})";

    private static string Hash(string algorithm, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        var hash = algorithm == "SHA-256" ? SHA256.HashData(bytes) : MD5.HashData(bytes);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static Challenge? Parse(string header)
    {
        var space = header.IndexOf(' ');
        var scheme = (space < 0 ? header : header[..space]).Trim().ToLowerInvariant();
        if (scheme == "basic")
            return new Challenge("basic", null, null, null, null, "MD5", false);
        if (scheme != "digest" || space < 0)
            return null;

        var parameters = ParseParameters(header[(space + 1)..]);
        parameters.TryGetValue("algorithm", out var algorithm);
        var normalized = (algorithm ?? "MD5").ToUpperInvariant();

        return new Challenge(
            "digest",
            parameters.GetValueOrDefault("realm") ?? string.Empty,
            parameters.GetValueOrDefault("nonce") ?? string.Empty,
            parameters.GetValueOrDefault("qop"),
            parameters.GetValueOrDefault("opaque"),
            normalized,
            string.Equals(parameters.GetValueOrDefault("stale"), "true", StringComparison.OrdinalIgnoreCase))
        {
            AlgorithmExplicit = algorithm is not null
        };
    }

    internal static Dictionary<string, string> ParseParameters(string text)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && (text[i] == ',' || char.IsWhiteSpace(text[i]))) i++;
            var keyStart = i;
            while (i < text.Length && text[i] != '=' && text[i] != ',') i++;
            var key = text[keyStart..i].Trim();
            if (i >= text.Length || text[i] != '=')
                continue;
            i++;

            string value;
            if (i < text.Length && text[i] == '"')
            {
                var sb = new StringBuilder();
                i++;
                while (i < text.Length && text[i] != '"')
                {
                    if (text[i] == '\\' && i + 1 < text.Length) i++;
                    sb.Append(text[i++]);
                }
                i++;
                value = sb.ToString();
            }
            else
            {
                var valueStart = i;
                while (i < text.Length && text[i] != ',') i++;
                value = text[valueStart..i].Trim();
            }

            if (key.Length > 0)
                result[key] = value;
        }
        return result;
    }

    private sealed record Challenge(string Scheme, string? Realm, string? Nonce, string? Qop, string? Opaque, string Algorithm, bool Stale)
    {
        public bool AlgorithmExplicit { get; init; }
    }
}
