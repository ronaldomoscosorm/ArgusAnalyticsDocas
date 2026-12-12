using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Parsing;
using RMTecnologia.ArgusMetadataCollector.Core.Security;
using RMTecnologia.ArgusMetadataCollector.Core.Vapix;

namespace RMTecnologia.ArgusMetadataCollector.Core.Events;

/// <inheritdoc />
public class EventDiscoveryService : IEventDiscoveryService
{
    private const string ServicesPath = "/vapix/services";
    private const string Action = "http://www.axis.com/vapix/ws/event1/GetEventInstances";
    private const int MaxResponseBytes = 16 * 1024 * 1024;

    private const string RequestBody =
        "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\">" +
        "<s:Body xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\">" +
        "<GetEventInstances xmlns=\"http://www.axis.com/vapix/ws/event1\"/>" +
        "</s:Body></s:Envelope>";

    private readonly CollectorDbContext _db;
    private readonly ICredentialStore _credentials;
    private readonly CaptureSettings _settings;
    private readonly TimeProvider _time;
    private readonly ILogger<EventDiscoveryService> _logger;

    public EventDiscoveryService(CollectorDbContext db, ICredentialStore credentials, IOptions<CaptureSettings> settings,
        TimeProvider time, ILogger<EventDiscoveryService> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _credentials = credentials ?? throw new ArgumentNullException(nameof(credentials));
        _settings = settings?.Value ?? throw new ArgumentNullException(nameof(settings));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<EventDiscoveryResult> DiscoverAsync(int cameraId, CancellationToken cancellationToken = default)
    {
        var camera = await _db.Cameras.AsNoTracking().SingleOrDefaultAsync(x => x.Id == cameraId, cancellationToken)
            ?? throw new KeyNotFoundException($"Câmera {cameraId} não encontrada.");
        var credential = await _credentials.GetAsync(cameraId, cancellationToken);
        if (credential is null)
            return Fail(DiscoveryOutcome.AuthenticationFailure, "Cadastre a credencial da câmera: GetEventInstances exige autenticação.", null);

        var validator = new CertificateValidator(camera);
        using var http = VapixConnection.CreateClient(camera, credential.UserName, credential.Password, _settings, validator);
        _logger.LogInformation("Descoberta de eventos da câmera {CameraId} em {Url}{Path}", cameraId, http.BaseAddress, ServicesPath);

        byte[] body;
        try
        {
            using var content = new StringContent(RequestBody, Encoding.UTF8);
            content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse($"application/soap+xml; charset=utf-8; action=\"{Action}\"");
            using var response = await http.PostAsync(ServicesPath, content, cancellationToken);

            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return Fail(DiscoveryOutcome.AuthenticationFailure, response.StatusCode == HttpStatusCode.Forbidden
                    ? "Credencial sem permissão para a API de eventos (403)."
                    : VapixConnection.AuthFailureMessage(response, "GetEventInstances", validator, _settings), validator.Presented);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return Fail(DiscoveryOutcome.ApiNotSupported, "API não suportada: /vapix/services não existe nesta câmera/firmware.", validator.Presented);
            if (response.Content.Headers.ContentLength > MaxResponseBytes)
                return Fail(DiscoveryOutcome.InvalidResponse, "Resposta maior que o limite de 16 MB.", validator.Presented);

            body = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            if (body.Length > MaxResponseBytes)
                return Fail(DiscoveryOutcome.InvalidResponse, "Resposta maior que o limite de 16 MB.", validator.Presented);
            if (!response.IsSuccessStatusCode && body.Length == 0)
                return Fail(DiscoveryOutcome.ApiNotSupported, $"Resposta inesperada da API de eventos: HTTP {(int)response.StatusCode}.", validator.Presented);
        }
        catch (HttpRequestException ex) when (validator.Rejected || VapixConnection.FindInner<AuthenticationException>(ex) is not null)
        {
            var reason = validator.Rejected
                ? "Certificado rejeitado: " + string.Join("; ", validator.Presented?.ValidationErrors ?? Array.Empty<string>())
                : "Falha no handshake TLS: " + VapixConnection.FindInner<AuthenticationException>(ex)!.Message;
            return Fail(DiscoveryOutcome.CertificateRejected, reason, validator.Presented);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            var reason = ex is TaskCanceledException
                ? $"Tempo esgotado ao consultar {camera.Host}:{camera.HttpsPort}."
                : $"Falha de rede em {camera.Host}:{camera.HttpsPort}: {VapixConnection.FindInner<SocketException>(ex)?.Message ?? ex.Message}";
            return Fail(DiscoveryOutcome.NetworkFailure, reason, validator.Presented);
        }

        IReadOnlyList<EventDeclaration> declarations;
        try
        {
            declarations = EventDeclarationParser.Parse(body);
        }
        catch (MetadataParseException ex)
        {
            var outcome = ex.Message.Contains("SOAP Fault") ? DiscoveryOutcome.ApiNotSupported : DiscoveryOutcome.InvalidResponse;
            return Fail(outcome, ex.Message, validator.Presented);
        }

        var now = _time.GetUtcNow().UtcDateTime;
        var sha = Convert.ToHexString(SHA256.HashData(body)).ToLowerInvariant();
        var latest = await _db.EventDeclarationSnapshots
            .Where(x => x.CameraId == cameraId)
            .OrderByDescending(x => x.Id)
            .FirstOrDefaultAsync(cancellationToken);

        var isNew = latest is null || latest.Sha256 != sha;
        if (isNew)
        {
            latest = new EventDeclarationSnapshot
            {
                CameraId = cameraId,
                DiscoveredAtUtc = now,
                LastConfirmedAtUtc = now,
                Sha256 = sha,
                TopicCount = declarations.Count,
                RawResponse = body
            };
            _db.EventDeclarationSnapshots.Add(latest);
        }
        else
        {
            latest!.LastConfirmedAtUtc = now;
        }
        await _db.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Descoberta de eventos da câmera {CameraId}: {Count} tópico(s) declarado(s), {Version}",
            cameraId, declarations.Count, isNew ? "nova versão" : "sem mudança");
        var message = $"{declarations.Count} tópico(s) declarado(s) pela câmera" + (isNew ? " (nova versão gravada)." : " (sem mudança desde a última consulta).");
        if (validator.Status == Services.TestStepStatus.Ignored)
            message += " Validação do certificado IGNORADA para esta câmera.";
        return new EventDiscoveryResult(DiscoveryOutcome.Ok, message, isNew, ToSet(latest, declarations), validator.Presented);

        EventDiscoveryResult Fail(DiscoveryOutcome outcome, string reason, PresentedCertificate? cert)
        {
            _logger.LogWarning("Descoberta de eventos da câmera {CameraId} falhou: {Outcome} {Reason}", cameraId, outcome, reason);
            return new EventDiscoveryResult(outcome, reason, false, null, cert);
        }
    }

    /// <inheritdoc />
    public async Task<EventDeclarationSet?> GetLatestAsync(int cameraId, CancellationToken cancellationToken = default)
    {
        var latest = await _db.EventDeclarationSnapshots.AsNoTracking()
            .Where(x => x.CameraId == cameraId)
            .OrderByDescending(x => x.Id)
            .FirstOrDefaultAsync(cancellationToken);
        return latest is null ? null : ToSet(latest, EventDeclarationParser.Parse(latest.RawResponse));
    }

    /// <inheritdoc />
    public Task<EventDeclarationSnapshot?> GetSnapshotAsync(int snapshotId, CancellationToken cancellationToken = default) =>
        _db.EventDeclarationSnapshots.AsNoTracking().SingleOrDefaultAsync(x => x.Id == snapshotId, cancellationToken);

    /// <inheritdoc />
    public async Task<TopicFilterCheck> CheckFiltersAsync(int cameraId, IReadOnlyList<string> filters, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filters);
        if (!await _db.Cameras.AnyAsync(x => x.Id == cameraId, cancellationToken))
            throw new KeyNotFoundException($"Câmera {cameraId} não encontrada.");

        var latest = await GetLatestAsync(cameraId, cancellationToken);
        var results = filters.Select(input =>
        {
            string normalized;
            try
            {
                normalized = EventTopicFilter.Normalize(input);
            }
            catch (ArgumentException ex)
            {
                return new TopicFilterResult(input, null, ex.Message, Array.Empty<string>());
            }
            var matched = latest?.Declarations.Where(d => EventTopicFilter.Matches(normalized, d.Topic)).Select(d => d.Topic).ToList()
                ?? new List<string>();
            return new TopicFilterResult(input, normalized, null, matched);
        }).ToList();

        return new TopicFilterCheck(latest?.SnapshotId, latest?.DiscoveredAtUtc, results);
    }

    private static EventDeclarationSet ToSet(EventDeclarationSnapshot s, IReadOnlyList<EventDeclaration> declarations) =>
        new(s.Id, s.CameraId, s.DiscoveredAtUtc, s.LastConfirmedAtUtc, s.Sha256, declarations);
}
