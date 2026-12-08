using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SPCStandard.Data;

namespace SPCStandard.Tests;

public class NumericTemperatureMigrationTests
{
    [Fact] public async Task UpgradeRemovesNamesAndPreservesNumericSwitches()
    {
        await using var connection=new SqliteConnection("Data Source=:memory:;Foreign Keys=True"); await connection.OpenAsync();
        await using var db=new SpcDbContext(new DbContextOptionsBuilder<SpcDbContext>().UseSqlite(connection).Options);
        await db.GetService<IMigrator>().MigrateAsync("20260927112258_NamedConditions");
        await using var command=connection.CreateCommand();
        command.CommandText="""
            INSERT INTO Customers(Id,Code,Name) VALUES(1,'C','客户');
            INSERT INTO Sites(Id,CustomerId,Code,Name) VALUES(1,1,'S','现场');
            INSERT INTO Machines(Id,SiteId,Code,Name,LineName,IsActive,RequiredTemperatures,ConditionsConfigured) VALUES(1,1,'M','机台','',1,'25,50,70',1);
            INSERT INTO TestConditions(Name) VALUES('25'),('50'),('70'),('PreBITest-50C');
            INSERT INTO MachineConditions(MachineId,ConditionName,IsEnabled) VALUES(1,'25',0),(1,'50',1),(1,'70',1),(1,'PreBITest-50C',1);
            INSERT INTO Batches(Id,Code,Name) VALUES(1,'B','批次');
            INSERT INTO Parts(Id,BatchId,Code,Name,Model,SerialNumber,Status) VALUES(1,1,'P','件','','',0);
            INSERT INTO TestItems(Id,Code,Name,Unit,IsActive) VALUES(1,'I','电流','mA',1);
            INSERT INTO RuleItems(Id,StandardPartId,TestItemId,Temperature,ConditionName,Lower,Upper) VALUES
                (1,1,1,'25.0','25','1.0','2.0'),(2,1,1,'25.0','PreBITest-50C','3.0','4.0');
            """;
        await command.ExecuteNonQueryAsync(); await db.Database.MigrateAsync();
        var rows=await db.MachineTemperatures.ToListAsync();
        Assert.Equal(3,rows.Count); Assert.False(rows.Single(x=>x.Temperature==25).IsEnabled); Assert.True(rows.Single(x=>x.Temperature==50).IsEnabled);
        Assert.Single(await db.RuleItems.ToListAsync());
        command.CommandText="SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name IN ('TestConditions','MachineConditions');";
        Assert.Equal(0L,await command.ExecuteScalarAsync());
        command.CommandText="PRAGMA foreign_key_check;"; await using var reader=await command.ExecuteReaderAsync(); Assert.False(await reader.ReadAsync());
    }
}
