using SPCStandard.Models;
using SPCStandard.Services;

namespace SPCStandard.Tests;

public class EvaluationTests
{
    private readonly SpcEvaluationService service = new();
    private static StandardPartRuleItem Rule(decimal lower = 1, decimal upper = 2) => new() { TestItem = new SpcTestItem { Code = "legacy", Name = "ITH" }, Lower = lower, Upper = upper };
    [Theory]
    [InlineData("1", true)] [InlineData("2", true)] [InlineData("0.99999999999999999999999999", false)] [InlineData("2.00000000000000000000000001", false)]
    public void InclusiveDecimalLimits(string value, bool pass)
    {
        var result = service.Evaluate([Rule()], [new("ITH", decimal.Parse(value, System.Globalization.CultureInfo.InvariantCulture))]);
        Assert.Equal(pass ? SpcStatus.Pass : SpcStatus.Fail, SpcEvaluationService.PartResult(result));
    }
    [Fact] public void MissingRequiredItemFails() => Assert.Equal(SpcStatus.Fail, SpcEvaluationService.PartResult(service.Evaluate([Rule()], [])));
    [Fact] public void EmptyRulesAreRejected() => Assert.Throws<BusinessException>(() => service.Evaluate([], []));
    [Fact] public void DuplicateItemsAreRejected() => Assert.Throws<BusinessException>(() => service.Evaluate([Rule()], [new(" ITH ", 1), new("ITH", 2)]));
    [Fact] public void UnknownItemsAreRejected() => Assert.Throws<BusinessException>(() => service.Evaluate([Rule()], [new("WL", 1)]));
    [Fact] public void IndependentLimitsProduceIndependentResults()
    {
        Assert.Equal(SpcStatus.Pass, SpcEvaluationService.PartResult(service.Evaluate([Rule()], [new("ITH", 1.5m)])));
        Assert.Equal(SpcStatus.Fail, SpcEvaluationService.PartResult(service.Evaluate([Rule(3, 4)], [new("ITH", 1.5m)])));
    }
    [Fact] public void AnyCompletePartPasses() => Assert.Equal(SpcStatus.Pass, SpcEvaluationService.Overall([SpcStatus.Fail, SpcStatus.Pass]));
    [Fact] public void NoPassingPartFails() => Assert.Equal(SpcStatus.Fail, SpcEvaluationService.Overall([]));
}
