# SPC Standard 现场部署说明

## 推荐架构

```text
测试机 -> UNC共享目录 -> SPC Standard Windows服务 -> SQLite数据库/网页看板
```

SPC 程序不需要浏览器一直打开。只要服务进程在运行，后台的 XML 采集和到期状态同步会持续工作。

## 发布

发布目录固定为：

```text
C:\SPCStandard
```

每次发布前，建议先在 `SPCStandard\SPCStandard.csproj` 中递增版本号：

```xml
<Version>1.0.3</Version>
<AssemblyVersion>1.0.3.0</AssemblyVersion>
<FileVersion>1.0.3.0</FileVersion>
<InformationalVersion>1.0.3</InformationalVersion>
```

在开发机或服务器本机执行：

```powershell
dotnet publish .\SPCStandard\SPCStandard.csproj /p:PublishProfile=FolderProfile
```

也可以直接使用安装脚本完成发布、迁移、注册服务和启动服务：

```powershell
.\scripts\install-spc-service.ps1
```

安装脚本需要用管理员 PowerShell 执行。首次部署后，在服务器本机访问：

```text
http://localhost:5218/Setup
```

首次 Setup 只允许服务器本机 localhost 或回环地址访问。

## 内网访问

默认配置监听：

```json
"Hosting": {
	"Urls": "http://localhost:5218;http://10.30.150.183:5218"
}
```

其他内网电脑可访问：

```text
http://10.30.150.183:5218
```

需要在 Windows 防火墙开放端口：

```powershell
New-NetFirewallRule -DisplayName "SPC Standard Web" -Direction Inbound -Protocol TCP -LocalPort 5218 -Action Allow
```

## 注册 Windows 服务

建议使用具备共享目录权限的客户现场账号运行服务。

推荐使用脚本安装或更新服务：

```powershell
.\scripts\install-spc-service.ps1
```

如需指定服务账号：

```powershell
.\scripts\install-spc-service.ps1 -ServiceUser ".\spcservice" -ServicePassword "账号密码"
```

脚本会执行以下操作：

- 发布程序到 `C:\SPCStandard`
- 执行数据库迁移
- 创建或更新 `SPCStandard` Windows 服务
- 配置服务失败后自动重启
- 启动服务

如需手工注册服务：

```powershell
sc.exe create SPCStandard binPath= "C:\SPCStandard\SPCStandard.exe" start= auto DisplayName= "SPC Standard"
sc.exe failure SPCStandard reset= 86400 actions= restart/60000/restart/60000/restart/60000
sc.exe start SPCStandard
```

卸载服务：

```powershell
.\scripts\uninstall-spc-service.ps1
```

如需同时删除发布目录：`.\scripts\uninstall-spc-service.ps1 -RemoveFiles`

## XML 共享目录

建议在 SPC 电脑上创建共享目录，例如：

```text
\\SPC-PC\SPCXml
```

测试机只把 XML 放在共享目录顶层。程序会自动创建并使用：

```text
Success
Failed
```

服务运行账号需要权限：

- 读取文件
- 移动文件
- 创建目录
- 写入归档文件

测试机账号需要写入顶层目录权限。

## 日志

程序默认写入日志：

```text
App_Data\logs\spc-yyyyMMdd.log
```

可在 `appsettings.json` 修改：

```json
"Logging": {
  "File": {
	"Directory": "App_Data\\logs"
  }
}
```

## 数据库备份

SQLite 数据库默认位于：

```text
App_Data\spc.db
```

可用内置备份命令：

```powershell
.\SPCStandard.exe --backup
```

备份路径由配置项 `Maintenance:BackupPath` 控制。建议客户现场用 Windows 计划任务每天执行一次。

## 运维检查

### 查询当前运行版本

服务启动后，可在浏览器访问：

```text
http://服务器IP:5218/api/system/version
```

也可以在 PowerShell 查询：

```powershell
Invoke-RestMethod http://localhost:5218/api/system/version
```

返回中的 `version` 即当前正在运行的 SPC 服务版本。

如果更新后版本号仍是旧值，通常表示服务未重启、发布目录未覆盖成功，或发布前忘记递增项目版本号。

登录网页后进入：

```text
XML采集
```

页面会显示：

- 当前共享目录
- 是否启用采集
- 最近扫描时间
- 顶层 XML 文件数量
- 最后成功文件
- 最后失败文件
- 最近 100 条处理记录

## 常见问题

### 其他电脑无法访问网页

1. 确认服务正在运行。
2. 确认 `Hosting:Urls` 包含 `0.0.0.0` 或服务器 IP。
3. 确认防火墙开放 5218。
4. 确认使用 `http://服务器IP:5218` 访问。

### XML 不被处理

1. 确认 XML 采集已启用。
2. 确认配置的是 UNC 路径，例如 `\\server\share\spc`。
3. 确认服务账号对共享目录有读写移动权限。
4. 查看 XML采集页面的最后错误和日志文件。

### 忘记 Root 密码

使用管理员 PowerShell 在源码目录执行：

```powershell
.\scripts\reset-root-password.ps1 root Root@12345678
```

脚本会自动停止服务、重置指定 Root 用户密码，并在需要时重新启动服务。

也可以在发布目录手工执行：

```powershell
cd C:\SPCStandard
.\SPCStandard.exe --reset-root-password root Root@12345678
```

新密码必须满足系统密码规则，当前最少 12 位。

### 更新程序

1. 在 `SPCStandard\SPCStandard.csproj` 中递增版本号
2. 备份 `C:\SPCStandard\App_Data`
3. 使用管理员 PowerShell 执行：`.\scripts\install-spc-service.ps1`
4. 确认服务状态为 `Running`
5. 访问 `/api/system/version` 确认正在运行的新版本号
