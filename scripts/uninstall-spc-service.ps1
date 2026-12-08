param(
	[string]$ServiceName = 'SPCStandard',
	[switch]$RemoveFiles,
	[string]$PublishDir = 'C:\SPCStandard'
)

$ErrorActionPreference = 'Stop'

if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
	throw 'Please run this script from an elevated PowerShell window.'
}

$service = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
if ($service) {
	if ($service.Status -ne 'Stopped') {
		Stop-Service -Name $ServiceName -Force
		$service.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))
	}

	sc.exe delete $ServiceName | Out-Host
	Write-Host "Windows service $ServiceName has been deleted." -ForegroundColor Green
} else {
	Write-Host "Windows service $ServiceName was not found." -ForegroundColor Yellow
}

if ($RemoveFiles) {
	if (Test-Path $PublishDir) {
		Remove-Item -Path $PublishDir -Recurse -Force
		Write-Host "Publish directory $PublishDir has been deleted." -ForegroundColor Green
	}
}
