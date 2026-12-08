param(
	[Parameter(Mandatory = $true)]
	[string]$UserName,

	[Parameter(Mandatory = $true)]
	[string]$NewPassword,

	[string]$PublishDir = 'C:\SPCStandard',
	[string]$ServiceName = 'SPCStandard'
)

$ErrorActionPreference = 'Stop'
$exe = Join-Path $PublishDir 'SPCStandard.exe'

if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
	throw 'Please run this script from an elevated PowerShell window.'
}

if (-not (Test-Path $exe)) {
	throw "SPCStandard.exe was not found at $exe. Please publish the application first."
}

$service = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
$restartService = $false
if ($service -and $service.Status -ne 'Stopped') {
	Stop-Service -Name $ServiceName -Force
	$service.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))
	$restartService = $true
}

& $exe --reset-root-password $UserName $NewPassword

if ($restartService) {
	Start-Service -Name $ServiceName
}

Write-Host "Root password has been reset for user '$UserName'." -ForegroundColor Green
if ($restartService) {
	Write-Host "Windows service $ServiceName has been restarted." -ForegroundColor Green
}
