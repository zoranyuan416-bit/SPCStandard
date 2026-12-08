using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using SPCStandard.Data;
using SPCStandard.Models;

namespace SPCStandard.Tests;

public class DirectRuleSchemaTests
{
    [Fact] public async Task FreshSchemaHasDirectRulesAndNoBusinessVersionStructures()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True"); await connection.OpenAsync();
        await using var db = new SpcDbContext(new DbContextOptionsBuilder<SpcDbContext>().UseSqlite(connection).Options);
        await db.Database.MigrateAsync();
        Assert.Contains(await db.Database.GetAppliedMigrationsAsync(), id => id.EndsWith("_TemperaturePassWindow"));
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.False(db.Database.HasPendingModelChanges());
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='Rules';";
        Assert.Equal(0L, await command.ExecuteScalarAsync());
        command.CommandText = "SELECT COUNT(*) FROM pragma_table_info('RuleItems') WHERE name='StandardPartId';";
        Assert.Equal(1L, await command.ExecuteScalarAsync());
        command.CommandText = "SELECT COUNT(*) FROM pragma_table_info('SpcStandardPartTest') WHERE name='RuleVersionId';";
        Assert.Equal(0L, await command.ExecuteScalarAsync());
        Assert.False(await DbInitializer.IsInitializedAsync(db));
    }
    [Fact] public async Task NamesRemainUniqueInNewSchema()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:"); await connection.OpenAsync();
        await using var db = new SpcDbContext(new DbContextOptionsBuilder<SpcDbContext>().UseSqlite(connection).Options);
        await db.Database.MigrateAsync();
        db.Customers.AddRange(new Customer { Code = "A", Name = "同名" }, new Customer { Code = "B", Name = "同名" });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Empty(await db.Customers.AsNoTracking().ToListAsync());
    }
}
