using System.Globalization;
using Microsoft.EntityFrameworkCore;
using SPCStandard.Data;

namespace SPCStandard.Pages;

public class ProductDayChartModel(SpcDbContext db, TimeProvider time) : AppPageModel
{
    public record Tester(string Name, string TimeZoneId);
    public record Zone(string Id, string Iana, string Today);

    public List<Tester> Testers { get; private set; } = [];
    // Product choices are historical snapshots from the chart's read scope.
    // They intentionally do not come from the mutable current asset table or
    // from the first page of chart points.
    public List<string> ProductCandidates { get; private set; } = [];
    public List<Zone> Zones { get; } = [];
    public Zone DefaultZone { get; private set; } = null!;

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        // Include inactive machines. Product and nest choices come from the returned historical snapshots.
        Testers = await db.Machines.AsNoTracking().OrderBy(m => m.Name)
            .Select(m => new Tester(m.Name, m.Site.TimeZoneId.Trim())).ToListAsync(cancellationToken);

        ProductCandidates = await db.Set<SPCStandard.Models.SpcStandardPartTest>().AsNoTracking()
            .Where(x => x.PartName != "")
            .Select(x => x.PartName)
            .Distinct()
            .OrderBy(x => x)
            .ToListAsync(cancellationToken);

        // An all-machine query also needs one explicit day boundary. Prefer the common site zone.
        var configured = Testers.Select(t => t.TimeZoneId).Distinct().ToArray();
        var now = time.GetUtcNow();
        foreach (var id in configured.Append("UTC").Concat(TimeZoneInfo.GetSystemTimeZones().Select(z => z.Id)).Distinct())
        {
            if (!TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone)) continue;
            var today = TimeZoneInfo.ConvertTime(now, zone).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            Zones.Add(new Zone(id, TimeZoneInfo.TryConvertWindowsIdToIanaId(id, out var iana) ? iana : id, today));
        }
        DefaultZone = Zones.FirstOrDefault(z => configured.Length == 1 && z.Id == configured[0]) ?? Zones.First(z => z.Id == "UTC");
    }
}
