using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Microsoft.EntityFrameworkCore;
using SPCStandard.Data;

namespace SPCStandard.Services;

// XML 数据入口：按设备 XML 格式抽取机台、标准件、载台、温度、测试项目，并转换成统一 TestInput。
public class XmlImportService(SpcDbContext db)
{
    public async Task<TestInput> ParseAsync(byte[] raw, string requestId, CancellationToken ct = default)
    {
        if (raw.Length is < 1 or > FileImportService.MaxBytes) throw new BusinessException("XML须为1字节到4MB。", 413);
        XDocument document;
        try
        {
            using var stream = new MemoryStream(raw);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = FileImportService.MaxBytes });
            document = XDocument.Load(reader);
        }
        catch (XmlException) { throw new BusinessException("XML格式不合法，不允许DTD或外部实体。"); }
        if (document.Root?.Name != "Results") throw new BusinessException("XML根元素必须为Results。");
        var records = document.Root.Elements("Result").ToArray();
        if (records.Length != 1) throw new BusinessException("每个XML必须包含一个Result测试记录。");
        var record = records[0];
        var headers = record.Elements("Header").ToArray();
        if (headers.Length != 1) throw new BusinessException("XML必须包含一个Header。");
        var header = headers[0];
        var lotNumber = Required(header.Attribute("Lotnumber")?.Value, "Lotnumber");
        if (!string.Equals(lotNumber, "SPC", StringComparison.OrdinalIgnoreCase)) throw new BusinessException("XML Lotnumber必须为SPC。");
        // Teststation 匹配机台名称，Serialnumber 匹配标准件名称，TestNest 从 HeaderMisc 中读取。
        var machine = Required(header.Attribute("Teststation")?.Value, "Teststation");
        var partName = Required(header.Attribute("Serialnumber")?.Value, "Serialnumber");
        var nests = record.Elements("HeaderMisc").Elements("Item").Where(x => (string?)x.Attribute("Description") == "TestNest").ToArray();
        if (nests.Length != 1) throw new BusinessException("XML必须包含唯一TestNest载台。");
        var nest = Required(nests[0].Value, "TestNest");
        var timestamp = ParseTime(record.Attribute("endDateTime")?.Value);
        var partId = await db.Parts.Where(x => x.Name == partName).Select(x => (int?)x.Id).SingleOrDefaultAsync(ct) ?? throw new BusinessException($"标准件 {partName} 不存在，请按Serialnumber建立标准件名称。");
        var rules = await db.RuleItems.Include(x => x.TestItem).Where(x => x.StandardPartId == partId).ToListAsync(ct);
        var parts = new List<PartInput>();
        foreach (var step in record.Elements("TestStep"))
        {
            // XML 的每个 TestStep 对应一个温度；只抽取已配置规则中的 Data Name，名称必须精确匹配。
            if (!decimal.TryParse((string?)step.Attribute("Temperature"), NumberStyles.Float, CultureInfo.InvariantCulture, out var temperature)) throw new BusinessException("TestStep缺少合法Temperature。");
            temperature = TemperatureRules.Validate(temperature);
            if (parts.Any(x => x.Temperature == temperature)) throw new BusinessException("XML包含重复温度TestStep。");
            var required = rules.Where(x => x.Temperature == temperature).Select(x => x.TestItem.Name).ToHashSet(StringComparer.Ordinal);
            if (required.Count == 0) throw new BusinessException($"标准件 {partName} 在{temperature}℃未配置规则。");
            var values = new List<ItemInput>();
            foreach (var data in step.Elements("Data").Where(x => required.Contains((string?)x.Attribute("Name") ?? "")))
            {
                var name = (string)data.Attribute("Name")!;
                if (values.Any(x => x.ItemName == name)) throw new BusinessException($"XML项目{name}重复。");
                if ((string?)data.Attribute("DataType") != "Numeric") throw new BusinessException($"监控项目{name}必须为Numeric，不能使用数组或字符串。");
                decimal? value = null;
                var text = (string?)data.Attribute("Value");
                if (!string.IsNullOrWhiteSpace(text))
                {
                    if (!decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)) throw new BusinessException($"XML项目{name}不是合法数值。");
                    value = parsed;
                }
                values.Add(new ItemInput(name, value));
            }
            parts.Add(new PartInput(partName, values, temperature, nest));
        }
        if (parts.Count == 0) throw new BusinessException("XML没有TestStep数据。");
        // endDateTime 会作为 XML 的测试完成时间，后续有效期从这个时间起算。
        return new TestInput(machine, requestId, parts, timestamp);
    }
    private static string Required(string? value, string field) => string.IsNullOrWhiteSpace(value) ? throw new BusinessException($"XML缺少{field}。") : AssetService.Name(value);
    public static DateTimeOffset ParseTime(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new BusinessException("XML缺少endDateTime。");
        try
        {
            var parsed = XmlConvert.ToDateTime(value, XmlDateTimeSerializationMode.RoundtripKind);
            if (parsed.Kind != DateTimeKind.Unspecified) return new DateTimeOffset(parsed).ToUniversalTime();
            if (TimeZoneInfo.Local.IsInvalidTime(parsed) || TimeZoneInfo.Local.IsAmbiguousTime(parsed)) throw new BusinessException("XML本地测试时间处于夏令时无效或歧义区间，请提供时区偏移。");
            return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(parsed, TimeZoneInfo.Local), TimeSpan.Zero);
        }
        catch (FormatException) { throw new BusinessException("XML endDateTime不是合法日期时间。"); }
    }
}
