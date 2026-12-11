#Requires -RunAsAdministrator
$ErrorActionPreference = "Stop"
$svcName = "DeviceMonitorAgent"

if (Get-Service $svcName -ErrorAction SilentlyContinue) {
    Stop-Service $svcName -Force
    sc.exe delete $svcName | Out-Null
}
Get-Process -Name "DeviceMonitor.Tray" -ErrorAction SilentlyContinue | Stop-Process -Force
Remove-ItemProperty -Path "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run" -Name "DeviceMonitorTray" -ErrorAction SilentlyContinue
Remove-Item -Recurse -Force (Join-Path $env:ProgramFiles "DeviceMonitor") -ErrorAction SilentlyContinue
Write-Host "Dihapus. Data lokal di C:\ProgramData\DeviceMonitor dibiarkan; hapus manual bila perlu."
