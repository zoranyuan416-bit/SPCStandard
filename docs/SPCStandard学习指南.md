# SPCStandard 学习指南

本文档面向第一次接触网页项目、但希望优先理解 SPC 业务逻辑的开发者。

重点学习目标：

- SPC 数据从哪里来
- 上传数据如何被解析
- 标准件测试结果如何判定
- 载台、温度、机台状态如何汇总
- Razor Pages 项目中页面、API、服务、数据库之间如何协作

---

## 1. 先建立项目整体认识

SPCStandard 是一个 Razor Pages 项目，同时包含 API 接口和后台服务。

可以先从 `SPCStandard/Program.cs` 看整体结构。

重点关注以下内容：

```plaintext
Program.cs
 ├─ 注册数据库 SpcDbContext
 ├─ 注册登录认证 Identity
 ├─ 注册 Razor Pages 页面
 ├─ 注册 API Controllers
 ├─ 注册 SPC 核心服务
 └─ 注册后台任务
```

核心服务注册位置在 `Program.cs` 中：

```csharp
builder.Services.AddScoped<SpcEvaluationService>();
builder.Services.AddScoped<SpcTestService>();
builder.Services.AddScoped<MachineSpcService>();
builder.Services.AddScoped<FileImportService>();
builder.Services.AddScoped<XmlImportService>();
builder.Services.AddScoped<XmlCollectionService>();
builder.Services.AddHostedService<ExpirationWorker>();
builder.Services.AddHostedService<XmlCollectionWorker>();
```

这些类是理解 SPC 业务的主线。

---

## 2. 建议学习顺序

不要一开始就从页面 `.cshtml` 看起。建议按业务数据流学习：

1. `SPCStandard/Program.cs`
2. `SPCStandard/Models/Entities.cs`
3. `SPCStandard/Services/SpcEvaluationService.cs`
4. `SPCStandard/Services/SpcTestService.cs`
5. `SPCStandard/Services/FileImportService.cs`
6. `SPCStandard/Services/XmlImportService.cs`
7. `SPCStandard/Services/XmlCollectionService.cs`
8. `SPCStandard/Services/MachineSpcService.cs`
9. `SPCStandard/Pages/*.cshtml.cs`
10. `SPCStandard/Controllers/Api/*.cs`

第一遍只需要读懂主流程，不需要马上理解所有登录、权限、前端样式和数据库迁移细节。

---

## 3. 系统核心数据流

整个 SPC 数据主线可以简化为：

```plaintext
CSV/XLSX/XML
 -> TestInput
 -> SpcTestService.SubmitAsync
 -> SpcEvaluationService.Evaluate
 -> 保存 SpcTest / SpcStandardPartTest / SpcTestResult
 -> 更新 MachineTemperatureStatus / MachineSpcStatus
 -> MachineSpcService.GetAsync 查询当前状态
```

也就是说，不同来源的数据最终都会被转换成统一的 `TestInput`，然后进入同一个 SPC 提交流程。

---

## 4. 第一层：实体模型

文件：

- `SPCStandard/Models/Entities.cs`

先理解系统保存了哪些核心对象。

### 4.1 机台相关

重点类：

```csharp
Machine
MachineTestNest
TestNestTemperature
MachineTemperatureStatus
MachineSpcStatus
```

含义：

```plaintext
Machine                  机台
MachineTestNest           机台载台，例如 LeftA、LeftB、RightA、RightB
TestNestTemperature       某个载台支持的温度
MachineTemperatureStatus  某个机台、某个载台、某个温度的 SPC 状态
MachineSpcStatus          机台整体 SPC 状态
```

业务理解：

- 一个机台可以有多个载台。
- 每个载台可以配置多个温度。
- 每个载台、每个温度都有独立 SPC 状态。
- 机台整体状态由全部启用载台温度共同决定。

---

### 4.2 标准件和规则相关

重点类：

```csharp
StandardPart
SpcTestItem
StandardPartRuleItem
```

含义：

```plaintext
StandardPart           标准件
SpcTestItem            测试项目
StandardPartRuleItem   标准件在某温度下，某测试项目的上下限规则
```

可以理解为：

```plaintext
标准件 + 温度 + 测试项目 => Lower / Upper
```

例如：

```plaintext
标准件 A
  25℃
	电压: Lower=1.0, Upper=1.2
	电流: Lower=0.5, Upper=0.8
```

---

### 4.3 测试记录相关

重点类：

```csharp
SpcTest
SpcStandardPartTest
SpcTestResult
```

层级关系：

```plaintext
SpcTest                     一次上传
 └─ SpcStandardPartTest      某颗标准件在某载台某温度的测试
	 └─ SpcTestResult        每个测试项目的判定结果
```

建议重点理解这三个对象之间的关系。

---

## 5. 第二层：统一输入模型

文件：

- `SPCStandard/Services/SpcEvaluationService.cs`

里面定义了三个输入模型：

```csharp
public record ItemInput(string ItemName, decimal? Value);
public record PartInput(string PartName, List<ItemInput> Results, decimal Temperature = 25, string TestNest = "");
public record TestInput(string MachineName, string RequestId, List<PartInput> StandardParts, DateTimeOffset? TestedAt = null);
```

它们是所有上传数据的统一格式。

层级关系：

```plaintext
TestInput
 ├─ MachineName
 ├─ RequestId
 ├─ TestedAt
 └─ StandardParts: List<PartInput>
	 ├─ PartName
	 ├─ Temperature
	 ├─ TestNest
	 └─ Results: List<ItemInput>
		 ├─ ItemName
		 └─ Value
```

不管来源是 CSV、XLSX 还是 XML，最终都要变成 `TestInput`。

---

## 6. 第三层：数据来源处理

SPCStandard 目前主要有三种数据入口。

---

### 6.1 网页/API 上传 CSV 或 XLSX

相关文件：

- `SPCStandard/Controllers/Api/UploadController.cs`
- `SPCStandard/Services/FileImportService.cs`

流程：

```plaintext
用户上传 CSV/XLSX
 -> UploadController.Upload
 -> FileImportService.ReadAsync
 -> FileImportService.Parse
 -> SpcTestService.SubmitAsync
```

`UploadController` 很薄，只负责接收请求：

```csharp
var upload = await imports.ReadAsync(file, machineName, requestId, ct, temperature, testNest);
var result = await tests.SubmitAsync(upload.Input, ...);
```

真正解析文件的是：

```csharp
FileImportService.ReadAsync
FileImportService.Parse
```

重点理解：

- 只支持 UTF-8 CSV 和 XLSX。
- 不支持 XLS 或含宏工作簿。
- 文件大小有限制。
- 必须有标准件名称。
- 新上传必须有 TestNest。
- 温度会被校验。
- 解析后转换成 `TestInput`。

---

### 6.2 XML 文件解析

相关文件：

- `SPCStandard/Services/XmlImportService.cs`

核心方法：

```csharp
ParseAsync(byte[] raw, string requestId, CancellationToken ct = default)
```

XML 解析规则：

```plaintext
根元素必须是 Results
每个 XML 必须包含一个 Result
必须包含一个 Header
Lotnumber 必须是 SPC
Teststation 匹配机台名称
Serialnumber 匹配标准件名称
HeaderMisc 中必须包含唯一 TestNest
TestStep 上必须有 Temperature
Data Name 精确匹配已配置规则
endDateTime 作为测试完成时间
```

解析后也返回：

```csharp
TestInput
```

因此 XML 最终也会进入：

```csharp
SpcTestService.SubmitAsync
```

---

### 6.3 UNC 目录自动采集 XML

相关文件：

- `SPCStandard/Services/XmlCollectionService.cs`

包含两部分：

```csharp
XmlCollectionWorker
XmlCollectionService
```

后台任务：

```plaintext
XmlCollectionWorker 每 10 秒扫描一次 UNC 目录
```

处理流程：

```plaintext
扫描 *.xml
 -> 判断文件是否稳定
 -> XmlCollectionService.ProcessAsync
 -> 计算文件 hash 防重复
 -> XmlImportService.ParseAsync
 -> SpcTestService.SubmitAsync
 -> 成功归档到 Success
 -> 失败归档到 Failed
```

注意：

- 只扫描配置目录顶层。
- 不递归子目录。
- 成功和失败都会归档。
- 通过文件 hash 防止重复处理。

---

## 7. 第四层：SPC 判定逻辑

最核心文件：

- `SPCStandard/Services/SpcEvaluationService.cs`

---

### 7.1 单个测试项目判定

核心逻辑：

```csharp
var pass = actual.HasValue && actual.Value >= r.Lower && actual.Value <= r.Upper;
```

含义：

```plaintext
有值，并且实测值在上下限范围内 => Pass
否则 => Fail
```

失败原因可能是：

```plaintext
缺失必测值
超出上下限
```

---

### 7.2 单颗标准件判定

方法：

```csharp
PartResult(...)
```

逻辑：

```plaintext
该标准件所有测试项目都 Pass => 标准件 Pass
任一测试项目 Fail => 标准件 Fail
```

对应代码：

```csharp
items.Count > 0 && items.All(x => x.Result == SpcStatus.Pass)
```

---

### 7.3 同一载台同一温度汇总

方法：

```csharp
Overall(...)
```

逻辑：

```plaintext
同一载台、同一温度下：
	任意一颗标准件 Pass => Pass
	全部标准件 Fail => Fail
```

对应代码：

```csharp
parts.Any(x => x == SpcStatus.Pass) ? SpcStatus.Pass : SpcStatus.Fail
```

这是理解业务规则的关键。

---

## 8. 第五层：一次上传如何落库并更新状态

文件：

- `SPCStandard/Services/SpcTestService.cs`

核心方法：

```csharp
SubmitAsync(...)
```

这是整个 SPC 业务的主干。

---

### 8.1 提交前校验

主要校验：

```plaintext
机台名必填
RequestId 必填
标准件数量必须在范围内
新上传必须提供 TestNest
标准件名和项目名不能为空
同载台同温度不能重复标准件
文件大小不能超限
```

---

### 8.2 查找机台

代码逻辑：

```csharp
var machine = await db.Machines
	.Include(x => x.TestNests)
	.ThenInclude(x => x.Temperatures)
	.SingleOrDefaultAsync(x => x.Name == canonical.MachineName, ct);
```

含义：

```plaintext
上传数据中的 MachineName 必须匹配数据库中的机台名称。
```

如果找不到或机台停用，会报错。

---

### 8.3 查找标准件和规则

代码逻辑：

```csharp
var part = await db.Parts.SingleOrDefaultAsync(x => x.Name == partInput.PartName, ct);
var rules = await db.RuleItems
	.Include(x => x.TestItem)
	.Where(x => x.StandardPartId == part.Id && x.Temperature == partInput.Temperature)
	.ToListAsync(ct);
```

含义：

```plaintext
标准件必须存在并处于启用状态。
标准件在当前温度下必须配置至少一个规则项目。
```

---

### 8.4 调用判定服务

代码逻辑：

```csharp
var results = evaluator.Evaluate(...);
```

它会生成每个测试项目的结果：

```plaintext
SpcTestResult
```

然后生成每颗标准件结果：

```csharp
Result = SpcEvaluationService.PartResult(results)
```

---

### 8.5 按载台和温度汇总

代码逻辑：

```csharp
var temperatureResults = test.Parts
	.GroupBy(x => (TestNestId: x.TestNestId!.Value, x.Temperature))
	.ToDictionary(g => g.Key, g => SpcEvaluationService.Overall(g.Select(x => x.Result)));
```

含义：

```plaintext
同一个载台 + 同一个温度是一组。
每组中任意标准件 Pass，则该组 Pass。
```

---

### 8.6 本次上传整体结果

代码逻辑：

```csharp
test.Result = temperatureResults.Values.All(x => x == SpcStatus.Pass)
	? SpcStatus.Pass
	: SpcStatus.Fail;
```

含义：

```plaintext
本次上传涉及到的所有载台温度都 Pass => 本次上传 Pass
否则 => 本次上传 Fail
```

---

### 8.7 有效期

代码逻辑：

```csharp
test.ExpireAt = test.Result == SpcStatus.Pass
	? effective.AddMinutes(validity)
	: null;
```

含义：

```plaintext
只有 Pass 才有有效期。
Fail 没有有效期。
```

对于 XML：

```plaintext
effective = XML 的 endDateTime
```

对于 CSV/XLSX/API 上传：

```plaintext
effective = 服务器接收时间
```

---

### 8.8 更新机台温度状态

`SubmitAsync` 会更新：

```csharp
MachineTemperatureStatus
```

维度是：

```plaintext
MachineId + TestNestId + Temperature
```

也就是每个机台、每个载台、每个温度都有独立状态。

---

### 8.9 重新计算机台整体状态

代码逻辑：

```csharp
TemperatureRules.Recalculate(...)
```

作用：

```plaintext
根据机台要求的全部启用载台温度，重新计算 MachineSpcStatus。
```

建议后续重点阅读：

- `SPCStandard/Services/TemperatureRules.cs`

---

## 9. 第六层：机台状态查询

文件：

- `SPCStandard/Services/MachineSpcService.cs`

核心方法：

```csharp
GetAsync(...)
```

它负责给页面/API 提供机台当前 SPC 状态。

---

### 9.1 查询时实时判断过期

核心方法：

```csharp
Effective(...)
```

代码：

```csharp
stored == SpcStatus.Pass && (!expiry.HasValue || now >= expiry.Value)
	? SpcStatus.Expired
	: stored;
```

含义：

```plaintext
数据库里是 Pass，但已经超过有效期 => 查询时显示 Expired
否则显示数据库里的状态
```

所以要注意：

```plaintext
过期不仅依赖后台任务，查询时也会实时判断。
```

---

### 9.2 后台过期同步

文件：

- `SPCStandard/Services/MachineSpcService.cs`

类：

```csharp
ExpirationWorker
```

作用：

```plaintext
每 30 秒检查一次已经过期的 Pass 状态，并更新为 Expired。
```

---

## 10. 第七层：页面和 API 怎么参与

Razor Pages 页面一般用于人操作和查看。

API Controller 一般用于程序上传或查询。

重点入口：

```plaintext
SPCStandard/Pages/Upload.cshtml.cs        网页上传入口
SPCStandard/Pages/XmlCollection.cshtml.cs XML 自动采集配置页面
SPCStandard/Pages/Rules.cshtml.cs         规则配置页面
SPCStandard/Pages/Index.cshtml.cs         首页/机台状态展示
SPCStandard/Pages/Test.cshtml.cs          测试详情展示
```

API 入口：

```plaintext
SPCStandard/Controllers/Api/UploadController.cs
SPCStandard/Controllers/Api/SpcTestsController.cs
```

对于初学者，可以这样理解：

```plaintext
页面/API 负责接收用户操作
Service 负责业务逻辑
DbContext 负责数据库读写
Entities 负责定义数据结构
```

---

## 11. 推荐调试路线

如果想边运行边看，可以按下面方式打断点。

### 11.1 上传 CSV/XLSX 时

断点顺序：

```plaintext
UploadController.Upload
FileImportService.ReadAsync
FileImportService.Parse
SpcTestService.SubmitAsync
SpcEvaluationService.Evaluate
TemperatureRules.Recalculate
MachineSpcService.GetAsync
```

### 11.2 自动采集 XML 时

断点顺序：

```plaintext
XmlCollectionWorker.ScanAsync
XmlCollectionService.ProcessAsync
XmlImportService.ParseAsync
SpcTestService.SubmitAsync
SpcEvaluationService.Evaluate
TemperatureRules.Recalculate
```

### 11.3 查看机台状态时

断点顺序：

```plaintext
MachineSpcService.GetAsync
MachineSpcService.Effective
```

---

## 12. 最重要的业务规则总结

### 12.1 单个测试项目

```plaintext
有值，并且 Lower <= Value <= Upper => Pass
否则 => Fail
```

### 12.2 单颗标准件

```plaintext
所有测试项目 Pass => Pass
任一测试项目 Fail => Fail
```

### 12.3 同一载台同一温度

```plaintext
任意一颗标准件 Pass => Pass
全部标准件 Fail => Fail
```

### 12.4 一次上传

```plaintext
本次上传涉及的所有载台温度都 Pass => Pass
否则 => Fail
```

### 12.5 机台当前状态

```plaintext
全部启用载台温度都 Pass 且未过期 => Pass
任一必需载台温度 Fail => Fail
Pass 超过有效期 => Expired
没有启用载台温度 => Exempt
从未测试 => NotTested
```

---

## 13. 初学者暂时可以先不深入的内容

第一遍阅读时可以先跳过：

```plaintext
Identity 登录和角色权限细节
DataProtection 密钥保护
Antiforgery 防伪令牌
EF Core Migration 迁移文件
Razor Pages 前端样式
日志实现细节
数据库并发写入协调细节
```

这些不是理解 SPC 主业务的第一优先级。

---

## 14. 建议学习目标

### 第一阶段：看懂数据流

目标：能说清楚：

```plaintext
XML/CSV/XLSX 如何变成 TestInput。
```

### 第二阶段：看懂判定逻辑

目标：能说清楚：

```plaintext
项目、标准件、载台温度、机台分别怎么 Pass/Fail。
```

### 第三阶段：看懂状态更新

目标：能说清楚：

```plaintext
一次上传如何更新 MachineTemperatureStatus 和 MachineSpcStatus。
```

### 第四阶段：看懂页面/API

目标：能说清楚：

```plaintext
页面和 API 如何调用服务，服务如何读写数据库。
```

---

## 15. 一句话记忆

SPCStandard 的核心可以记成：

```plaintext
数据进来先统一成 TestInput，
再按规则上下限判项目，
项目汇总成标准件，
标准件汇总成载台温度，
载台温度汇总成机台状态。
```
