# SPC Standard Management

基于 .NET 10、Razor Pages、Identity、EF Core 和 SQLite 的单现场 SPC 标准件管理系统。

## 已实现

- 客户/现场/机台、标准件批次及台账、资料编辑、报废与更换记录。
- 每颗标准件每数值温度独立规则，项目和限值直接保存生效；机台可继续添加85、100、-40等温度。
- JSON、CSV长表/宽表、XLSX提交，TestNest必填；XML共享目录自动采集、逐项判定和历史快照。
- 机台看板、倒计时、历史筛选、标准件履历和审计。
- Admin、Engineer、Operator；登录、退出、个人改密、账号角色管理、停用/解锁/重置密码。
- SQLite受控迁移、一致性备份、幂等和事务、后台到期同步及读取实时校验。

**机台默认LeftA、LeftB、RightA、RightB四个载台，支持追加、编辑和禁用。每载台独立配置温度；所有启用载台的启用温度PASS机台才PASS。** 每个载台温度任一标准件完整通过即可；禁用不检查，全禁用为Exempt。允许分次上传，所有必测组合都有新PASS才续期；补测恢复沿用原截止时间。报废、换件、修改规则不撤销未过期PASS。

## 首次运行

需要 .NET 10 SDK。所有命令从解决方案根目录执行。

1. 还原与构建：`dotnet build SPCStandard.slnx`。
2. 在Visual Studio中F5启动，或执行 `dotnet run --project SPCStandard`。全新空数据库会自动创建结构。
3. 在服务器本机用 `localhost` 或回环地址打开网站，首页会进入“首次运行设置”。填写管理员用户名、密码、确认密码和全局SPC PASS有效期（1到525600分钟）。密码至少12位，含大小写字母、数字和符号。
4. 提交成功后进入登录页，使用刚创建的管理员登录。应用默认数据库位于 `SPCStandard/App_Data/spc.db`，没有内置账号或密码。

初始化网页仅允许本机直连访问；未完成设置时业务页面和API不可用。已有用户、全局设置或初始化审计记录时，初始化入口关闭，不提供公开注册。请先完成初始化再向其他机器开放服务，不要通过反向代理公开 `/Setup`。

### 可选：命令行初始化

不使用网页时，仍可在本机PowerShell安全输入初始化配置（不要将密码写入appsettings或版本库）：

```powershell
$env:Bootstrap__UserName = Read-Host '初始管理员用户名'
$secret = Read-Host '初始密码（至少12位，含大小写、数字和符号）' -AsSecureString
$env:Bootstrap__Password = [System.Net.NetworkCredential]::new('', $secret).Password
$env:Bootstrap__ValidityMinutes = Read-Host '全局PASS有效时长（分钟，1到525600）'
try { dotnet run --project SPCStandard -- --initialize }
finally { Remove-Item Env:Bootstrap__Password, Env:Bootstrap__UserName, Env:Bootstrap__ValidityMinutes -ErrorAction SilentlyContinue; $secret.Dispose() }
```

确认初始化命令退出成功后，再正常启动应用。`--initialize` 建库迁移并创建角色、管理员、全局时长，已初始化时拒绝重复执行。初始化失败时请检查具体错误，不要删除已有现场数据库。

**已有数据库不自动升级**：兼容当前初始结构的后续迁移需备份后显式执行 `dotnet run --project SPCStandard -- --migrate`。旧业务结构数据库与当前新基线不兼容，不能原地升级，请先完整归档再建立空库。初始化与正常运行必须使用同一连接串和内容根目录。

## 首次业务配置顺序

1. “基础资料”创建客户 → 现场 → 机台；初始温度复制给默认四载台，之后分别编辑各载台名称、开关和温度，可追加载台及其他温度。
2. 创建批次 → 标准件；六类资料只填写名称，同类名称唯一，导入/API按名称匹配。
3. 创建“阈值电流”“工作电流”等项目和单位（也可直接使用ITH、IOP作为名称）。
4. “标准件规则”下拉选择标准件和温度 → 添加必测项目及独立上下限 → 保存，立即生效。
5. 手动上传使用含TestNest的新模板；自动采集在“XML采集”配置UNC目录并启用。服务账号须有共享目录读取、移动和创建子目录权限，不能使用仅当前登录用户可见的映射盘。
6. 在结果详情检查逐项结果，在看板检查机台状态；普通操作员不可编辑规则。

模板数值不是系统自动生成的限值。网页没有手动指定PASS的功能，所有结果由服务端判定。

测试项目支持全局移除/停用，或从某颗标准件的规则中直接移除。移除最后一项时该标准件监控暂停，添加并保存项目后即可用于新测试；历史数据与未过期PASS保留。

## 当前数据库基线

当前使用DirectRulesSchema初始结构：规则项目直接归属标准件；测试结果独立保存当时的名称、单位、目标值和上下限。

TestNestsAndXmlCollection增量迁移为现有机台创建四载台并复制原温度开关，保留所有测试历史、原始数据及历史期限；清除旧无载台的当前资格，升级后需重新测试。采集默认关闭。停止应用、备份后执行`dotnet run --project SPCStandard -- --migrate`，不要重建空库或重新初始化。详见[载台与XML导入契约](docs/API与导入说明.md)。

## 测试与发布

- `dotnet test SPCStandard.slnx`；也可在Visual Studio测试资源管理器运行 `SPCStandard.Tests`。
- `dotnet publish SPCStandard/SPCStandard.csproj -c Release -o .artifacts/publish`。
- 自动化测试覆盖当前规则直接保存、独立限值、历史快照保护、项目移除/恢复、并发、名称匹配、HTTP权限/防伪和首次设置。

## 文档

- [部署、备份与恢复](docs/部署与运维.md)
- [接口与导入契约](docs/API与导入说明.md)
- [规则与数据设计](docs/规则与数据设计.md)

## 范围边界

单实例、本地磁盘SQLite；不提供客户账号隔离、设备专用凭据或设备停机联锁。浏览器FAIL提示不等于设备已停机。现场IIS、真实设备文件兼容性及目标并发规模仍需现场验收。
