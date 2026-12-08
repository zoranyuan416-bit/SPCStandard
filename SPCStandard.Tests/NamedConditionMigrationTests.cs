using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SPCStandard.Data;

namespace SPCStandard.Tests;

public class NamedConditionMigrationTests
{
    [Fact] public async Task MultipleTemperaturesAndPreciseNamesSurviveUpgrade()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True"); await connection.OpenAsync();
        await using var db = new SpcDbContext(new DbContextOptionsBuilder<SpcDbContext>().UseSqlite(connection).Options);
        await db.GetService<IMigrator>().MigrateAsync("20260927105849_TemperatureRules");
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO Customers(Id,Code,Name) VALUES(1,'C','客户');
            INSERT INTO Sites(Id,CustomerId,Code,Name) VALUES(1,1,'S','现场');
            INSERT INTO Machines(Id,SiteId,Code,Name,LineName,IsActive,RequiredTemperatures) VALUES(1,1,'M','机台','',1,'25,50,25.123456789012345678');
            INSERT INTO Batches(Id,Code,Name) VALUES(1,'B','批次');
            INSERT INTO Parts(Id,BatchId,Code,Name,Model,SerialNumber,Status) VALUES(1,1,'P','件','','',0);
            INSERT INTO TestItems(Id,Code,Name,Unit,IsActive) VALUES(1,'I','电流','mA',1);
            INSERT INTO RuleItems(Id,StandardPartId,TestItemId,Temperature,Lower,Upper) VALUES
                (1,1,1,'25.0','1.0','2.0'),(2,1,1,'50.0','3.0','4.0'),(3,1,1,'25.123456789012345678','5.0','6.0');
            INSERT INTO TemperatureStatuses(MachineId,Temperature,Status,ReceiptOrder,ReceivedAt,ValidityMinutes,QualifiedOrder,QualifiedExpireAt) VALUES
                (1,'25.0',1,1,'2026-01-01 08:00:00',60,1,'2026-01-01 09:00:00'),
                (1,'50.0',2,2,'2026-01-01 08:10:00',60,0,NULL);
            """;
        await command.ExecuteNonQueryAsync(); await db.Database.MigrateAsync();
        var temperatures = new[] { 25m, 25.123456789012345678m, 50m };
        Assert.Equal(temperatures, (await db.MachineTemperatures.Select(x => x.Temperature).ToArrayAsync()).Order());
        Assert.Equal(temperatures, (await db.RuleItems.Select(x => x.Temperature).ToArrayAsync()).Order());
        Assert.Equal(3, await db.MachineTemperatures.CountAsync(x => x.IsEnabled));
        Assert.Equal(0, await db.TemperatureStatuses.CountAsync());
        Assert.Equal(12, await db.TestNestTemperatures.CountAsync());
        command.CommandText = "PRAGMA foreign_key_check;";
        await using var reader = await command.ExecuteReaderAsync(); Assert.False(await reader.ReadAsync());
    }
}
