param(
	[string]$PublishDir = 'C:\SPCStandard',
	[string]$ServiceName = 'SPCStandard',
	[string]$DisplayName = 'SPC Standard',
	[string]$Configuration = 'Release',
	[string]$Runtime = 'win-x64',
	[string]$ServiceUser,
	[string]$ServicePassword
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'SPCStandard\SPCStandard.csproj'
$exe = Join-Path $PublishDir 'SPCStandard.exe'

if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
	throw 'Please run this script from an elevated PowerShell window.'
}

$existing = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($existing) {
	if ($existing.Status -ne 'Stopped') {
		Stop-Service -Name $ServiceName -Force
		$existing.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))
	}
}

New-Item -ItemType Directory -Path $PublishDir -Force | Out-Null

dotnet publish $project -c $Configuration -r $Runtime --self-contained false -o $PublishDir

& $exe --migrate

if (-not $existing) {
	sc.exe create $ServiceName binPath= "`"$exe`"" start= auto DisplayName= "`"$DisplayName`"" | Out-Host
} else {
	sc.exe config $ServiceName binPath= "`"$exe`"" start= auto DisplayName= "`"$DisplayName`"" | Out-Host
}

if ($ServiceUser) {
	if (-not $ServicePassword) { throw 'ServicePassword is required when ServiceUser is specified.' }
	sc.exe config $ServiceName obj= "`"$ServiceUser`"" password= "`"$ServicePassword`"" | Out-Host
}

sc.exe failure $ServiceName reset= 86400 actions= restart/60000/restart/60000/restart/60000 | Out-Host
Start-Service -Name $ServiceName
Get-Service -Name $ServiceName

Write-Host "SPC Standard has been published to $PublishDir and started as a Windows service." -ForegroundColor Green
Write-Host "Local setup URL: http://localhost:5218/Setup" -ForegroundColor Green
Write-Host "LAN URL: http://<server-ip>:5218" -ForegroundColor Green
