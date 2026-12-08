using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace SPCStandard.Data;

public static class DatabaseMaintenance
{
    public static async Task BackupAsync(SpcDbContext db, string destination)
    {
        if (string.IsNullOrWhiteSpace(destination)) throw new InvalidOperationException("请通过Maintenance:BackupPath指定新的备份文件路径。");
        if (!(await db.Database.GetAppliedMigrationsAsync()).Any()) throw new InvalidOperationException("源数据库尚未初始化，拒绝创建空备份。");
        var fullPath = Path.GetFullPath(destination);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        using (new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
        try
        {
            await db.Database.OpenConnectionAsync();
            var source = (SqliteConnection)db.Database.GetDbConnection();
            await using var target = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = fullPath, Pooling = false }.ToString());
            await target.OpenAsync();
            source.BackupDatabase(target);
            await using var check = target.CreateCommand(); check.CommandText = "PRAGMA integrity_check;";
            if (!string.Equals(await check.ExecuteScalarAsync() as string, "ok", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("备份完整性校验失败。");
        }
        catch
        {
            File.Delete(fullPath);
            throw;
        }
    }
}
