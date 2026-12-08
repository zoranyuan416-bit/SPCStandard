using System.ComponentModel.DataAnnotations;

namespace SPCStandard.Models;

public enum SpcStatus { NotTested, Pass, Fail, Expired, Exempt }
public enum PartStatus { Active, Damaged, Retired, Lost, Expired }

// 基础资料：V1 单现场内部使用，客户/现场保留为组织层级，核心业务从 Machine 开始。
public class Customer
{
    public int Id { get; set; }
    [MaxLength(80)] public string Code { get; set; } = "";
    [MaxLength(200)] public string Name { get; set; } = "";
}
public class Site
{
    public int Id { get; set; }
    public int CustomerId { get; set; }
    public Customer Customer { get; set; } = null!;
    [MaxLength(80)] public string Code { get; set; } = "";
    [MaxLength(200)] public string Name { get; set; } = "";
}
// 机台配置：机台下面配置载台，载台下面配置启用温度；SPC 状态按“载台 + 温度”独立维护。
public class Machine
{
    public int Id { get; set; }
    public int SiteId { get; set; }
    public Site Site { get; set; } = null!;
    [MaxLength(80)] public string Code { get; set; } = "";
    [MaxLength(200)] public string Name { get; set; } = "";
    [MaxLength(200)] public string LineName { get; set; } = "";
    public bool IsActive { get; set; } = true;
    public string RequiredTemperatures { get; set; } = "25";
    public bool TemperaturesConfigured { get; set; }
    public List<MachineTemperature> Temperatures { get; set; } = [];
    public List<MachineTestNest> TestNests { get; set; } = [];
}
public class MachineTestNest
{
    public int Id { get; set; }
    public int MachineId { get; set; }
    public Machine Machine { get; set; } = null!;
    [MaxLength(200)] public string Name { get; set; } = "";
    public bool IsEnabled { get; set; } = true;
    public List<TestNestTemperature> Temperatures { get; set; } = [];
}
public class TestNestTemperature
{
    public int TestNestId { get; set; }
    public MachineTestNest TestNest { get; set; } = null!;
    public decimal Temperature { get; set; }
    public bool IsEnabled { get; set; } = true;
}
public class MachineTemperature
{
    public int MachineId { get; set; }
    public Machine Machine { get; set; } = null!;
    public decimal Temperature { get; set; }
    public bool IsEnabled { get; set; } = true;
}
// 标准件配置：工程师为每颗标准件、每个温度、每个测试项目手工维护上下限。
public class StandardPartBatch
{
    public int Id { get; set; }
    [MaxLength(80)] public string Code { get; set; } = "";
    [MaxLength(200)] public string Name { get; set; } = "";
}
public class StandardPart
{
    public int Id { get; set; }
    public int BatchId { get; set; }
    public StandardPartBatch Batch { get; set; } = null!;
    [MaxLength(80)] public string Code { get; set; } = "";
    [MaxLength(200)] public string Name { get; set; } = "";
    [MaxLength(200)] public string Model { get; set; } = "";
    [MaxLength(200)] public string SerialNumber { get; set; } = "";
    public PartStatus Status { get; set; }
    public DateTime? RetiredAt { get; set; }
    public string? RetiredBy { get; set; }
    public string? RetiredReason { get; set; }
    public List<StandardPartRuleItem> RuleItems { get; set; } = [];
}
public class StandardPartReplacement
{
    public int Id { get; set; }
    public int OldPartId { get; set; }
    public StandardPart OldPart { get; set; } = null!;
    public int NewPartId { get; set; }
    public StandardPart NewPart { get; set; } = null!;
    public string Reason { get; set; } = "";
    public string Actor { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}
public class SpcTestItem
{
    public int Id { get; set; }
    [MaxLength(80)] public string Code { get; set; } = "";
    [MaxLength(200)] public string Name { get; set; } = "";
    [MaxLength(40)] public string Unit { get; set; } = "";
    public bool IsActive { get; set; } = true;
}
public class StandardPartRuleItem
{
    public int Id { get; set; }
    public decimal Temperature { get; set; } = 25;
    public int StandardPartId { get; set; }
    public StandardPart StandardPart { get; set; } = null!;
    public int TestItemId { get; set; }
    public SpcTestItem TestItem { get; set; } = null!;
    public decimal? Target { get; set; }
    public decimal Lower { get; set; }
    public decimal Upper { get; set; }
}
public class SpcSettings
{
    public int Id { get; set; } = 1;
    public int ValidityMinutes { get; set; }
    public int PassWindowMinutes { get; set; } = 10;
}
// 一次上传的总记录：保存来源、接收时间、有效期、整体结果和原始附件。
public class SpcTest
{
    public long Id { get; set; }
    public string TestNo { get; set; } = Guid.NewGuid().ToString("N");
    public int MachineId { get; set; }
    public Machine Machine { get; set; } = null!;
    public string MachineCode { get; set; } = "";
    public string MachineName { get; set; } = "";
    public string Actor { get; set; } = "";
    public string RequestId { get; set; } = "";
    public string PayloadHash { get; set; } = "";
    public string Source { get; set; } = "";
    public long ReceiptOrder { get; set; }
    public DateTime ReceivedAt { get; set; }
    public DateTime? TestedAt { get; set; }
    public int ValidityMinutes { get; set; }
    public DateTime? ExpireAt { get; set; }
    public SpcStatus Result { get; set; }
    public List<SpcStandardPartTest> Parts { get; set; } = [];
    public TestUploadArtifact Artifact { get; set; } = null!;
}
// 一次上传中的单颗标准件测试：维度是“标准件 + 载台 + 温度”。
public class SpcStandardPartTest
{
    public long Id { get; set; }
    public int? TestNestId { get; set; }
    public MachineTestNest? TestNest { get; set; }
    public string? TestNestName { get; set; }
    public decimal Temperature { get; set; } = 25;
    public long SpcTestId { get; set; }
    public SpcTest SpcTest { get; set; } = null!;
    public int StandardPartId { get; set; }
    public StandardPart StandardPart { get; set; } = null!;
    public string PartCode { get; set; } = "";
    public string PartName { get; set; } = "";
    public SpcStatus Result { get; set; }
    public List<SpcTestResult> Results { get; set; } = [];
}
// 单个测试项目结果：实际值与规则上下限比较后的最小判定单元。
public class SpcTestResult
{
    public long Id { get; set; }
    public long PartTestId { get; set; }
    public SpcStandardPartTest PartTest { get; set; } = null!;
    public string ItemCode { get; set; } = "";
    public string ItemName { get; set; } = "";
    public string Unit { get; set; } = "";
    public decimal? Actual { get; set; }
    public decimal? Target { get; set; }
    public decimal Lower { get; set; }
    public decimal Upper { get; set; }
    public SpcStatus Result { get; set; }
    public string Message { get; set; } = "";
}
// 机台整体当前状态：由全部启用载台温度状态重新计算得到，用于首页/API 快速查询。
public class MachineSpcStatus
{
    public int MachineId { get; set; }
    public Machine Machine { get; set; } = null!;
    public SpcStatus Status { get; set; }
    public long? LastTestId { get; set; }
    public SpcTest? LastTest { get; set; }
    public long ReceiptOrder { get; set; }
    public DateTime? PassedAt { get; set; }
    public DateTime? ExpireAt { get; set; }
    public Guid Revision { get; set; } = Guid.NewGuid();
}
// 载台温度当前状态：记录每个“机台 + 载台 + 温度”的最新有效判定。
public class MachineTemperatureStatus
{
    public int MachineId { get; set; }
    public Machine Machine { get; set; } = null!;
    public int TestNestId { get; set; }
    public MachineTestNest TestNest { get; set; } = null!;
    public decimal Temperature { get; set; }
    public SpcStatus Status { get; set; }
    public long? LastTestId { get; set; }
    public SpcTest? LastTest { get; set; }
    public long ReceiptOrder { get; set; }
    public DateTime ReceivedAt { get; set; }
    public DateTime EffectiveAt { get; set; }
    public DateTime? LastPassAt { get; set; }
    public long LastPassOrder { get; set; }
    public DateTime? CandidateExpireAt { get; set; }
    public int ValidityMinutes { get; set; }
    public long QualifiedOrder { get; set; }
    public DateTime? QualifiedExpireAt { get; set; }
}
public class TestUploadArtifact
{
    public long Id { get; set; }
    public long SpcTestId { get; set; }
    public SpcTest SpcTest { get; set; } = null!;
    public string FileName { get; set; } = "";
    public string ContentType { get; set; } = "";
    public string Hash { get; set; } = "";
    public byte[] Content { get; set; } = [];
}
public class AuditLog
{
    public long Id { get; set; }
    public DateTime CreatedAt { get; set; }
    public string Actor { get; set; } = "";
    public string Action { get; set; } = "";
    public string Details { get; set; } = "";
}
// XML 自动采集配置和处理记录：用于扫描 UNC 目录、去重、归档成功/失败文件。
public class XmlCollectionSettings
{
    public int Id { get; set; } = 1;
    public string DirectoryPath { get; set; } = "";
    public bool IsEnabled { get; set; }
    public string? LastError { get; set; }
    public DateTime? LastScanAt { get; set; }
    public string? LastSuccessFile { get; set; }
    public DateTime? LastSuccessAt { get; set; }
    public string? LastFailedFile { get; set; }
    public DateTime? LastFailedAt { get; set; }
    public int LastObservedFileCount { get; set; }
}
public class XmlCollectionRecord
{
    public long Id { get; set; }
    public string ContentHash { get; set; } = "";
    public string FileName { get; set; } = "";
    public string SourcePath { get; set; } = "";
    public string? ArchivePath { get; set; }
    public bool Succeeded { get; set; }
    public string? Error { get; set; }
    public long? SpcTestId { get; set; }
    public SpcTest? SpcTest { get; set; }
    public DateTime ProcessedAt { get; set; }
}
