# SPCStandard 开发修改指南

本文档面向后续需要修改、排查或扩展 SPCStandard 的开发者。

和 `SPCStandard学习指南.md` 的区别：

- 学习指南：帮助你按层次读懂系统。
- 开发修改指南：告诉你改某个流程时应该看哪些代码、理解哪些规则、在哪里下手、扩展时要注意什么。

---

## 1. 总体修改地图

SPCStandard 的核心开发主线可以概括为：

```plaintext
页面/API/后台任务
 -> Service 业务服务
 -> SpcDbContext 数据库
 -> Entities 实体模型
```

最重要的主流程是：

```plaintext
数据来源
 -> 转成 TestInput
 -> SpcTestService.SubmitAsync
 -> SpcEvaluationService.Evaluate
 -> 保存历史测试记录
 -> 更新载台温度状态
 -> TemperatureRules.Recalculate 重算整机状态
 -> MachineSpcService.GetAsync 查询展示
```

常见修改对应文件：

| 修改目标 | 优先查看文件 |
| --- | --- |
| 改 CSV/XLSX 模板或解析 | `Services/FileImportService.cs`、`Pages/Upload.cshtml.cs` |
| 改 XML 字段解析 | `Services/XmlImportService.cs` |
| 改 XML 自动采集目录逻辑 | `Services/XmlCollectionService.cs`、`Pages/XmlCollection.cshtml.cs` |
| 改 SPC 项目判定 | `Services/SpcEvaluationService.cs` |
| 改一次上传如何影响状态 | `Services/SpcTestService.cs` |
| 改整机 Pass/Fail/Expired 规则 | `Services/TemperatureRules.cs` |
| 改首页状态展示数据 | `Services/MachineSpcService.cs`、`Pages/Index.cshtml.cs` |
| 改规则配置 | `Services/RuleService.cs`、`Pages/Rules.cshtml.cs` |
| 改资产/机台/载台配置 | `Services/AssetService.cs`、`Pages/Assets.cshtml.cs` |
| 改历史查询 | `Services/TestQueries.cs`、`Controllers/Api/SpcTestsController.cs` |
| 改数据库结构 | `Models/Entities.cs`、`Data/SpcDbContext.cs`、Migrations |
| 改权限入口 | `Program.cs`、各 `PageModel` / Controller 的 `[Authorize]` |

---

## 2. 修改前先判断：这是页面问题、解析问题、判定问题，还是状态问题

排查或开发前，先把需求归类。

### 2.1 页面问题

表现：

```plaintext
页面字段不够
按钮行为不对
列表展示不对
表单提交参数不对
```

优先看：

```plaintext
SPCStandard/Pages/*.cshtml
SPCStandard/Pages/*.cshtml.cs
```

Razor Pages 中：

- `.cshtml` 是页面 HTML 和表单。
- `.cshtml.cs` 是页面后台逻辑，也叫 PageModel。

例如上传页面：

```plaintext
Pages/Upload.cshtml       页面表单
Pages/Upload.cshtml.cs    OnGetAsync / OnPostAsync / 模板下载
```

---

### 2.2 数据解析问题

表现：

```plaintext
CSV/XLSX 上传报格式错
XML 字段识别不到
机台名或标准件名匹配不上
温度或载台解析不对
```

优先看：

```plaintext
Services/FileImportService.cs
Services/XmlImportService.cs
```

关键点：

- CSV/XLSX 最终返回 `TestInput`。
- XML 最终也返回 `TestInput`。
- 后续判定逻辑不直接关心原始文件格式。

---

### 2.3 判定问题

表现：

```plaintext
明明数值在范围内却 Fail
缺值时行为不符合预期
多颗标准件汇总结果不符合预期
```

优先看：

```plaintext
Services/SpcEvaluationService.cs
Services/SpcTestService.cs
Services/TemperatureRules.cs
```

分工：

```plaintext
SpcEvaluationService      项目和标准件级判定
SpcTestService            一次上传如何分组、落库、更新载台温度状态
TemperatureRules          全部载台温度如何汇总成整机状态
```

---

### 2.4 当前状态展示问题

表现：

```plaintext
首页状态不对
过期状态不对
NG 项目展示不对
某个载台温度状态没显示
```

优先看：

```plaintext
Services/MachineSpcService.cs
Pages/Index.cshtml.cs
Pages/Test.cshtml.cs
```

注意：

```plaintext
历史测试结果 SpcTest.Result 不等于机台当前状态。
```

历史记录表示当时那次上传结果；当前状态还要考虑：

- 最新状态
- 载台温度配置
- 有效期
- 是否过期
- 是否启用

---

## 3. 实体模型和数据库怎么理解、怎么改

核心文件：

```plaintext
Models/Entities.cs
Data/SpcDbContext.cs
```

---

### 3.1 `Entities.cs` 负责定义“系统存什么”

常见实体分组：

```plaintext
基础资料：Customer / Site / Machine
机台配置：MachineTestNest / TestNestTemperature / MachineTemperature
标准件配置：StandardPartBatch / StandardPart / SpcTestItem / StandardPartRuleItem
测试历史：SpcTest / SpcStandardPartTest / SpcTestResult / TestUploadArtifact
当前状态：MachineSpcStatus / MachineTemperatureStatus
XML采集：XmlCollectionSettings / XmlCollectionRecord
审计：AuditLog
```

修改建议：

| 需求 | 修改方式 |
| --- | --- |
| 新增字段，例如机台备注 | 在对应实体加属性，再改页面、服务、迁移 |
| 新增一种状态 | 改 `SpcStatus` 或 `PartStatus`，同时检查所有 switch/判断 |
| 新增测试记录字段 | 改 `SpcTest` 或子表，同时改保存和展示 |
| 新增 XML 采集记录字段 | 改 `XmlCollectionRecord`，同时改 `XmlCollectionService` |

---

### 3.2 `SpcDbContext.cs` 负责定义“数据库关系和约束”

重点逻辑：

```csharp
OnModelCreating(ModelBuilder b)
```

里面定义了：

- 唯一索引
- 外键关系
- 主键
- 检查约束
- 删除行为
- 并发 token

重要约束：

```plaintext
Machine.Name 唯一
StandardPart.Name 唯一
SpcTestItem.Name 唯一
StandardPartRuleItem: StandardPartId + Temperature + TestItemId 唯一
SpcTest: Actor + RequestId 唯一
XmlCollectionRecord.ContentHash 唯一
MachineSpcStatus.MachineId 是主键
MachineTemperatureStatus.TestNestId + Temperature 是主键
```

特别注意：

```csharp
GuardHistory()
```

它限制：

```plaintext
业务历史和资产不允许物理删除
测试历史、上传附件、审计、替换记录不允许修改
```

因此如果你想“修历史数据”，不能直接改 `SpcTest`、`SpcTestResult` 这类历史表。应考虑：

- 重新上传一条新记录
- 增加修正记录表
- 增加作废/撤销机制

不要直接绕过 `GuardHistory()`。

---

## 4. 资产配置流程怎么改

相关文件：

```plaintext
Pages/Assets.cshtml.cs
Services/AssetService.cs
Services/TemperatureRules.cs
Models/Entities.cs
Data/SpcDbContext.cs
```

---

### 4.1 页面入口

`AssetsModel` 负责资产配置页面后台逻辑：

```plaintext
OnGetAsync                       加载机台、批次、标准件、项目、替换记录
OnPostAsync                      新增机台/批次/标准件/项目
OnPostEditMachineAsync           编辑机台名称、产线、启用状态、温度
OnPostTestNestAsync              编辑或新增载台
OnPostItemAsync                  启用/停用测试项目
OnPostMachineAsync               启用/停用机台
OnPostTemperaturesAsync          修改机台温度
OnPostEditAsync                  修改通用基础资料
OnPostRetireAsync                标准件报废/停用/替换
```

页面本身不要写复杂业务，复杂业务在 `AssetService`。

---

### 4.2 新增机台时发生什么

代码位置：

```plaintext
AssetService.CreateAsync
```

当 `kind == "Machine"` 时：

```plaintext
创建默认现场
创建机台
配置温度
默认创建 LeftA、LeftB、RightA、RightB 四个载台
为每个载台复制机台温度
创建 MachineSpcStatus
```

如果你要改默认载台名称：

```csharp
foreach (var nestName in new[] { "LeftA", "LeftB", "RightA", "RightB" })
```

改这里。

注意：

- 改默认载台只影响新建机台。
- 已有机台不会自动改。
- 已有机台要通过 `SaveTestNestAsync` 或数据迁移处理。

---

### 4.3 修改机台温度或载台时发生什么

代码位置：

```plaintext
AssetService.EditMachineAsync
AssetService.SetTemperaturesAsync
AssetService.SaveTestNestAsync
TemperatureRules.Recalculate
```

逻辑：

```plaintext
修改启用温度或载台后
 -> 重新计算 RequiredPairs
 -> 如果要求的载台温度集合变化
 -> TemperatureRules.Recalculate(..., allowRenew: false)
```

`allowRenew: false` 的含义：

```plaintext
改配置可以复用旧结果，但不能让旧结果重新起算有效期。
```

扩展建议：

| 需求 | 修改位置 |
| --- | --- |
| 每台机台默认温度变更 | `Assets.cshtml.cs` 默认参数、`AssetService.CreateAsync` |
| 每载台最多温度数变更 | `AssetService.SaveTestNestAsync` |
| 每机最多载台数变更 | `AssetService.SaveTestNestAsync` |
| 温度合法范围变更 | `TemperatureRules.Validate` |
| 配置变化后强制状态变 NotTested | `TemperatureRules.Recalculate` 或调用处策略 |

---

### 4.4 标准件报废/替换怎么理解

代码位置：

```plaintext
AssetService.RetireAsync
```

当前逻辑：

```plaintext
只能停用 Active 标准件
可指定替换标准件
替换件必须是另一颗 Active 标准件
替换关系不能形成环
记录 StandardPartReplacement
旧标准件状态改为 Damaged/Retired/Lost/Expired 等
```

重要业务规则：

```plaintext
标准件报废或规则换版不撤销原有未过期 PASS。
```

代码体现：

- 报废只影响后续上传时 `SpcTestService` 检查标准件是否 Active。
- 已有 `MachineTemperatureStatus` 不会因为标准件报废被自动清除。

如果以后要改成“标准件报废后立即使相关机台失效”，需要新增逻辑：

1. 找到该标准件最近参与过的有效状态。
2. 找到相关机台载台温度状态。
3. 更新 `MachineTemperatureStatus` 或新增撤销状态。
4. 调用 `TemperatureRules.Recalculate`。
5. 记录审计。

这属于业务规则变更，不建议只在 `RetireAsync` 简单清状态。

---

## 5. 规则配置流程怎么改

相关文件：

```plaintext
Pages/Rules.cshtml.cs
Services/RuleService.cs
Models/Entities.cs
Services/SpcEvaluationService.cs
```

---

### 5.1 页面入口

`RulesModel` 包含：

```plaintext
OnGetAsync             加载标准件、温度、测试项目、当前规则
OnPostItemAsync        保存某个项目上下限
OnPostRemoveAsync      删除某个规则项目
OnPostSettingsAsync    修改全局有效时长
```

权限：

```csharp
[Authorize(Roles = "Root,Engineer")]
```

也就是说只有 Root 或 Engineer 可以配置规则。

---

### 5.2 保存规则逻辑

代码位置：

```plaintext
RuleService.SaveItemAsync
```

当前规则：

```plaintext
温度必须合法
Lower <= Upper
Target 如果填写，必须在 Lower 和 Upper 之间
标准件必须存在且 Active
测试项目必须存在且 Active
同一标准件 + 温度 + 测试项目唯一
保存审计
```

如果要新增规则字段，例如：

```plaintext
是否必测
判定公式
小数位精度
项目分组
```

需要改：

1. `StandardPartRuleItem` 实体。
2. `SpcDbContext` 约束或默认值。
3. `RuleService.SaveItemAsync` 保存逻辑。
4. `Pages/Rules.cshtml` 页面输入。
5. `Pages/Rules.cshtml.cs` 接收参数。
6. `SpcEvaluationService.Evaluate` 判定逻辑。
7. 测试和迁移。

---

### 5.3 删除规则逻辑

代码位置：

```plaintext
RuleService.RemoveItemAsync
```

当前逻辑：

```plaintext
只删除规则项 StandardPartRuleItem
不修改历史测试记录
不撤销已产生的 PASS 状态
```

这是符合当前业务约束的。

如果以后要求规则删除后立即影响当前状态，需要新增“规则版本”或“状态重算策略”。不要直接改历史记录。

---

### 5.4 全局有效期怎么改

代码位置：

```plaintext
RuleService.SetValidityAsync
SpcTestService.SubmitAsync
TemperatureRules.Recalculate
```

当前逻辑：

```plaintext
有效期范围：1 到 525600 分钟
新上传使用当时的 ValidityMinutes 保存到 SpcTest 和 MachineTemperatureStatus
改全局有效期不回改历史有效期
```

如果要让新有效期立即影响已有 PASS：

- 需要业务确认。
- 要决定是按原测试时间重新计算，还是从修改时间重新计算。
- 需要重算 `MachineTemperatureStatus` 和 `MachineSpcStatus`。

不建议直接改 `SetValidityAsync` 后批量覆盖历史，因为当前设计强调历史不可修改。

---

## 6. CSV/XLSX 上传流程怎么改

相关文件：

```plaintext
Pages/Upload.cshtml.cs
Pages/Upload.cshtml
Services/FileImportService.cs
Services/SpcTestService.cs
```

---

### 6.1 页面上传入口

代码位置：

```plaintext
UploadModel.OnPostAsync
```

流程：

```plaintext
检查是否选择文件
检查 ModelState
FileImportService.ReadAsync
SpcTestService.SubmitAsync
成功后跳转 Test 页面
```

模板下载：

```plaintext
UploadModel.OnGetTemplate
```

如果要改模板列名或示例数据，改这里。

但注意：模板改了以后，解析逻辑也要同步改 `FileImportService.Parse`。

---

### 6.2 文件读取逻辑

代码位置：

```plaintext
FileImportService.ReadAsync
```

当前规则：

```plaintext
文件 1 字节到 4MB
只支持 .csv 和 .xlsx
CSV 使用 UTF-8 严格解码
XLSX 禁止宏、外部链接、公式
最多 10000 行、204 列
读取成功后进入 Parse
```

如果要支持新格式，例如 `.json` 或 `.xml` 上传：

- 不建议直接塞进 `FileImportService`。
- 更清晰的做法是新增 `JsonImportService` 或复用 API JSON 入口。
- 最终仍返回 `TestInput`。

---

### 6.3 CSV/XLSX 解析逻辑

代码位置：

```plaintext
FileImportService.Parse
```

当前支持两种格式。

长表：

```plaintext
MachineName, PartName, TestNest, Temperature, ItemName, Value
```

宽表：

```plaintext
MachineName, PartName, TestNest, Temperature, 项目1, 项目2, 项目3...
```

解析核心：

```plaintext
按 PartName + TestNest + Temperature 分组
每组变成一个 PartInput
每个项目变成 ItemInput
最后返回 TestInput
```

如果要新增固定列，例如：

```plaintext
Operator
LotNo
FixtureId
```

需要考虑：

1. 这些字段是否参与判定。
2. 是否需要保存到数据库。
3. 是否需要显示。
4. 是否要进入 `TestInput`。

如果只是上传备注：

- 可以考虑加到 `SpcTest`。
- `FileImportService.Parse` 解析出来。
- `SpcTestService.SubmitAsync` 保存。

如果参与判定：

- 需要扩展 `PartInput` 或 `ItemInput`。
- 修改 `SpcEvaluationService`。

---

### 6.4 常见修改点

| 需求 | 修改位置 |
| --- | --- |
| 改模板示例 | `UploadModel.OnGetTemplate` |
| 增加允许的文件后缀 | `FileImportService.ReadAsync` |
| 改文件大小限制 | `FileImportService.MaxBytes`、`RequestSizeLimit`、`FormOptions` |
| 改固定列名 | `FileImportService.Parse` |
| 允许缺省 TestNest | `FileImportService.Parse`、`SpcTestService.SubmitAsync` |
| 允许 ConditionName | `FileImportService.Parse` 和后续规则模型 |
| 改温度默认值 | `FileImportService.Parse` 中默认 `25m` |

---

## 7. XML 解析流程怎么改

相关文件：

```plaintext
Services/XmlImportService.cs
Services/XmlCollectionService.cs
Services/SpcTestService.cs
```

---

### 7.1 XML 解析入口

代码位置：

```plaintext
XmlImportService.ParseAsync
```

当前格式要求：

```plaintext
Root: Results
Result: 必须只有一个
Header: 必须只有一个
Header.Lotnumber 必须是 SPC
Header.Teststation -> 机台名称
Header.Serialnumber -> 标准件名称
HeaderMisc Item Description=TestNest -> 载台
Result.endDateTime -> 测试完成时间
TestStep.Temperature -> 温度
Data.Name -> 测试项目名
Data.Value -> 实测值
Data.DataType 必须是 Numeric
```

最终输出：

```plaintext
TestInput(machine, requestId, parts, timestamp)
```

---

### 7.2 XML 的重要业务差异

XML 和 CSV/XLSX 最大差异：

```plaintext
XML 有设备测试完成时间 endDateTime。
CSV/XLSX 使用服务器接收时间。
```

代码位置：

```plaintext
XmlImportService.ParseTime
SpcTestService.SubmitAsync
```

`SpcTestService.SubmitAsync` 中：

```plaintext
source == "XML" 时 effective = input.TestedAt
否则 effective = received
```

影响：

```plaintext
XML 的有效期从 endDateTime 起算。
过期 XML 只保存历史，不覆盖当前状态。
```

相关代码：

```plaintext
if (source == "XML" && effective.AddMinutes(validity) <= now) continue;
```

---

### 7.3 改 XML 字段匹配

| 需求 | 修改位置 |
| --- | --- |
| Lotnumber 不再要求 SPC | `XmlImportService.ParseAsync` |
| Teststation 改成别的字段 | `XmlImportService.ParseAsync` |
| Serialnumber 改成标准件 Code 匹配 | `XmlImportService.ParseAsync` 查询 partId 的地方，`SpcTestService` 标准件匹配也要同步 |
| TestNest 来源变化 | `XmlImportService.ParseAsync` 读取 HeaderMisc 的地方 |
| Data Name 需要模糊匹配 | `XmlImportService.ParseAsync` 和规则匹配逻辑，谨慎修改 |
| DataType 允许非 Numeric | `XmlImportService.ParseAsync` 和 `SpcEvaluationService` |
| 一个 XML 允许多个 Result | `XmlImportService.ParseAsync` 的 records 检查，需要决定返回多个 TestInput 还是合并 |

注意：

```plaintext
Data Name 当前是精确匹配规则项目名称。
```

如果改成模糊匹配或映射表，建议新增一张映射表，不要直接在解析里写大量 if/else。

---

## 8. JSON API 上传流程怎么改

相关文件：

```plaintext
Controllers/Api/SpcTestsController.cs
Services/SpcTestService.cs
Services/OffsetTimeConverter.cs
```

---

### 8.1 JSON 上传入口

代码位置：

```plaintext
SpcTestsController.Submit
```

流程：

```plaintext
读取 Request.Body
限制 1MB
RejectDuplicates 拒绝重复 JSON 字段
反序列化 TestInput
调用 SpcTestService.SubmitAsync
返回 TestDetails
```

当前 JSON 字段使用 Web 默认命名风格，也就是小驼峰：

```json
{
  "machineName": "测试机一",
  "requestId": "abc",
  "standardParts": [
	{
	  "partName": "标准件一",
	  "temperature": 25,
	  "testNest": "LeftA",
	  "results": [
		{ "itemName": "阈值电流", "value": 10.12 }
	  ]
	}
  ],
  "testedAt": "2026-01-01T08:00:00+08:00"
}
```

---

### 8.2 时间字段要求

代码位置：

```plaintext
OffsetTimeConverter.cs
```

要求：

```plaintext
DateTimeOffset 字符串必须带 Z 或 +08:00 这种时区偏移。
```

如果外部设备传本地时间不带时区：

- 不建议直接放宽。
- 应明确设备时区来源。
- 可以新增配置项指定默认时区。

---

### 8.3 修改 JSON 入参

如果要新增字段：

1. 如果字段只是请求附加信息：扩展 `TestInput` 或新增专门 DTO。
2. 如果要保存：扩展 `SpcTest` 或子实体。
3. 如果要判定：扩展 `SpcEvaluationService`。
4. 同步测试和 API 文档。

注意：

```plaintext
SpcTestsController 使用 UnmappedMemberHandling.Disallow。
```

也就是说，JSON 多传未知字段会报错。

如果要允许兼容旧/新字段，需要调整反序列化选项或自定义 DTO。

---

## 9. 一次上传提交和状态更新怎么改

核心文件：

```plaintext
Services/SpcTestService.cs
```

核心方法：

```plaintext
SubmitAsync
```

这是全系统最重要的业务流程。

---

### 9.1 当前 SubmitAsync 流程

```plaintext
1. 捕获接收时间和顺序号
2. 校验 TestInput 基本结构
3. 规范化名称、温度、项目顺序
4. 计算 hash，做 actor + requestId 幂等校验
5. 判断有效时间 effective
6. 进入写锁和事务
7. 查询机台、载台、标准件、规则
8. 调用 SpcEvaluationService.Evaluate
9. 保存 SpcTest、SpcStandardPartTest、SpcTestResult、Artifact
10. 按载台 + 温度汇总 temperatureResults
11. 更新 MachineTemperatureStatus
12. 调用 TemperatureRules.Recalculate 重算 MachineSpcStatus
13. 写审计并提交事务
```

---

### 9.2 幂等逻辑怎么理解

代码：

```plaintext
Actor + RequestId 唯一
PayloadHash 必须一致
```

效果：

```plaintext
同一用户/来源重复提交同一个 requestId 和同一份数据：返回已有记录
同一用户/来源重复提交同一个 requestId 但数据不同：409 冲突
```

相关数据库约束：

```plaintext
SpcTest: Actor + RequestId 唯一
```

如果要改成全局 requestId 唯一：

- 改 `SpcDbContext` 索引。
- 改 `SpcTestService` 查询逻辑。
- 考虑 XML-COLLECTOR 和人工用户的冲突。

---

### 9.3 机台、载台、标准件、规则匹配

当前匹配方式：

```plaintext
Machine.Name == input.MachineName
MachineTestNest.Name == partInput.TestNest
StandardPart.Name == partInput.PartName
StandardPartRuleItem.StandardPartId + Temperature
SpcTestItem.Name == ItemInput.ItemName
```

如果要改成 Code 匹配：

1. 修改输入模型，明确传 Name 还是 Code。
2. 修改 `FileImportService` / `XmlImportService` / JSON DTO。
3. 修改 `SpcTestService` 查询 Machine/Part 的逻辑。
4. 修改 `SpcEvaluationService` 中项目匹配逻辑。
5. 修改页面提示、模板、测试。

不建议只改某一个入口，否则 CSV、XML、JSON 行为会不一致。

---

### 9.4 过期 XML 为什么不覆盖当前状态

代码位置：

```plaintext
SpcTestService.SubmitAsync
```

逻辑：

```plaintext
if XML 的 effective + validity <= 当前服务器时间
	保存历史测试记录
	但不更新 MachineTemperatureStatus
```

原因：

```plaintext
过期 XML 只作为历史证据，不应该把当前机台状态变回旧状态。
```

如果业务要求“过期 XML 也要影响状态”，需要非常谨慎，因为旧文件可能让当前状态倒退。

---

### 9.5 常见修改点

| 需求 | 修改位置 |
| --- | --- |
| 改上传最大标准件数量 | `SpcTestService.SubmitAsync` |
| 改每颗标准件最大项目数 | `SpcTestService.SubmitAsync` |
| 允许不传 TestNest | `SpcTestService.SubmitAsync`，并定义默认载台逻辑 |
| 标准件停用后仍允许上传 | `SpcTestService.SubmitAsync` 标准件状态检查 |
| 改本次上传整体结果规则 | `SpcTestService.SubmitAsync` 的 `test.Result` 计算 |
| 改过期 XML 行为 | `SpcTestService.SubmitAsync` 更新状态前的 continue |
| 新增原始来源类型 | 调用 `SubmitAsync` 的入口和 `source` 处理 |

---

## 10. SPC 判定逻辑怎么改

核心文件：

```plaintext
Services/SpcEvaluationService.cs
```

---

### 10.1 当前判定层级

```plaintext
测试项目 -> 标准件 -> 载台温度 -> 本次上传 -> 整机当前状态
```

对应代码：

| 层级 | 代码位置 |
| --- | --- |
| 测试项目 | `SpcEvaluationService.Evaluate` |
| 标准件 | `SpcEvaluationService.PartResult` |
| 载台温度 | `SpcEvaluationService.Overall`，由 `SpcTestService` 分组调用 |
| 本次上传 | `SpcTestService.SubmitAsync` 中 `test.Result` |
| 整机当前状态 | `TemperatureRules.Recalculate` |

---

### 10.2 单项目判定

当前逻辑：

```plaintext
actual 有值，并且 lower <= actual <= upper => Pass
否则 Fail
```

如果要改成开区间，例如：

```plaintext
lower < actual < upper
```

改：

```plaintext
SpcEvaluationService.Evaluate
```

如果要支持不同项目不同判定方式，例如：

```plaintext
只判上限
只判下限
等于目标值
按百分比误差
按字符串结果
```

建议：

1. 在 `StandardPartRuleItem` 增加判定类型字段。
2. 在规则页面增加配置。
3. 在 `SpcEvaluationService.Evaluate` 按判定类型处理。
4. 保留默认 Lower/Upper 规则。

---

### 10.3 单标准件判定

当前逻辑：

```plaintext
所有项目 Pass => 标准件 Pass
否则 Fail
```

如果要允许某些项目非必测：

- 需要给规则增加 `IsRequired` 字段。
- `Evaluate` 中缺失非必测项目不应 Fail。
- `PartResult` 只统计必测项目。

不要只在 `PartResult` 里忽略 Fail，因为 `SpcTestResult` 的 Fail 原因也会影响 NG 展示。

---

### 10.4 同一载台同一温度判定

当前逻辑：

```plaintext
任意一颗标准件完整 Pass => 该载台温度 Pass
全部标准件 Fail => Fail
```

代码：

```plaintext
SpcEvaluationService.Overall
```

如果要改成“所有标准件都 Pass 才 Pass”，改这里：

```plaintext
parts.All(x => x == SpcStatus.Pass)
```

但要确认业务规则，因为当前设计明确是“任意一颗标准件完整 PASS 即 PASS”。

---

### 10.5 整机当前状态判定

核心文件：

```plaintext
Services/TemperatureRules.cs
```

当前逻辑：

```plaintext
没有 required 载台温度 => Exempt
任一 required 载台温度 Fail => 机台 Fail
任一 required 载台温度没测 => NotTested
全部 required 载台温度 Pass 且未过期 => Pass
任一 required 载台温度过期 => Expired
```

如果要改“Fail 优先级”和“Expired 优先级”，改：

```plaintext
TemperatureRules.Recalculate
```

例如业务要：

```plaintext
有 Fail 但也有 Expired 时显示 Expired
```

就要调整 `Recalculate` 中判断顺序。

当前顺序是：

```plaintext
Fail 优先于 NotTested 和 Expired
```

---

## 11. 当前机台状态查询和展示怎么改

相关文件：

```plaintext
Services/MachineSpcService.cs
Pages/Index.cshtml.cs
Pages/Index.cshtml
Pages/Test.cshtml.cs
```

---

### 11.1 首页数据来源

代码：

```plaintext
IndexModel.OnGetAsync => MachineSpcService.GetAsync
```

`MachineSpcService.GetAsync` 返回：

```plaintext
MachineStatusView
 ├─ MachineId
 ├─ Name
 ├─ Line
 ├─ IsActive
 ├─ Status
 ├─ LastTestId
 ├─ ExpireAt
 ├─ RemainingSeconds
 ├─ Temperatures
 └─ NgItems
```

如果首页要增加字段，例如：

```plaintext
机台 Code
现场 Site
最后接收时间
最后测试时间
载台名称排序规则
```

改：

1. `MachineStatusView` record。
2. `MachineSpcService.GetAsync` 查询和 Select。
3. `Pages/Index.cshtml` 展示。
4. 如 API 也用该数据，同步 Controller。

---

### 11.2 查询时实时过期

代码：

```plaintext
MachineSpcService.Effective
```

当前逻辑：

```plaintext
数据库状态是 Pass，但过了 ExpireAt => 显示 Expired
```

注意：

```plaintext
这意味着即使 ExpirationWorker 还没来得及写库，页面也会显示 Expired。
```

如果你排查“数据库里是 Pass，页面却是 Expired”，这是正常现象。

---

### 11.3 NG 项目展示

代码位置：

```plaintext
MachineSpcService.GetAsync
```

当前只查：

```plaintext
LastTestId 对应测试中的 Fail 项目
```

如果想展示所有当前失败载台温度的 NG 项，而不是 LastTest 的 NG 项，需要重新设计查询：

1. 从 `MachineTemperatureStatus` 找 Fail 的 LastTestId。
2. 按载台温度筛选对应 `SpcStandardPartTest`。
3. 汇总 `SpcTestResult.Fail`。

---

## 12. XML 自动采集怎么改

相关文件：

```plaintext
Pages/XmlCollection.cshtml.cs
Services/XmlCollectionService.cs
Services/XmlImportService.cs
Services/SpcTestService.cs
```

---

### 12.1 配置页面

代码：

```plaintext
XmlCollectionModel.OnGetAsync
XmlCollectionModel.OnPostAsync
XmlCollectionService.ConfigureAsync
```

当前规则：

```plaintext
目录必须是 UNC 路径
例如 \\server\share\spc
不能是 \\?\ 或 \\.\
启用时路径不能为空
```

如果要支持本地目录：

- 改 `XmlCollectionService.ConfigureAsync` 的路径校验。
- 考虑 Windows Service 运行账号权限。
- 文档和页面提示也要改。

---

### 12.2 后台扫描逻辑

代码：

```plaintext
XmlCollectionWorker.ScanAsync
```

当前逻辑：

```plaintext
每 10 秒扫描一次
只扫描顶层 *.xml
文件连续两轮 length 和 LastWriteTimeUtc 一致才处理
```

如果要递归子目录：

```csharp
Directory.GetFiles(settings.DirectoryPath, "*.xml", SearchOption.AllDirectories)
```

但要同步考虑：

- Success/Failed 归档目录会不会被再次扫描。
- 是否跳过 Success/Failed 子目录。
- 文件数量多时性能。

---

### 12.3 处理和归档逻辑

代码：

```plaintext
XmlCollectionService.ProcessAsync
```

流程：

```plaintext
独占打开文件
计算 SHA256 hash
检查大小
查 XmlCollectionRecord 是否已处理
未处理则 ParseAsync + SubmitAsync
记录成功或失败
移动到 Success 或 Failed
更新 XmlCollectionSettings
```

如果文件处理成功但移动失败：

- 下次扫描会再次看到文件。
- 因为 hash 已有记录，不会重复提交测试。
- 会再次尝试归档。

这是当前设计的幂等保护。

---

## 13. 历史查询和详情怎么改

相关文件：

```plaintext
Controllers/Api/SpcTestsController.cs
Services/TestQueries.cs
Pages/Test.cshtml.cs
```

---

### 13.1 API 历史列表

代码：

```plaintext
SpcTestsController.List
TestQueries.Filter
```

当前筛选：

```plaintext
machine
part
result 只允许 Pass 或 Fail
from
to
page
```

如果要新增筛选条件，例如：

```plaintext
source
testNest
temperature
itemName
actor
```

优先改：

```plaintext
TestQueries.Filter
```

然后改：

```plaintext
SpcTestsController.List 参数和 Select 返回
相关页面，如果有页面列表
```

---

### 13.2 测试详情页面

代码：

```plaintext
TestModel.OnGetAsync
```

加载：

```plaintext
SpcTest
 -> Parts
 -> Results
```

同时查询：

```plaintext
MachineSpcService.GetAsync(test.MachineId)
```

所以详情页能同时展示：

```plaintext
这次测试的历史结果
当前机台状态
```

如果你发现两者不同，不一定是 bug，因为当前状态可能被后续上传或过期改变。

---

## 14. 权限和异常处理怎么改

相关文件：

```plaintext
Program.cs
Pages/AppPageModel.cs
各 PageModel / Controller
Services/BusinessException.cs
```

---

### 14.1 页面/API 授权

`Program.cs` 中：

```plaintext
AuthorizeFolder("/")
AllowAnonymousToPage("/Account/Login")
AllowAnonymousToPage("/Setup")
AllowAnonymousToPage("/Error")
```

意思：

```plaintext
默认所有页面都要求登录
登录、初始化、错误页允许匿名
```

部分页面额外要求角色：

```csharp
[Authorize(Roles = "Root,Engineer")]
```

例如：

```plaintext
Rules.cshtml.cs
Assets.cshtml.cs
XmlCollection.cshtml.cs
```

API Controller：

```csharp
[ApiController, Authorize]
```

如果新增页面：

- 默认需要登录。
- 如果是配置页面，建议加角色限制。
- 如果是公开页面，需要在 `Program.cs` 里明确 AllowAnonymous。

---

### 14.2 业务异常

服务中常见：

```csharp
throw new BusinessException("错误信息", 409)
```

`Program.cs` 统一处理：

```plaintext
BusinessException 使用自身状态码
DbUpdateException 返回 409
其他异常返回 500 通用错误
```

开发建议：

- 业务可预期错误用 `BusinessException`。
- 不要把系统异常直接返回给用户。
- API 和页面都走统一异常处理。

---

## 15. 并发、写锁、审计怎么理解

相关文件：

```plaintext
Services/WriteCoordinator.cs
Services/AuditService.cs
各业务 Service
```

虽然本文没有展开这两个文件，但使用方式很明确：

```plaintext
涉及写数据库的重要业务：先 EnterAsync 获取写锁
重要变更：audit.Add 记录审计
```

例如：

```plaintext
RuleService.SaveItemAsync
AssetService.EditMachineAsync
SpcTestService.SubmitAsync
XmlCollectionService.ProcessAsync
```

修改建议：

- 新增会影响状态或配置的写操作，应使用 `WriteCoordinator`。
- 新增重要配置变更，应写 `AuditLog`。
- 不要在没有事务的情况下分多步更新关键状态。

---

## 16. 常见开发场景示例

---

### 16.1 场景：新增一个 SPC 数据来源

例如要支持设备直接推送另一种 JSON 或文本格式。

推荐做法：

1. 新增解析服务，例如 `NewFormatImportService`。
2. 解析原始数据并转换成 `TestInput`。
3. 新增页面或 API 入口。
4. 调用 `SpcTestService.SubmitAsync`。
5. 保存原始数据到 `Artifact`。
6. 增加测试。

不要复制 `SpcTestService` 的判定逻辑。

核心原则：

```plaintext
新来源只负责转 TestInput，判定和状态更新复用 SubmitAsync。
```

---

### 16.2 场景：新增一个测试项目判定方式

例如某项目只需要小于上限。

推荐做法：

1. 在 `StandardPartRuleItem` 增加判定类型字段。
2. 在规则页面增加判定类型选择。
3. `RuleService.SaveItemAsync` 保存并校验。
4. `SpcEvaluationService.Evaluate` 根据判定类型判断。
5. `SpcTestResult.Message` 返回更清晰原因。
6. 数据库迁移和测试。

不要在 `FileImportService` 或 `XmlImportService` 中写判定逻辑。

---

### 16.3 场景：机台状态新增 Warning

需要改：

```plaintext
SpcStatus enum
SpcEvaluationService
SpcTestService
TemperatureRules
MachineSpcService
页面状态颜色
历史筛选 TestQueries
可能的测试断言
```

注意：

```plaintext
状态枚举一旦新增，会影响很多判断。
```

要搜索：

```plaintext
SpcStatus.
switch
Pass
Fail
Expired
NotTested
Exempt
```

---

### 16.4 场景：从 Name 匹配改成 Code 匹配

当前大量逻辑使用 Name：

```plaintext
Machine.Name
StandardPart.Name
SpcTestItem.Name
MachineTestNest.Name
```

涉及：

```plaintext
FileImportService.Parse
XmlImportService.ParseAsync
SpcTestService.SubmitAsync
SpcEvaluationService.Evaluate
页面模板
规则配置页面
测试数据
```

建议不要一次性硬切。

更稳妥做法：

1. 新增输入字段，例如 `MachineCode`。
2. 保留旧 Name 兼容一段时间。
3. 明确优先级：Code 优先还是 Name 优先。
4. 保存历史时仍保存快照名称。
5. 增加错误提示，避免名称/编码混用。

---

### 16.5 场景：规则变更后要立即影响当前状态

当前设计：

```plaintext
规则变更不撤销原有未过期 PASS。
```

如果业务改成规则变更后立即影响状态，需要新增机制：

- 规则版本号
- 每次测试关联规则版本
- 当前状态是否要求最新规则版本
- 规则变更后如何处理旧 PASS

可能涉及文件：

```plaintext
StandardPartRuleItem
SpcTestResult
RuleService
SpcTestService
TemperatureRules
MachineSpcService
```

不建议简单地在 `RuleService.SaveItemAsync` 后把所有状态改 Fail 或 Expired，这会丢失业务语义。

---

### 16.6 场景：想重新计算所有机台状态

当前系统没有通用“全量重算”入口。

如果要做，建议新增维护服务，例如：

```plaintext
MachineStatusRebuildService
```

它应该：

1. 读取每台机台当前启用载台温度。
2. 查找每个载台温度最新有效 `MachineTemperatureStatus` 或从历史推导。
3. 调用 `TemperatureRules.Recalculate`。
4. 记录审计。
5. 使用 `WriteCoordinator` 和事务。

不要直接循环修改 `MachineSpcStatus.Status`，否则容易绕过有效期和载台温度规则。

---

## 17. 修改代码时的推荐顺序

### 17.1 小改动

例如改提示语、改模板示例、增加页面显示字段：

```plaintext
1. 找页面 `.cshtml` / `.cshtml.cs`
2. 找对应 Service
3. 修改
4. 构建
5. 手动验证页面
```

---

### 17.2 中等改动

例如新增上传字段、规则字段、查询条件：

```plaintext
1. 改实体或 DTO
2. 改数据库配置和迁移
3. 改 Service 保存/读取
4. 改页面/API
5. 改测试
6. 构建并跑测试
```

---

### 17.3 大改动

例如改状态规则、改规则版本、改多现场隔离：

```plaintext
1. 先写业务规则文档
2. 标出影响的实体、服务、页面、API、历史数据
3. 设计迁移策略
4. 增加测试覆盖旧行为和新行为
5. 分阶段修改
6. 验证历史数据兼容
```

---

## 18. 最容易踩坑的地方

### 18.1 历史结果和当前状态不是一回事

```plaintext
SpcTest 是历史上传结果。
MachineSpcStatus 是当前机台状态。
MachineTemperatureStatus 是当前载台温度状态。
```

不要看到历史 Pass 就认为当前一定 Pass。

---

### 18.2 XML 的时间不是服务器接收时间

XML 使用：

```plaintext
endDateTime
```

CSV/XLSX/JSON 使用：

```plaintext
服务器接收时间
```

这会影响有效期和是否覆盖当前状态。

---

### 18.3 规则项目名称必须精确匹配

当前 XML `Data Name`、CSV/XLSX `ItemName`、规则里的 `SpcTestItem.Name` 必须一致。

如果名字有空格、大小写、全角半角问题，可能匹配失败。

---

### 18.4 改配置不会自动让旧结果重新起算有效期

配置变化时：

```plaintext
TemperatureRules.Recalculate(..., allowRenew: false)
```

意思是：

```plaintext
可以复用旧结果，但不为旧结果续命。
```

---

### 18.5 GuardHistory 会阻止修改历史

如果你直接修改 `SpcTest`、`SpcTestResult`、`Artifact` 等历史数据，保存时会抛异常。

这是设计，不是 bug。

---

### 18.6 新增字段后要考虑快照

历史记录里保存了：

```plaintext
MachineCode
MachineName
PartCode
PartName
ItemCode
ItemName
Unit
Lower
Upper
Target
Actual
```

这些是当时测试的快照。

如果后续基础资料改名，历史仍应保留当时名称。

新增字段时要判断：

```plaintext
它是当前资料字段，还是测试时快照字段？
```

---

## 19. 推荐断点位置

### 19.1 CSV/XLSX 上传

```plaintext
UploadModel.OnPostAsync
FileImportService.ReadAsync
FileImportService.Parse
SpcTestService.SubmitAsync
SpcEvaluationService.Evaluate
TemperatureRules.Recalculate
MachineSpcService.GetAsync
```

---

### 19.2 XML 自动采集

```plaintext
XmlCollectionWorker.ScanAsync
XmlCollectionService.ProcessAsync
XmlImportService.ParseAsync
SpcTestService.SubmitAsync
SpcEvaluationService.Evaluate
TemperatureRules.Recalculate
```

---

### 19.3 API JSON 上传

```plaintext
SpcTestsController.Submit
SpcTestsController.RejectDuplicates
SpcTestService.SubmitAsync
SpcEvaluationService.Evaluate
TemperatureRules.Recalculate
```

---

### 19.4 首页状态显示

```plaintext
IndexModel.OnGetAsync
MachineSpcService.GetAsync
MachineSpcService.Effective
TemperatureRules.UsableUntil
```

---

### 19.5 规则配置

```plaintext
RulesModel.OnPostItemAsync
RuleService.SaveItemAsync
SpcEvaluationService.Evaluate
```

---

## 20. 修改后建议验证什么

### 20.1 如果改了上传解析

验证：

```plaintext
正确模板能上传
缺列会报正确错误
重复列会报正确错误
温度非法会报错
TestNest 缺失会报错
重复标准件/项目会报错
```

---

### 20.2 如果改了判定逻辑

验证：

```plaintext
值在范围内
值等于下限
值等于上限
值低于下限
值高于上限
值缺失
多颗标准件一颗 Pass
多颗标准件全部 Fail
多个载台温度混合 Pass/Fail
```

---

### 20.3 如果改了状态逻辑

验证：

```plaintext
全部启用载台温度 Pass
任一载台温度 Fail
任一载台温度 NotTested
Pass 到期
无启用载台温度
配置变化后是否复用旧结果
```

---

### 20.4 如果改了 XML 采集

验证：

```plaintext
新 XML 成功处理并归档 Success
非法 XML 归档 Failed
同一 XML 重复出现不重复提交
文件正在写入时不会被提前处理
过期 XML 保存历史但不覆盖状态
```

---

## 21. 最后一条原则

开发时尽量保持这个架构不变：

```plaintext
入口只负责接收数据；
ImportService 只负责解析成 TestInput；
SpcTestService 负责提交、落库和状态更新；
SpcEvaluationService 负责项目/标准件判定；
TemperatureRules 负责整机状态汇总；
MachineSpcService 负责查询展示当前状态。
```

只要这个分层不乱，后续新增数据来源、扩展判定规则、修改页面展示都会比较可控。
