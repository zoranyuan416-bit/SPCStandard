using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Security.Cryptography;
using System.Text.Json;
using SPCStandard.Data;
using SPCStandard.Services;

namespace SPCStandard.Tests;

public class TemperatureMigrationTests
{
    [Fact] public async Task UpgradePreservesAssetsRulesHistoryAndOriginalExpiryAt25Degrees()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        await using var db = new SpcDbContext(new DbContextOptionsBuilder<SpcDbContext>().UseSqlite(connection).Options);
        await db.GetService<IMigrator>().MigrateAsync("20260927101300_DirectRulesSchema");
        await using var command = connection.CreateCommand();
        var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            MachineName = "机台", RequestId = "request",
            StandardParts = new[] { new { PartName = "标准件", Results = new[] { new ItemInput("电流", 1.5m) }, Temperature = 25m, TestNest = "LeftA" } }, TestedAt = (DateTimeOffset?)null
        })));
        command.Parameters.AddWithValue("$hash", hash);
        command.CommandText = """
            INSERT INTO Customers(Id,Code,Name) VALUES(1,'C','客户');
            INSERT INTO Sites(Id,CustomerId,Code,Name) VALUES(1,1,'S','现场');
            INSERT INTO Machines(Id,SiteId,Code,Name,LineName,IsActive) VALUES(1,1,'M','机台','',1);
            INSERT INTO Batches(Id,Code,Name) VALUES(1,'B','批次');
            INSERT INTO Parts(Id,BatchId,Code,Name,Model,SerialNumber,Status) VALUES(1,1,'P','标准件','','',0);
            INSERT INTO TestItems(Id,Code,Name,Unit,IsActive) VALUES(1,'I','电流','mA',1);
            INSERT INTO RuleItems(Id,StandardPartId,TestItemId,Lower,Upper) VALUES(1,1,1,'1.0','2.0');
            INSERT INTO Settings(Id,ValidityMinutes) VALUES(1,60);
            INSERT INTO Tests(Id,TestNo,MachineId,MachineCode,MachineName,Actor,RequestId,PayloadHash,Source,ReceiptOrder,ReceivedAt,ValidityMinutes,ExpireAt,Result)
                VALUES(1,'test',1,'M','机台','user','request',$hash,'JSON',1,'2026-01-01 08:00:00',60,'2026-01-01 09:00:00',1);
            INSERT INTO SpcStandardPartTest(Id,SpcTestId,StandardPartId,PartCode,PartName,Result) VALUES(1,1,1,'P','标准件',1);
            INSERT INTO MachineStatuses(MachineId,Status,LastTestId,ReceiptOrder,PassedAt,ExpireAt,Revision)
                VALUES(1,1,1,1,'2026-01-01 08:00:00','2026-01-01 09:00:00','00000000-0000-0000-0000-000000000001');
            """;
        await command.ExecuteNonQueryAsync();
        await db.Database.MigrateAsync();
        Assert.Equal("25", (await db.Machines.SingleAsync()).RequiredTemperatures);
        Assert.Equal(25, (await db.MachineTemperatures.SingleAsync()).Temperature);
        Assert.True((await db.MachineTemperatures.SingleAsync()).IsEnabled);
        Assert.True((await db.Machines.SingleAsync()).TemperaturesConfigured);
        Assert.Equal(25, (await db.RuleItems.SingleAsync()).Temperature);
        var test = await db.Tests.Include(x => x.Parts).SingleAsync();
        Assert.Equal(hash, test.PayloadHash); Assert.Equal(25, test.Parts.Single().Temperature);
        Assert.Empty(await db.TemperatureStatuses.ToListAsync());
        Assert.Null(test.Parts.Single().TestNestId);
        Assert.Equal(4, await db.TestNests.CountAsync());
        Assert.Equal(4, await db.TestNestTemperatures.CountAsync());
        Assert.Equal(SPCStandard.Models.SpcStatus.NotTested, (await new MachineSpcService(db, new TestClock()).GetAsync()).Single().Status);
        Assert.Equal(new DateTime(2026,1,1,9,0,0), test.ExpireAt);
        var clock = new TestClock();
        var service = new SpcTestService(db, new WriteCoordinator(), new SpcEvaluationService(), new AuditService(db, clock), clock);
        var input = new TestInput("机台", "request", [new("标准件", [new("电流", 1.5m)], 25, "LeftA")]);
        var replay = await service.SubmitAsync(input, "user", [1], "test.json", "JSON");
        Assert.Equal(test.Id, replay.Id);
        await service.SubmitAsync(input with { RequestId = "new", StandardParts = [input.StandardParts[0] with { TestNest = "LeftA" }] }, "user", [1], "test.json", "JSON");
        Assert.Single(await db.TemperatureStatuses.ToListAsync());
        command.CommandText = "PRAGMA foreign_key_check;";
        await using var reader = await command.ExecuteReaderAsync(); Assert.False(await reader.ReadAsync());
    }
}
