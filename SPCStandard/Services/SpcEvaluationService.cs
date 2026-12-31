using SPCStandard.Models;

namespace SPCStandard.Services;

// 统一输入模型：CSV、XLSX、XML 最终都会先转换成 TestInput，再进入同一套提交和判定逻辑。
public record ItemInput(string ItemName, decimal? Value);
public record PartInput(string PartName, List<ItemInput> Results, decimal Temperature = 25, string TestNest = "", string? SerialNumber = null);
public record TestInput(string MachineName, string RequestId, List<PartInput> StandardParts, DateTimeOffset? TestedAt = null);

// SPC 判定服务只负责“值和规则”的比较，不直接读写数据库。
public class SpcEvaluationService
{
    public List<SpcTestResult> Evaluate(IReadOnlyCollection<StandardPartRuleItem> rules, IReadOnlyCollection<ItemInput> values)
    {
        if (rules.Count == 0) throw new BusinessException("标准件没有有效判定项目。");
        if (rules.Any(x => x.TestItem is null || !x.TestItem.IsActive)) throw new BusinessException("规则包含不存在或已停用的项目。");
        if (values.Any(x => x is null || string.IsNullOrWhiteSpace(x.ItemName))) throw new BusinessException("项目名称不能为空。");
        var groups = values.GroupBy(x => AssetService.Name(x.ItemName)).ToList();
        if (groups.Any(x => x.Count() != 1)) throw new BusinessException("同一标准件包含重复项目。");
        var supplied = groups.ToDictionary(x => x.Key, x => x.Single().Value);
        if (supplied.Keys.Except(rules.Select(x => x.TestItem.Name)).Any()) throw new BusinessException("数据包含当前标准件规则之外的项目，请移除未监控的项目后重试。");
        // 单项目规则：有值且 Lower <= Actual <= Upper 才 Pass；缺失或越界都是 Fail。
        return rules.OrderBy(x => x.TestItem.Name, StringComparer.Ordinal).Select(r =>
        {
            if (r.Lower > r.Upper) throw new BusinessException("规则上下限配置不合法。");
            var actual = supplied.GetValueOrDefault(r.TestItem.Name);
            var pass = actual.HasValue && actual.Value >= r.Lower && actual.Value <= r.Upper;
            return new SpcTestResult
            {
                ItemCode = r.TestItem.Code, ItemName = r.TestItem.Name, Unit = r.TestItem.Unit, Target = r.Target,
                Lower = r.Lower, Upper = r.Upper, Actual = actual,
                Result = pass ? SpcStatus.Pass : SpcStatus.Fail,
                Message = !actual.HasValue ? "缺失必测值" : pass ? "范围内" : "超出上下限"
            };
        }).ToList();
    }
    // 单标准件规则：所有监控项目都 Pass，标准件才 Pass。
    public static SpcStatus PartResult(IReadOnlyCollection<SpcTestResult> items) => items.Count > 0 && items.All(x => x.Result == SpcStatus.Pass) ? SpcStatus.Pass : SpcStatus.Fail;
    // 同一载台同一温度规则：一次上传中任意一颗标准件完整 Pass，该载台温度即 Pass。
    public static SpcStatus Overall(IEnumerable<SpcStatus> parts) => parts.Any(x => x == SpcStatus.Pass) ? SpcStatus.Pass : SpcStatus.Fail;
}
