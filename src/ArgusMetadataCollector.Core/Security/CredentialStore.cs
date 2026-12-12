using System.Text;
using Microsoft.EntityFrameworkCore;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

namespace RMTecnologia.ArgusMetadataCollector.Core.Security;

/// <inheritdoc />
public class CredentialStore : ICredentialStore
{
    private readonly CollectorDbContext _db;
    private readonly ISecretProtector _protector;
    private readonly TimeProvider _time;

    public CredentialStore(CollectorDbContext db, ISecretProtector protector, TimeProvider time)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _protector = protector ?? throw new ArgumentNullException(nameof(protector));
        _time = time ?? throw new ArgumentNullException(nameof(time));
    }

    /// <inheritdoc />
    public async Task SetAsync(int cameraId, string userName, string password, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userName);
        ArgumentNullException.ThrowIfNull(password);

        if (!await _db.Cameras.AnyAsync(x => x.Id == cameraId, cancellationToken))
            throw new KeyNotFoundException($"Câmera {cameraId} não encontrada.");

        var credential = await _db.CameraCredentials.SingleOrDefaultAsync(x => x.CameraId == cameraId, cancellationToken);
        if (credential is null)
        {
            credential = new CameraCredential { CameraId = cameraId };
            _db.CameraCredentials.Add(credential);
        }

        credential.UserName = userName;
        credential.ProtectedSecret = _protector.Protect(Encoding.UTF8.GetBytes(password));
        credential.UpdatedAtUtc = _time.GetUtcNow().UtcDateTime;
        await _db.SaveChangesAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<CameraCredentialValue?> GetAsync(int cameraId, CancellationToken cancellationToken = default)
    {
        var credential = await _db.CameraCredentials.AsNoTracking().SingleOrDefaultAsync(x => x.CameraId == cameraId, cancellationToken);
        return credential is null
            ? null
            : new CameraCredentialValue(credential.UserName, Encoding.UTF8.GetString(_protector.Unprotect(credential.ProtectedSecret)));
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<int, string>> ListUserNamesAsync(CancellationToken cancellationToken = default) =>
        await _db.CameraCredentials.AsNoTracking().ToDictionaryAsync(x => x.CameraId, x => x.UserName, cancellationToken);
}
