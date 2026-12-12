using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace RMTecnologia.ArgusMetadataCollector.Core.Data;

/// <summary>Usado apenas pelo dotnet-ef para gerar migrações.</summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<CollectorDbContext>
{
    public CollectorDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<CollectorDbContext>().UseSqlite("Data Source=design.db").Options);
}
