using System.Globalization;
using Microsoft.EntityFrameworkCore;
using SPCStandard.Data;

namespace SPCStandard.Pages;

public class ProcessCapabilityModel(SpcDbContext db, TimeProvider time) : AppPageModel
{
    public record Tester(string Name, string TimeZoneId);
    public record Zone(string Id, string Iana, string Month);

    public List<Tester> Testers { get; private set; } = [];
    public List<string> ProductCandidates { get; private set; } = [];
    public List<string> NestCandidates { get; private set; } = [];
    public List<decimal> TemperatureCandidates { get; private set; } = [];
    public List<string> ParameterCandidates { get; private set; } = [];
    public List<string> UnitCandidates { get; private set; } = [];
    public List<Zone> Zones { get; } = [];
    public Zone DefaultZone { get; private set; } = null!;

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Testers = await db.Machines.AsNoTracking().OrderBy(x => x.Name)
            .Select(x => new Tester(x.Name, x.Site.TimeZoneId.Trim())).ToListAsync(cancellationToken);
        ProductCandidates = await db.Set<SPCStandard.Models.SpcStandardPartTest>().AsNoTracking()
            .Where(x => x.PartName != "").Select(x => x.PartName).Distinct().OrderBy(x => x)
            .ToListAsync(cancellationToken);
        NestCandidates = await db.Set<SPCStandard.Models.SpcStandardPartTest>().AsNoTracking()
            .Select(x => x.TestNestName ?? "").Where(x => x != "").Distinct().OrderBy(x => x)
            .ToListAsync(cancellationToken);
        TemperatureCandidates = await db.Set<SPCStandard.Models.SpcStandardPartTest>().AsNoTracking()
            .Select(x => x.Temperature).Distinct().OrderBy(x => x).ToListAsync(cancellationToken);
        ParameterCandidates = await db.Set<SPCStandard.Models.SpcTestResult>().AsNoTracking()
            .Where(x => x.ItemName != "").Select(x => x.ItemName).Distinct().OrderBy(x => x)
            .ToListAsync(cancellationToken);
        UnitCandidates = await db.Set<SPCStandard.Models.SpcTestResult>().AsNoTracking()
            .Where(x => x.Unit != "").Select(x => x.Unit).Distinct().OrderBy(x => x)
            .ToListAsync(cancellationToken);

        var configured = Testers.Select(x => x.TimeZoneId).Where(x => x != "").Distinct().ToArray();
        var now = time.GetUtcNow();
        foreach (var id in configured.Append("UTC").Concat(TimeZoneInfo.GetSystemTimeZones().Select(x => x.Id)).Distinct())
        {
            if (!TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone)) continue;
            var month = TimeZoneInfo.ConvertTime(now, zone).ToString("yyyy-MM", CultureInfo.InvariantCulture);
            Zones.Add(new Zone(id, TimeZoneInfo.TryConvertWindowsIdToIanaId(id, out var iana) ? iana : id, month));
        }
        DefaultZone = Zones.FirstOrDefault(x => configured.Length == 1 && x.Id == configured[0])
            ?? Zones.First(x => x.Id == "UTC");
    }
}
