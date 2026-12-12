using Microsoft.EntityFrameworkCore;

namespace RMTecnologia.ArgusMetadataCollector.Core.Data;

/// <summary>Inicialização do banco: migrações e modo WAL.</summary>
public static class CollectorDatabase
{
    /// <summary>Aplica migrações pendentes e ativa journal_mode=WAL (persistente no arquivo).</summary>
    public static async Task InitializeAsync(CollectorDbContext db, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        await db.Database.MigrateAsync(cancellationToken);
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", cancellationToken);
    }
}
