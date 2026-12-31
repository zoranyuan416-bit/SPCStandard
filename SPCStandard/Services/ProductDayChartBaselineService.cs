using Microsoft.EntityFrameworkCore;
using SPCStandard.Data;
using SPCStandard.Models;

namespace SPCStandard.Services;

/// <summary>
/// Append-only maintenance seam for frozen product-day baselines.  It keeps
/// configuration changes versioned and rejects overlapping effective ranges
/// for the same matching key before they reach the query provider.
/// </summary>
public sealed class ProductDayChartBaselineService(SpcDbContext db, TimeProvider clock)
{
    public async Task<ProductDayChartBaseline> AddAsync(
        ProductDayChartBaseline baseline,
        string actor,
        CancellationToken ct = default)
    {
        Validate(baseline);
        baseline.ProductName = baseline.ProductName.Trim();
        baseline.TesterName = baseline.TesterName.Trim();
        baseline.SiteName = baseline.SiteName.Trim();
        baseline.TestNest = baseline.TestNest.Trim();
        baseline.Parameter = baseline.Parameter.Trim();
        baseline.Unit = baseline.Unit.Trim();
        var from = DateTime.SpecifyKind(baseline.EffectiveFromUtc, DateTimeKind.Utc);
        var to = baseline.EffectiveToUtc is null
            ? (DateTime?)null
            : DateTime.SpecifyKind(baseline.EffectiveToUtc.Value, DateTimeKind.Utc);
        var key = db.ProductDayChartBaselines.Where(x =>
            x.ProductName == baseline.ProductName && x.TesterName == baseline.TesterName
            && x.SiteName == baseline.SiteName && x.TestNest == baseline.TestNest
            && x.Temperature == baseline.Temperature && x.Parameter == baseline.Parameter
            && x.Unit == baseline.Unit);
        var overlaps = await key.AnyAsync(x => x.EffectiveFromUtc < (to ?? DateTime.MaxValue)
            && (x.EffectiveToUtc == null || x.EffectiveToUtc > from), ct);
        if (overlaps)
            throw new BusinessException("同一控制图匹配键的生效范围重叠，不能保存基线。", 409);

        baseline.EffectiveFromUtc = from;
        baseline.EffectiveToUtc = to;
        baseline.Version = baseline.Version.Trim();
        baseline.Source = baseline.Source.Trim();
        baseline.CreatedBy = actor?.Trim() ?? "";
        baseline.CreatedAtUtc = DateTime.SpecifyKind(clock.GetUtcNow().UtcDateTime, DateTimeKind.Utc);
        db.ProductDayChartBaselines.Add(baseline);
        await db.SaveChangesAsync(ct);
        return baseline;
    }

    private static void Validate(ProductDayChartBaseline baseline)
    {
        if (string.IsNullOrWhiteSpace(baseline.ProductName) || string.IsNullOrWhiteSpace(baseline.TesterName)
            || string.IsNullOrWhiteSpace(baseline.SiteName) || string.IsNullOrWhiteSpace(baseline.TestNest)
            || string.IsNullOrWhiteSpace(baseline.Parameter) || string.IsNullOrWhiteSpace(baseline.Unit))
            throw new BusinessException("控制图基线的产品、Tester、站点、载台、参数和单位均必须提供。", 400);
        if (baseline.Sigma <= 0 || baseline.MinimumSamples <= 0)
            throw new BusinessException("控制图基线 sigma 和最小样本数必须为正数。", 400);
        if (string.IsNullOrWhiteSpace(baseline.Version) || string.IsNullOrWhiteSpace(baseline.Source))
            throw new BusinessException("控制图基线必须有版本和来源。", 400);
        if (baseline.EffectiveFromUtc == default
            || (baseline.EffectiveToUtc.HasValue && baseline.EffectiveToUtc <= baseline.EffectiveFromUtc))
            throw new BusinessException("控制图基线生效结束时间必须晚于开始时间。", 400);
    }
}
