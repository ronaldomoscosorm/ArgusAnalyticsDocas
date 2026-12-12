using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RMTecnologia.ArgusMetadataCollector.Core.Capture;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Rtsp;
using RMTecnologia.ArgusMetadataCollector.Core.Security;
using RMTecnologia.ArgusMetadataCollector.Core.Vapix;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace RMTecnologia.ArgusMetadataCollector.Core.Services;

/// <inheritdoc />
public class CameraService : ICameraService
{
    private readonly CollectorDbContext _db;
    private readonly ICredentialStore _credentials;
    private readonly IRtspClientFactory _rtsp;
    private readonly IVapixProbe _vapix;
    private readonly CaptureSettings _settings;
    private readonly TimeProvider _time;
    private readonly ILogger<CameraService> _logger;

    public CameraService(CollectorDbContext db, ICredentialStore credentials, IRtspClientFactory rtsp,
        IVapixProbe vapix, IOptions<CaptureSettings> settings, TimeProvider time, ILogger<CameraService> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _credentials = credentials ?? throw new ArgumentNullException(nameof(credentials));
        _rtsp = rtsp ?? throw new ArgumentNullException(nameof(rtsp));
        _vapix = vapix ?? throw new ArgumentNullException(nameof(vapix));
        _settings = settings?.Value ?? throw new ArgumentNullException(nameof(settings));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<Camera> CreateAsync(string name, string host, int rtspPort, int httpsPort, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        if (rtspPort is < 1 or > 65535 || httpsPort is < 1 or > 65535)
            throw new ArgumentException("Porta inválida.");
        if (Uri.CheckHostName(host.Trim()) == UriHostNameType.Unknown)
            throw new ArgumentException($"Host inválido: {host}.");
        if (await _db.Cameras.AnyAsync(x => x.Name == name, cancellationToken))
            throw new BusinessRuleException($"Já existe câmera com o nome {name}.");

        var camera = new Camera
        {
            Name = name.Trim(),
            Host = host.Trim(),
            RtspPort = rtspPort,
            HttpsPort = httpsPort,
            CreatedAtUtc = _time.GetUtcNow().UtcDateTime
        };
        _db.Cameras.Add(camera);
        await _db.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Câmera {CameraId} cadastrada: {Name} ({Host})", camera.Id, camera.Name, camera.Host);
        return camera;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Camera>> ListAsync(CancellationToken cancellationToken = default) =>
        await _db.Cameras.AsNoTracking().OrderBy(x => x.Name).ToListAsync(cancellationToken);

    /// <inheritdoc />
    public Task<Camera?> FindByNameAsync(string name, CancellationToken cancellationToken = default) =>
        _db.Cameras.AsNoTracking().SingleOrDefaultAsync(x => x.Name == name, cancellationToken);

    /// <inheritdoc />
    public Task<Camera?> GetAsync(int cameraId, CancellationToken cancellationToken = default) =>
        _db.Cameras.AsNoTracking().SingleOrDefaultAsync(x => x.Id == cameraId, cancellationToken);

    /// <inheritdoc />
    public async Task<CameraTestResult> TestRtspAsync(int cameraId, CancellationToken cancellationToken = default)
    {
        var camera = await _db.Cameras.AsNoTracking().SingleOrDefaultAsync(x => x.Id == cameraId, cancellationToken)
            ?? throw new KeyNotFoundException($"Câmera {cameraId} não encontrada.");
        var credential = await _credentials.GetAsync(cameraId, cancellationToken);
        var uri = RtspUriBuilder.Build(camera, new CaptureOptions());

        _logger.LogInformation("Testando RTSP da câmera {CameraId} em {Uri}", cameraId, uri);

        var client = _rtsp.Create(new RtspClientOptions
        {
            Uri = uri,
            UserName = credential?.UserName,
            Password = credential?.Password,
            ConnectTimeout = TimeSpan.FromSeconds(_settings.ConnectTimeoutSeconds),
            ResponseTimeout = TimeSpan.FromSeconds(_settings.ResponseTimeoutSeconds),
            AllowBasicAuthentication = _settings.AllowBasicAuthentication
        });

        try
        {
            var probe = await client.ProbeAsync(cancellationToken);
            var tracks = probe.Tracks.Select(t => $"{t.Media} {t.Encoding} ({t.Control})").ToList();
            var hasMetadata = probe.MetadataTrack is not null;
            return new CameraTestResult(uri.ToString(), TestStepStatus.Ok, TestStepStatus.Ok,
                hasMetadata ? TestStepStatus.Ok : TestStepStatus.Failed,
                hasMetadata ? "Rede, autenticação e track de metadados OK." : "Conectado, mas o SDP não contém track de metadados.",
                tracks);
        }
        catch (RtspException ex)
        {
            _logger.LogWarning("Teste RTSP da câmera {CameraId} falhou: {Kind} {Message}", cameraId, ex.Kind, ex.Message);
            return ex.Kind switch
            {
                RtspFailureKind.Network => new CameraTestResult(uri.ToString(), TestStepStatus.Failed, TestStepStatus.NotTested, TestStepStatus.NotTested, ex.Message, Array.Empty<string>()),
                RtspFailureKind.Authentication => new CameraTestResult(uri.ToString(), TestStepStatus.Ok, TestStepStatus.Failed, TestStepStatus.NotTested, ex.Message, Array.Empty<string>()),
                _ => new CameraTestResult(uri.ToString(), TestStepStatus.Ok, TestStepStatus.NotTested, TestStepStatus.Failed, ex.Message, Array.Empty<string>())
            };
        }
    }

    /// <inheritdoc />
    public async Task<HttpsTestResult> TestHttpsAsync(int cameraId, CancellationToken cancellationToken = default)
    {
        var camera = await _db.Cameras.AsNoTracking().SingleOrDefaultAsync(x => x.Id == cameraId, cancellationToken)
            ?? throw new KeyNotFoundException($"Câmera {cameraId} não encontrada.");
        var credential = await _credentials.GetAsync(cameraId, cancellationToken);
        return await _vapix.ProbeAsync(camera, credential?.UserName, credential?.Password, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<Camera> ConfigureTlsAsync(int cameraId, string? trustedCertificatePem, bool removeTrustedCertificate, bool ignoreCertificateValidation,
        CancellationToken cancellationToken = default)
    {
        var camera = await _db.Cameras.SingleOrDefaultAsync(x => x.Id == cameraId, cancellationToken)
            ?? throw new KeyNotFoundException($"Câmera {cameraId} não encontrada.");

        var pem = removeTrustedCertificate ? null : camera.TrustedCertificatePem;
        if (!string.IsNullOrWhiteSpace(trustedCertificatePem))
        {
            if (trustedCertificatePem.Contains("PRIVATE KEY", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("O PEM contém chave privada. Informe apenas o certificado público da câmera ou da autoridade.");
            var certificates = new X509Certificate2Collection();
            try
            {
                certificates.ImportFromPem(trustedCertificatePem);
            }
            catch (CryptographicException)
            {
                throw new ArgumentException("PEM inválido: não foi possível ler o certificado.");
            }
            if (certificates.Count == 0)
                throw new ArgumentException("PEM sem certificado (esperado bloco BEGIN CERTIFICATE).");
            pem = string.Concat(certificates.Select(c => c.ExportCertificatePem() + "\n"));
        }

        camera.TrustedCertificatePem = pem;
        camera.IgnoreCertificateValidation = ignoreCertificateValidation;
        await _db.SaveChangesAsync(cancellationToken);

        if (ignoreCertificateValidation)
            _logger.LogWarning("Câmera {CameraId}: validação do certificado HTTPS DESATIVADA por opção explícita", cameraId);
        _logger.LogInformation("Câmera {CameraId}: opções TLS atualizadas (certificado cadastrado: {Trusted}, ignorar validação: {Ignore})",
            cameraId, pem is not null, ignoreCertificateValidation);
        return camera;
    }
}
