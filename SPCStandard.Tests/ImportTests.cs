using System.Text;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Http;
using SPCStandard.Services;

namespace SPCStandard.Tests;

public class ImportTests
{
    private readonly FileImportService imports = new(new WriteCoordinator(), new TestClock());
    private static FormFile File(byte[] bytes, string name) => new(new MemoryStream(bytes), 0, bytes.Length, "file", name);
    [Fact] public async Task LongAndWideCsvProduceSameMeasurements()
    {
        var longFile = await imports.ReadAsync(File(Encoding.UTF8.GetBytes("MachineName,PartName,ItemName,Value\n测试机一,标准件一,阈值电流,1.5\n"), "long.csv"), "测试机一", "x", selectedTestNest: "LeftA");
        var wideFile = await imports.ReadAsync(File(Encoding.UTF8.GetBytes("MachineName,PartName,阈值电流\n测试机一,标准件一,1.5\n"), "wide.csv"), "测试机一", "x", selectedTestNest: "LeftA");
        Assert.Equal(longFile.Input.StandardParts.Single().Results.Single(), wideFile.Input.StandardParts.Single().Results.Single());
        Assert.Equal("标准件一", longFile.Input.StandardParts.Single().PartName);
    }
    [Theory]
    [InlineData("MachineName,PartName,ITH,ITH\nM001,STD-001,1,2")]
    [InlineData("MachineName,PartName,ITH\nM002,STD-001,1")]
    [InlineData("MachineName,PartName,ITH\nM001,STD-001,NaN")]
    [InlineData("MachineName,PartName,ItemName,Value\nM001,STD-001,ITH,1\nM001,STD-001,ITH,2")]
    [InlineData("Machine,StandardPart,ITH\nM001,STD-001,1")]
    public async Task InvalidCsvIsRejected(string data) => await Assert.ThrowsAsync<BusinessException>(() => imports.ReadAsync(File(Encoding.UTF8.GetBytes(data), "bad.csv"), "M001", "x"));
    [Fact] public async Task XlsxTextDecimalsArePreservedAndFormulaRejected()
    {
        using var book = new XLWorkbook(); var sheet = book.AddWorksheet("SPC");
        sheet.Cell(1, 1).Value = "PartName"; sheet.Cell(1, 2).Value = "阈值电流";
        sheet.Cell(2, 1).Value = "标准件一"; sheet.Cell(2, 2).Value = "1.234567890123456789";
        using var bytes = new MemoryStream(); book.SaveAs(bytes);
        var data = await imports.ReadAsync(File(bytes.ToArray(), "data.xlsx"), "M001", "x", selectedTestNest: "LeftA");
        Assert.Equal(1.234567890123456789m, data.Input.StandardParts.Single().Results.Single().Value);
        Assert.Equal("阈值电流", data.Input.StandardParts.Single().Results.Single().ItemName);
        sheet.Cell(2, 2).FormulaA1 = "1+1";
        using var bad = new MemoryStream(); book.SaveAs(bad);
        await Assert.ThrowsAsync<BusinessException>(() => imports.ReadAsync(File(bad.ToArray(), "bad.xlsx"), "M001", "x"));
    }
    [Fact] public async Task XlsxPreservesMultipleTemperaturesForSamePart()
    {
        using var book = new XLWorkbook(); var sheet = book.AddWorksheet("SPC");
        sheet.Cell(1, 1).Value = "PartName"; sheet.Cell(1, 2).Value = "Temperature"; sheet.Cell(1, 3).Value = "电流";
        sheet.Cell(2, 1).Value = "标准件"; sheet.Cell(2, 2).Value = 25; sheet.Cell(2, 3).Value = 1.5;
        sheet.Cell(3, 1).Value = "标准件"; sheet.Cell(3, 2).Value = 50; sheet.Cell(3, 3).Value = 2.5;
        using var bytes = new MemoryStream(); book.SaveAs(bytes);
        var data = await imports.ReadAsync(File(bytes.ToArray(), "temperatures.xlsx"), "机台", "temperatures", selectedTestNest: "LeftA");
        Assert.Equal(new[] { 25m, 50m }, data.Input.StandardParts.Select(x => x.Temperature));
    }
    [Fact] public async Task InvalidWorkbookIsRejected() => await Assert.ThrowsAsync<BusinessException>(() => imports.ReadAsync(File([1, 2, 3], "bad.xlsx"), "M001", "x"));
    [Fact] public void WideHeadersPreserveCaseAndTrimNames()
    {
        var input = FileImportService.Parse([["MachineName", "PartName", " Current ", "current"], [" 机台 ", " 标准件 ", "1", "2"]], "机台", "case", selectedTestNest: "LeftA");
        Assert.Equal(new[] { "Current", "current" }, input.StandardParts.Single().Results.Select(x => x.ItemName));
        Assert.Equal("标准件", input.StandardParts.Single().PartName);
    }
    [Fact] public async Task UnknownExtensionAndOversizeAreRejected()
    {
        await Assert.ThrowsAsync<BusinessException>(() => imports.ReadAsync(File([1], "file.xls"), "M001", "x"));
        await Assert.ThrowsAsync<BusinessException>(() => imports.ReadAsync(File(new byte[FileImportService.MaxBytes + 1], "file.csv"), "M001", "x"));
    }
}
