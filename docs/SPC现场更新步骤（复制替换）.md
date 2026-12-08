# SPC 现场更新步骤（复制替换）

适用于服务器上已安装并初始化的 SPC Standard Windows 服务：在开发机发布新版，把发布文件复制到服务器，停服务后覆盖旧程序，迁移现有数据库，再启动服务。

| 项目 | 本文示例 |
| --- | --- |
| Windows 服务名 | `SPCStandard` |
| 现场安装目录 | `C:\SPCStandard` |
| 新版暂存目录 | `C:\SPCDeploy\SPCStandard-site` |
| 默认现场数据库 | `C:\SPCStandard\App_Data\spc.db` |
| 服务器本机访问地址 | `http://localhost:5218` |

现场实际值不同，请替换示例中的对应值。服务器上的命令均使用**管理员 Windows PowerShell（兼容 5.1）**，请在同一个窗口按顺序执行。命令报错就停在当前步骤，排查成功后再继续。

## 1. 在开发机发布新版

在源码根目录执行：

```powershell
$publish = Join-Path (Get-Location) (
    '.artifacts\SPCStandard-site-{0}' -f (Get-Date -Format 'yyyyMMdd-HHmmss')
)
dotnet publish .\SPCStandard\SPCStandard.csproj -c Release -r win-x64 --self-contained true -o $publish
if ($LASTEXITCODE -ne 0) { throw '发布失败。' }
Get-Item (Join-Path $publish 'SPCStandard.exe')
```

这里生成的是 Windows x64 自包含发布包，现场无需另装 .NET 运行时。把**发布输出目录里的所有内容**复制到服务器的 `C:\SPCDeploy\SPCStandard-site`，确认该目录下直接能看到 `SPCStandard.exe`、`SPCStandard.dll`、`wwwroot` 等文件和目录。使用本次发布包即可；不要从旧交付包或 `bin\Debug` 中挑个 EXE 替换。

## 2. 在服务器核对现有实例

```powershell
$service = 'SPCStandard'
$live = 'C:\SPCStandard'
$stage = 'C:\SPCDeploy\SPCStandard-site'
$data = Join-Path $live 'App_Data'
$db = Join-Path $data 'spc.db'
$url = 'http://localhost:5218'
$backup = Join-Path 'C:\SPCBackups' (Get-Date -Format 'yyyyMMdd-HHmmss')

Get-CimInstance Win32_Service -Filter "Name='$service'" |
    Select-Object Name, State, StartName, PathName
Invoke-RestMethod "$url/api/system/version"

foreach ($file in @((Join-Path $live 'SPCStandard.exe'), (Join-Path $stage 'SPCStandard.exe'), $db)) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "找不到文件：$file" }
}
```

- `PathName` 应指向现场安装目录的 `SPCStandard.exe`，版本接口的 `contentRoot` 应与安装目录一致。记下原服务账号 `StartName`，升级时不更换。
- 若现场设置过 `ConnectionStrings:Spc`（或环境变量 `ConnectionStrings__Spc`），**仅看到默认 `spc.db` 存在并不能证明服务在使用它**。先核实实际数据库，将 `$db` 改为实际路径，并确保后续手工执行的备份和迁移使用与服务相同的连接配置。若配置只在服务环境里生效，管理员 PowerShell 不一定能读取；未确认前不要执行迁移。
- 若现场启用 XML 自动采集，安排维护时段，暂停测试机投递，待已有文件处理完再停服务。验收完成后恢复投递。

## 3. 停服务并保留回退材料

```powershell
Stop-Service -Name $service -ErrorAction Stop
(Get-Service -Name $service).WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))
Set-Location -LiteralPath $live -ErrorAction Stop

New-Item -ItemType Directory -Path $backup -ErrorAction Stop | Out-Null
$oldFiles = Join-Path $backup 'program-before-update'
robocopy $live $oldFiles /E /R:2 /W:2 /XJ /XD App_Data
if ($LASTEXITCODE -ge 8) { throw '旧程序和配置备份失败，先不要覆盖程序。' }

$dbBackup = Join-Path $backup 'spc-before-update.db'
.\SPCStandard.exe --backup "--Maintenance:BackupPath=$dbBackup"
if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $dbBackup -PathType Leaf)) {
    throw '数据库备份失败，先不要覆盖程序。'
}
Get-Item -LiteralPath $dbBackup | Select-Object FullName, Length
```

记下备份目录。`--backup` 使用 SQLite 的备份功能并检查备份完整性。备份包含现场数据；旧配置中也可能有 API Key，请将备份留在仅运维人员可访问的位置。

## 4. 将新版发布文件复制到安装目录

两种方式任选一种：

- **资源管理器**：打开新版暂存目录，将**里面的发布文件和目录**复制到 `C:\SPCStandard`，提示冲突时选择替换。复制前排除新版包中的 `App_Data` 和 `appsettings*.json`，保留服务器原有的这两类内容。
- **PowerShell**：用下面的命令批量复制并排除现场数据和配置。

```powershell
robocopy $stage $live /E /R:2 /W:2 /XJ /XD App_Data /XF 'appsettings*.json'
if ($LASTEXITCODE -ge 8) { throw '新版文件复制失败，先不要继续。' }
```

`robocopy` 返回码 `0–7` 不表示复制失败，`8` 及以上需要排查。`App_Data` 里有数据库、日志和登录密钥；`appsettings*.json` 里可能有现场监听地址和接口配置。不要用开发机的这两类内容覆盖现场版本，也不要使用 `/MIR` 镜像安装目录。

## 5. 执行数据库迁移并启动服务

```powershell
Set-Location -LiteralPath $live -ErrorAction Stop
.\SPCStandard.exe --migrate
if ($LASTEXITCODE -ne 0) { throw '数据库迁移失败，暂时不要启动服务。' }

Start-Service -Name $service -ErrorAction Stop
(Get-Service -Name $service).WaitForStatus('Running', [TimeSpan]::FromSeconds(30))
Get-Service -Name $service
Invoke-RestMethod "$url/api/system/version"
```

有数据库结构变化时必须先迁移。本次更新会应用 `20261208074439_TemperaturePassWindow`；若提示没有待应用迁移，则可能已经执行过。在已有现场实例上不要执行 `--initialize`。启动由 Windows 服务完成，直接双击 EXE 或在控制台运行不等同于以现场服务账号运行。

## 6. 验收后恢复生产投递

1. **本机和客户端访问**：在服务器本机、现场客户端分别用原地址访问，用原账号登录，确认原机台、标准件和测试历史仍在。
2. **确认新版功能**：进入 **标准件规则**，确认出现 **载台温度 PASS 判定窗口**（默认 `10` 分钟），且原整机 PASS 有效时长仍是原值。若本次发布未修改项目版本号，版本接口可能显示原版本号，以实际功能和迁移为准。
3. **中英文切换**：点击顶部 **English**，进入另一个页面或刷新确认语言保留，再切回 **中文**。
4. **载台温度判定**：在验收机同一载台、同一温度先录入一次 `Pass`，再在窗口内录入一次 `Fail`。历史应记录 `Fail`，组合当前仍显示 `Pass`；最新通过超出窗口后且没有新的 `Pass`，该组合不再通过。整机仍须所有必测组合拿到新一轮 `Pass` 才续期，单独补测一个组合不应刷新整机截止时间。网页定期刷新，也可以用 `SPC_Test` 重新查询。
5. **XML 采集**（启用时）：确认 **XML采集** 页的最近扫描时间在更新；投递一份内容未处理过的验收文件，确认有采集记录、可打开详情、文件已归档。`Success` 表示采集入库成功，测试判定以详情为准。验收通过后再恢复正常投递。

## 7. 常见异常与回退

| 现象 | 处理 |
| --- | --- |
| 日志末尾出现「数据库未初始化或存在待应用迁移」 | 到实际安装目录执行 `--migrate`。若手工迁移成功但服务仍报错，核对服务路径、内容根目录和两边使用的数据库。 |
| 日志出现 `DpapiXmlDecryptor`，但服务能启动 | 用无痕窗口测试重新登录。若能正常登录，无需处理旧密钥。若以服务启动仍持续报错且无法登录，核对服务账号是否变化、是否误覆盖了 `App_Data\keys`；优先恢复现场原密钥和原服务账号。不要直接删除密钥。 |
| 页面跳到首次设置或看不到原数据 | 停止操作，核对数据库连接和内容根目录。不要在疑似空库上点初始化。 |
| 服务无法启动，或只能在本机访问 | 查看 `App_Data\logs` 中最新日志和 Windows 事件查看器的应用程序日志；核对现场监听地址、端口和防火墙配置。 |

### 需要回退时

- **还没覆盖程序，也没迁移**：直接重新启动旧服务。
- **已覆盖程序或已迁移**：暂停 XML 投递并停止服务。先留存当前程序和数据库，将当前 `spc.db` 及同名 `-wal`、`-shm` 文件（如存在）一并移到单独目录。用第 3 步保存的**完整旧程序和旧配置**恢复程序目录，并保留原 `App_Data`、服务账号和目录权限。为了避免混用新旧 DLL，不要只换回旧 EXE，也不要把旧文件简单叠加到混有新版运行时文件的目录。然后把 `spc-before-update.db` 复制回**实际数据库路径**，启动服务，验证登录、看板和历史。

回退到更新前的数据库后，更新期间新增的测试和审计不会出现在旧库里，已归档的 XML 文件也不会自动回到采集目录。请用留存的新库和归档目录核对这段数据，再恢复正常生产投递。
