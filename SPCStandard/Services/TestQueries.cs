using Microsoft.EntityFrameworkCore;
using SPCStandard.Data;
using SPCStandard.Models;

namespace SPCStandard.Services;

public static class TestQueries
{
    public static IQueryable<SpcTest> Filter(SpcDbContext db, string? machine, string? part, string? result, DateTimeOffset? from, DateTimeOffset? to)
    {
        var query = db.Tests.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(machine)) { var name = AssetService.Name(machine); query = query.Where(x => x.MachineName == name || x.Machine.Name == name); }
        if (!string.IsNullOrWhiteSpace(part)) { var name = AssetService.Name(part); query = query.Where(x => x.Parts.Any(p => p.PartName == name || p.StandardPart.Name == name)); }
        if (!string.IsNullOrWhiteSpace(result))
        {
            if (!Enum.TryParse<SpcStatus>(result, true, out var status) || status is not (SpcStatus.Pass or SpcStatus.Fail)) throw new BusinessException("历史结果筛选只能为Pass或Fail。");
            query = query.Where(x => x.Result == status);
        }
        if (from.HasValue) { var start = from.Value.UtcDateTime; query = query.Where(x => x.ReceivedAt >= start); }
        if (to.HasValue) { var end = to.Value.UtcDateTime; query = query.Where(x => x.ReceivedAt <= end); }
        return query;
    }
}
