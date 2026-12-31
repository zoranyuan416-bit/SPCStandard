using System.Globalization;
using System.IO.Compression;
using System.Text;
using ClosedXML.Excel;
using CsvHelper;
using CsvHelper.Configuration;

namespace SPCStandard.Services;

public record ImportedTest(TestInput Input, byte[] Raw, string FileName, string Source, SubmissionReceipt Receipt);
// CSV/XLSX 数据入口：只负责读取文件并解析成统一 TestInput，真正的 SPC 判定交给 SpcTestService。
public class FileImportService(WriteCoordinator writes, TimeProvider time)
{
    public const int MaxBytes = 4 * 1024 * 1024;
    public async Task<ImportedTest> ReadAsync(IFormFile file, string machine, string requestId, CancellationToken ct = default, decimal? selectedTemperature = null, string? selectedTestNest = null)
    {
        if (file.Length is < 1 or > MaxBytes) throw new BusinessException("文件须为1字节到4MB。", 413);
        var name = Path.GetFileName(file.FileName);
        var extension = Path.GetExtension(name).ToLowerInvariant();
        if (extension is not (".csv" or ".xlsx")) throw new BusinessException("只支持UTF-8 CSV和XLSX，不支持XLS或宏工作簿。");
        using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer, ct);
        if (buffer.Length > MaxBytes) throw new BusinessException("文件超过4MB。", 413);
        var raw = buffer.ToArray();
        var receipt = writes.Capture(time);
        List<string[]> rows;
        try { rows = extension == ".csv" ? ReadCsv(raw) : ReadExcel(raw); }
        catch (BusinessException) { throw; }
        catch (Exception e) when (e is CsvHelperException or DecoderFallbackException or InvalidDataException or FormatException or ArgumentException or System.Xml.XmlException or DocumentFormat.OpenXml.Packaging.OpenXmlPackageException)
        { throw new BusinessException("文件格式损坏，或不是合法CSV/XLSX。请使用提供的模板。"); }
        return new ImportedTest(Parse(rows, machine, requestId, selectedTemperature, selectedTestNest), raw, name, extension == ".csv" ? "CSV" : "XLSX", receipt);
    }
    private static List<string[]> ReadCsv(byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, true), false);
        using var csv = new CsvReader(reader, new CsvConfiguration(CultureInfo.InvariantCulture) { HasHeaderRecord = false, MaxFieldSize = 1000 });
        var rows = new List<string[]>();
        while (csv.Read())
        {
            if (rows.Count > 10000 || csv.Parser.Count > 204) throw new BusinessException("最多10000行数据、204列。");
            rows.Add(Enumerable.Range(0, csv.Parser.Count).Select(i => (csv.GetField(i) ?? "").Trim().TrimStart('\uFEFF')).ToArray());
        }
        return rows;
    }
    private static List<string[]> ReadExcel(byte[] bytes)
    {
        using (var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read))
        {
            if (archive.Entries.Count > 1000 || archive.Entries.Sum(x => x.Length) > 32 * 1024 * 1024
                || !archive.Entries.Any(x => x.FullName == "xl/workbook.xml")
                || archive.Entries.Any(x => x.FullName.Contains("vbaProject", StringComparison.OrdinalIgnoreCase) || x.FullName.StartsWith("xl/externalLinks/", StringComparison.OrdinalIgnoreCase)))
                throw new BusinessException("工作簿内容超限，或含宏/外部链接。");
            long expanded = 0;
            var block = new byte[8192];
            foreach (var entry in archive.Entries)
            {
                using var stream = entry.Open();
                int read;
                while ((read = stream.Read(block)) > 0)
                {
                    expanded += read;
                    if (expanded > 32 * 1024 * 1024) throw new BusinessException("工作簿实际解压内容超过32MB。");
                }
            }
        }
        using var workbook = new XLWorkbook(new MemoryStream(bytes));
        if (workbook.Worksheets.Count != 1) throw new BusinessException("模板必须仅有一个工作表。");
        var sheet = workbook.Worksheet(1);
        var lastRow = sheet.LastRowUsed()?.RowNumber() ?? 0;
        var lastColumn = sheet.LastColumnUsed()?.ColumnNumber() ?? 0;
        if (lastRow > 10001 || lastColumn > 204) throw new BusinessException("最多10000行数据、204列。");
        var rows = new List<string[]>();
        for (var r = 1; r <= lastRow; r++)
        {
            var row = new string[lastColumn];
            for (var c = 1; c <= lastColumn; c++)
            {
                var cell = sheet.Cell(r, c);
                if (cell.HasFormula) throw new BusinessException($"第{r}行第{c}列含公式；请粘贴为数值后上传。");
                row[c - 1] = cell.DataType == XLDataType.Number ? cell.GetDouble().ToString("R", CultureInfo.InvariantCulture) : cell.GetString().Trim();
                if (row[c - 1].Length > 1000) throw new BusinessException($"第{r}行第{c}列内容过长。");
            }
            rows.Add(row);
        }
        return rows;
    }
    public static TestInput Parse(List<string[]> rows, string machine, string requestId, decimal? selectedTemperature = null, string? selectedTestNest = null)
    {
        // 支持两种模板：长表用 ItemName/Value，一行一个项目；宽表用项目名做列头，一行一颗标准件。
        machine = AssetService.Name(machine);
        if (rows.Count < 2) throw new BusinessException("需要表头和至少一行数据。");
        var headers = rows[0].Select(x => x.Trim()).ToArray();
        if (headers.Any(string.IsNullOrEmpty) || headers.Distinct().Count() != headers.Length) throw new BusinessException("表头为空或重复。");
        // SerialNumber/ProductSN are optional input columns.  They are copied
        // into the historical test snapshot by SpcTestService; absent columns
        // retain the existing asset-based submission behaviour.
        var keys = headers.Select(x => x.ToUpperInvariant() switch { "PRODUCTSN" or "PRODUCTSERIALNUMBER" => "SERIALNUMBER", var key => key }).ToArray();
        var reserved = keys.Where(x => x is "MACHINENAME" or "PARTNAME" or "ITEMNAME" or "VALUE" or "TEMPERATURE" or "TESTNEST" or "SERIALNUMBER").ToArray();
        if (reserved.Distinct().Count() != reserved.Length) throw new BusinessException("固定表头重复。");
        var partColumn = Array.IndexOf(keys, "PARTNAME");
        var machineColumn = Array.IndexOf(keys, "MACHINENAME");
        var itemColumn = Array.IndexOf(keys, "ITEMNAME");
        var valueColumn = Array.IndexOf(keys, "VALUE");
        var temperatureColumn = Array.IndexOf(keys, "TEMPERATURE");
        var nestColumn = Array.IndexOf(keys, "TESTNEST");
        var serialColumn = Array.IndexOf(keys, "SERIALNUMBER");
        var selectedNest = string.IsNullOrWhiteSpace(selectedTestNest) ? null : AssetService.Name(selectedTestNest);
        if (nestColumn < 0 && selectedNest is null) throw new BusinessException("缺少TestNest载台列，请选择载台或使用新版模板。");
        if (keys.Contains("CONDITIONNAME")) throw new BusinessException("不再支持测试条件名称，请使用Temperature数值温度列。");
        if (partColumn < 0) throw new BusinessException("缺少PartName（标准件名称）列，请使用新版名称模板。");
        var longFormat = itemColumn >= 0 || valueColumn >= 0;
        if (longFormat && (itemColumn < 0 || valueColumn < 0 || keys.Any(x => x is not ("MACHINENAME" or "PARTNAME" or "ITEMNAME" or "VALUE" or "TEMPERATURE" or "TESTNEST" or "SERIALNUMBER"))))
            throw new BusinessException("长表仅允许MachineName、PartName、TestNest、Temperature、ItemName、Value列。");
        var dataColumns = Enumerable.Range(0, headers.Length).Where(i => i != machineColumn && i != partColumn && i != temperatureColumn && i != nestColumn && i != serialColumn).ToArray();
        if (dataColumns.Length == 0) throw new BusinessException("没有测试项目列。");
        // 字典键就是后续判定的标准件维度：同一标准件、同一载台、同一温度合并为一颗 PartInput。
        var parts = new Dictionary<(string Name, string TestNest, decimal Temperature, string? SerialNumber), List<ItemInput>>();
        for (var r = 1; r < rows.Count; r++)
        {
            var row = rows[r];
            if (row.All(string.IsNullOrWhiteSpace)) continue;
            if (row.Length != headers.Length) throw new BusinessException($"第{r + 1}行列数与表头不一致。");
            if (machineColumn >= 0 && AssetService.Name(row[machineColumn]) != machine) throw new BusinessException($"第{r + 1}行机台名称与所选机台不同。");
            var part = AssetService.Name(row[partColumn]);
            var nest = nestColumn >= 0 ? AssetService.Name(row[nestColumn]) : selectedNest!;
            if (selectedNest is not null && nest != selectedNest) throw new BusinessException($"第{r + 1}行载台与所选载台不同。");
            var serialNumber = serialColumn >= 0 && !string.IsNullOrWhiteSpace(row[serialColumn]) ? AssetService.Name(row[serialColumn]) : null;
            var temperature = selectedTemperature ?? 25m;
            if (temperatureColumn >= 0 && !decimal.TryParse(row[temperatureColumn], NumberStyles.Float, CultureInfo.InvariantCulture, out temperature)) throw new BusinessException($"第{r + 1}行温度不是合法摄氏数值。");
            temperature = TemperatureRules.Validate(temperature);
            if (selectedTemperature.HasValue && temperature != selectedTemperature.Value) throw new BusinessException($"第{r + 1}行温度与所选温度不同。");
            if (!parts.TryGetValue((part, nest, temperature, serialNumber), out var values)) { values = []; parts.Add((part, nest, temperature, serialNumber), values); }
            else if (!longFormat) throw new BusinessException($"第{r + 1}行同温度重复标准件。");
            foreach (var column in longFormat ? new[] { valueColumn } : dataColumns)
            {
                var name = AssetService.Name(longFormat ? row[itemColumn] : headers[column]);
                if (values.Any(x => x.ItemName == name)) throw new BusinessException($"第{r + 1}行重复项目{name}。");
                decimal? value = null;
                if (!string.IsNullOrWhiteSpace(row[column]))
                {
                    if (!decimal.TryParse(row[column], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)) throw new BusinessException($"第{r + 1}行项目{name}不是合法数值。");
                    value = parsed;
                }
                values.Add(new ItemInput(name, value));
            }
        }
        if (parts.Count == 0) throw new BusinessException("没有有效数据行。");
        // 文件解析结束后统一返回 TestInput，后续流程不再关心来源是 CSV 还是 XLSX。
        return new TestInput(machine, requestId, parts.Select(p => new PartInput(p.Key.Name, p.Value, p.Key.Temperature, p.Key.TestNest, p.Key.SerialNumber)).ToList());
    }
}
