using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace SPCStandard.Data;

public class DesignTimeFactory : IDesignTimeDbContextFactory<SpcDbContext>
{
    public SpcDbContext CreateDbContext(string[] args) => new(new DbContextOptionsBuilder<SpcDbContext>()
        .UseSqlite("Data Source=App_Data/spc.db;Foreign Keys=True;Default Timeout=30").Options);
}
