using SPCStandard.Contracts;
using SPCStandard.Models;
using SPCStandard.Services;

namespace SPCStandard.Tests;

public sealed class ProductDayChartRuleServiceTests
{
    private static readonly DateOnly Day = new(2026, 1, 1);
    private static readonly DateTime Start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task UsesClAndPositiveSigmaForStrictRule1AndRule8()
    {
        var service = new ProductDayChartRuleService(new FixedBaselineProvider(Baseline()));
        var points = Points([6, 6, 6, 6, 14, 14, 14, 14]);

        var result = await service.EvaluateAsync(Request(points));

        Assert.Equal(ProductDayChartStatus.Calculated, result.Rule1);
        Assert.Equal(8, result.Rule1Hits!.Count);
        Assert.Equal(ProductDayChartStatus.Calculated, result.Rule8);
        Assert.Single(result.Rule8Hits!);
        Assert.Equal(8, result.Rule8HitEnd!.Sequence);
        Assert.Equal(8, result.PtsInfo!.Sequence);
        Assert.Equal(ProductDayChartPtsSource.LastValidMeasurementOrdinal, result.PtsInfo.Source);
        Assert.Equal(8, result.ValidPointCount);
    }

    [Fact]
    public async Task Rule1AndRule8UseStrictBoundaries()
    {
        var service = new ProductDayChartRuleService(new FixedBaselineProvider(Baseline()));
        var result = await service.EvaluateAsync(Request(Points([7, 9, 9, 9, 11, 11, 13, 10])));

        Assert.Empty(result.Rule1Hits!);
        Assert.Empty(result.Rule8Hits!);
        Assert.Equal(ProductDayChartStatus.Calculated, result.Rule8);
        Assert.Equal(ProductDayChartOverallStatus.Pass, result.OverallStatus);
    }

    [Fact]
    public async Task Rule3RequiresSixStrictlyMonotonicPointsAndEqualsBreak()
    {
        var service = new ProductDayChartRuleService(new FixedBaselineProvider(Baseline()));
        var equal = await service.EvaluateAsync(Request(Points([1, 2, 3, 3, 4, 5, 6])));
        var increasing = await service.EvaluateAsync(Request(Points([7, 8, 9, 10, 11, 12])));
        var decreasing = await service.EvaluateAsync(Request(Points([13, 12, 11, 10, 9, 8])));
        var overlapping = await service.EvaluateAsync(Request(Points([1, 2, 3, 4, 5, 6, 7])));

        Assert.Equal(ProductDayChartStatus.Calculated, equal.Rule3);
        Assert.Empty(equal.Rule3Hits!);
        Assert.Equal(ProductDayChartStatus.Calculated, increasing.Rule3);
        Assert.Single(increasing.Rule3Hits!);
        Assert.Equal(6, increasing.Rule3HitEnd!.Sequence);
        Assert.Single(decreasing.Rule3Hits!);
        Assert.Empty(increasing.Rule1Hits!);
        Assert.Equal(ProductDayChartOverallStatus.Triggered, increasing.OverallStatus);
        Assert.Equal(2, overlapping.Rule3Hits!.Count);
        Assert.Equal(7, overlapping.Rule3HitEnd!.Sequence);
    }

    [Fact]
    public async Task Rule8AcceptsSameSideAndMissingValueBreaksBothWindows()
    {
        var service = new ProductDayChartRuleService(new FixedBaselineProvider(Baseline()));
        var sameSide = await service.EvaluateAsync(Request(Points([8, 8, 8, 8, 8, 8, 8, 8])));
        var missing = await service.EvaluateAsync(Request(Points([7, 7.1m, 7.2m, 7.3m, null, 7.4m, 7.5m, 7.6m, 7.7m, null])));

        Assert.Single(sameSide.Rule8Hits!);
        Assert.Empty(sameSide.Rule1Hits!);
        Assert.Equal(ProductDayChartOverallStatus.Triggered, sameSide.OverallStatus);
        Assert.Equal(ProductDayChartStatus.Calculated, sameSide.Rule8);
        Assert.Empty(missing.Rule8Hits!);
        Assert.Equal(ProductDayChartStatus.NotEnoughData, missing.Rule8);
        Assert.Empty(missing.Rule3Hits!);
        Assert.Equal(ProductDayChartStatus.NotEnoughData, missing.Rule3);
        Assert.Equal(ProductDayChartOverallStatus.NotEnoughData, missing.OverallStatus);
        Assert.Equal(8, missing.ValidPointCount);
        Assert.Equal(9, missing.PtsInfo!.Sequence);
    }

    [Fact]
    public async Task BaselineVersionChangeBreaksRuleWindow()
    {
        var switchAt = Start.AddMinutes(5);
        var provider = new FixedBaselineProvider(request =>
            request.AtUtc >= switchAt ? Baseline("v2") : Baseline("v1"));
        var service = new ProductDayChartRuleService(provider);

        var result = await service.EvaluateAsync(Request(Points([1, 2, 3, 4, 5, 6, 7, 8, 9])));

        Assert.Empty(result.Rule3Hits!);
        Assert.Equal(ProductDayChartStatus.NotEnoughData, result.Rule3);
        Assert.Equal(ProductDayChartStatus.NotEnoughData, result.Rule8);
    }

    [Fact]
    public async Task InvalidOrMissingBaselineCannotProduceCalculatedRules()
    {
        var invalid = new ProductDayChartRuleService(new FixedBaselineProvider(Baseline(sigma: 0)));
        var negative = new ProductDayChartRuleService(new FixedBaselineProvider(Baseline(sigma: -1)));
        var invalidResult = await invalid.EvaluateAsync(Request(Points([1, 2, 3, 4, 5, 6, 7, 8])));
        var negativeResult = await negative.EvaluateAsync(Request(Points([1, 2, 3, 4, 5, 6, 7, 8])));
        var missing = new ProductDayChartRuleService(new FixedBaselineProvider(
            new ProductDayChartBaselineResult(ProductDayChartStatus.NotConfigured)));
        var missingResult = await missing.EvaluateAsync(Request(Points([1, 2, 3, 4, 5, 6, 7, 8])));

        Assert.Equal(ProductDayChartStatus.InvalidLimits, invalidResult.Status);
        Assert.Equal(ProductDayChartStatus.InvalidLimits, invalidResult.Rule1);
        Assert.Equal(ProductDayChartStatus.InvalidLimits, negativeResult.Status);
        Assert.Equal(ProductDayChartStatus.NotCalculated, missingResult.Status);
        Assert.Equal(ProductDayChartStatus.NotConfigured, missingResult.Rule1);
    }

    [Fact]
    public async Task EmptyPointIsKnownPtsPlaceholder()
    {
        var service = new ProductDayChartRuleService(new FixedBaselineProvider(Baseline()));
        var result = await service.EvaluateAsync(Request(Points([1, null, 3])));
        var empty = await service.EvaluateAsync(Request(Points([null, null])));

        Assert.Equal(2, result.ValidPointCount);
        Assert.Equal(3, result.PtsInfo!.Sequence);
        Assert.False(result.PtsInfo.IsPlaceholder);
        Assert.Equal(ProductDayChartStatus.NotEnoughData, result.Status);
        Assert.Null(empty.PtsInfo!.Sequence);
        Assert.True(empty.PtsInfo.IsPlaceholder);
        Assert.Equal(0, empty.ValidPointCount);
    }

    private static ProductDayChartRuleRequest Request(IReadOnlyList<ProductDayChartPoint> points)
        => new("Tester-1", "Site-1", "Nest-1", 25, "Parameter-1", "unit-1", Day, "UTC", points, "Product-1");

    private static ProductDayChartBaselineResult Baseline(
        string version = "v1",
        decimal cl = 10,
        decimal sigma = 1)
        => new(ProductDayChartStatus.Ready,
            CL: cl,
            Sigma: sigma,
            Version: version,
            Source: "synthetic-test",
            EffectiveFromUtc: Start);

    private static IReadOnlyList<ProductDayChartPoint> Points(IReadOnlyList<decimal?> values)
        => values.Select((value, index) => new ProductDayChartPoint(
            ResultId: index + 1,
            TestId: index + 100,
            TestNo: $"T-{index + 1}",
            CurveTime: Start.AddMinutes(index),
            ReceivedAt: Start.AddMinutes(index),
            TestedAt: Start.AddMinutes(index),
            TimeSource: ProductDayChartTimeSource.TestedAt,
            MachineName: "Tester-1",
            SiteName: "Site-1",
            TestNest: "Nest-1",
            Temperature: 25,
            Parameter: "Parameter-1",
            Unit: "unit-1",
            Value: value,
            Target: null,
            Lower: null,
            Upper: null,
            Result: SpcStatus.Pass,
            PartName: "Product-1",
            SerialNumberStatus: ProductSerialNumberStatus.Present,
            ProductSerialNumber: "SN-1"))
            .ToArray();

    private sealed class FixedBaselineProvider(
        ProductDayChartBaselineResult result) : IProductDayChartBaselineProvider
    {
        private readonly Func<ProductDayChartBaselineRequest, ProductDayChartBaselineResult> resolver = _ => result;

        public FixedBaselineProvider(Func<ProductDayChartBaselineRequest, ProductDayChartBaselineResult> resolver)
            : this(new ProductDayChartBaselineResult(ProductDayChartStatus.NotConfigured))
            => this.resolver = resolver;

        public Task<ProductDayChartBaselineResult> GetAsync(ProductDayChartBaselineRequest request, CancellationToken ct = default)
            => Task.FromResult(resolver(request));
    }
}
