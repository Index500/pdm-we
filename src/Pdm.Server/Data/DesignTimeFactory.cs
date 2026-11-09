using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Pdm.Server.Data;

/// <summary>Nur fuer "dotnet ef migrations": erzeugt den Kontext fuer PostgreSQL ohne laufende Datenbank.</summary>
public sealed class DesignTimeFactory : IDesignTimeDbContextFactory<PdmDbContext>
{
    public PdmDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<PdmDbContext>()
            .UseNpgsql("Host=localhost;Database=pdm_we;Username=pdm_app")
            .Options;
        return new PdmDbContext(options);
    }
}
