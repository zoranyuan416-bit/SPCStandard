using System.Globalization;
using SPCStandard.Models;

namespace SPCStandard.Services;

// 温度和整机状态规则：负责温度格式校验，以及把多个载台温度状态汇总为机台状态。
public static class TemperatureRules
{
    public static decimal Validate(decimal value)
    {
        if (value < -273.15m || value > 10000m) throw new BusinessException("温度须为-273.15到10000℃。必测温度按设定值精确匹配。");
        return decimal.Parse(value.ToString("G29", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture);
    }
    public static decimal[] Parse(string? value)
    {
        var tokens = (value ?? "").Split([',', '，', ';', '；'], StringSplitOptions.TrimEntries);
        if (tokens.Length is < 1 or > 100 || tokens.Any(string.IsNullOrWhiteSpace)) throw new BusinessException("请填写1到100个必测温度，以逗号分隔，例如25,50,70。");
        var values = tokens.Select(token => decimal.TryParse(token, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number)
            ? Validate(number) : throw new BusinessException("温度请填写摄氏数值，例如25,50,70，不需要单位。")).ToArray();
        if (values.Distinct().Count() != values.Length) throw new BusinessException("必测温度不能重复。");
        return values.Order().ToArray();
    }
    public static string Format(IEnumerable<decimal> values) => string.Join(",", values.Order().Select(x => x.ToString("0.############################", CultureInfo.InvariantCulture)));
    public static decimal[] Required(Machine machine) => machine.TemperaturesConfigured
        ? machine.Temperatures.Where(x => x.IsEnabled).Select(x => x.Temperature).ToArray()
        : Parse(machine.RequiredTemperatures);
    public static (int TestNestId, decimal Temperature)[] RequiredPairs(Machine machine) => machine.TestNests
        .Where(x => x.IsEnabled).SelectMany(n => n.Temperatures.Where(t => t.IsEnabled).Select(t => (n.Id, t.Temperature))).ToArray();
    public static decimal[] ValidateMany(IEnumerable<decimal> values)
    {
        var result = values.Select(Validate).ToArray();
        if (result.Length > 100 || result.Distinct().Count() != result.Length) throw new BusinessException("最多100个温度，温度不能重复。");
        return result.Order().ToArray();
    }

    private static DateTime? QualificationUntil(MachineTemperatureStatus row) =>
        row.CandidateExpireAt > row.QualifiedExpireAt ? row.CandidateExpireAt : row.QualifiedExpireAt ?? row.CandidateExpireAt;

    public static DateTime? WindowUntil(MachineTemperatureStatus? row, int windowMinutes) => row?.LastPassAt?.AddMinutes(windowMinutes);

    public static SpcStatus WindowStatus(MachineTemperatureStatus? row, DateTime now, int windowMinutes)
    {
        if (row is null) return SpcStatus.NotTested;
        if (WindowUntil(row, windowMinutes) > now) return SpcStatus.Pass;
        if (row.Status == SpcStatus.Fail && (row.LastPassAt is null || row.EffectiveAt.AddMinutes(windowMinutes) > now)) return SpcStatus.Fail;
        return SpcStatus.Expired;
    }

    public static SpcStatus OverallStatus(IReadOnlyCollection<SpcStatus> combinations, DateTime? expiry, DateTime now)
    {
        if (combinations.Count == 0) return SpcStatus.Exempt;
        if (combinations.Contains(SpcStatus.Fail)) return SpcStatus.Fail;
        if (combinations.Contains(SpcStatus.NotTested)) return SpcStatus.NotTested;
        return combinations.All(x => x == SpcStatus.Pass) && expiry > now ? SpcStatus.Pass : SpcStatus.Expired;
    }

    // 整机重算规则：全部启用载台温度都具备未过期 Pass，机台才 Pass；任一 Fail 立即使机台 Fail。
    public static void Recalculate(MachineSpcStatus state, IReadOnlyCollection<(int TestNestId, decimal Temperature)> required, IReadOnlyCollection<MachineTemperatureStatus> rows, DateTime now, bool isSubmission, int windowMinutes, bool hasNewPass = false)
    {
        var selected = required.Select(t => rows.SingleOrDefault(x => x.TestNestId == t.TestNestId && x.Temperature == t.Temperature)).ToArray();
        state.Revision = Guid.NewGuid();
        if (required.Count == 0) { state.Status = SpcStatus.Exempt; state.ExpireAt = null; state.PassedAt = null; return; }
        var combinations = selected.Select(x => WindowStatus(x, now, windowMinutes)).ToArray();
        state.Status = OverallStatus(combinations, state.ExpireAt, now);
        // A window can lapse before the machine qualification does. Keep its deadline and renewal calculation separate.
        if (selected.Any(x => x?.LastPassAt is null || (x.Status == SpcStatus.Fail && WindowStatus(x, now, windowMinutes) != SpcStatus.Pass))) return;
        var all = selected.Select(x => x!).ToArray();
        var latest = all.OrderByDescending(x => x.LastPassAt).ThenByDescending(x => x.LastPassOrder).First();
        // XML使用实际测试时间；其他上传使用完整接收时间，解析耗时不能延长有效期。
        if (hasNewPass && all.All(x => x.LastPassOrder > x.QualifiedOrder && x.CandidateExpireAt > latest.LastPassAt))
        {
            state.PassedAt = latest.LastPassAt;
            state.ExpireAt = latest.LastPassAt?.AddMinutes(latest.ValidityMinutes);
            foreach (var row in all) { row.QualifiedOrder = row.LastPassOrder; row.QualifiedExpireAt = state.ExpireAt; }
        }
        var until = all.Select(QualificationUntil).ToArray();
        if (until.Any(x => !x.HasValue || x <= now)) { state.Status = SpcStatus.Expired; return; }
        if (!isSubmission)
        {
            // 改配置可复用结果，但不为旧结果重新起算有效期。
            state.ExpireAt = until.Min();
            foreach (var row in all) { row.QualifiedOrder = row.LastPassOrder; row.QualifiedExpireAt = state.ExpireAt; }
        }
        state.Status = OverallStatus(combinations, state.ExpireAt, now);
    }
}
