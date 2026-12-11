#Requires -RunAsAdministrator
<#
 Pasang Device Monitor di laptop staff.
 Jalankan dari folder hasil ekstrak zip:  powershell -ExecutionPolicy Bypass -File .\install.ps1
 Opsional: -ServerUrl https://monitor.perusahaan.id/api/snapshots -ApiKey xxxx
#>
param(
    [string]$ServerUrl = "",
    [string]$ApiKey = "",
    [int]$IntervalSeconds = 300
)

$ErrorActionPreference = "Stop"
$installDir = Join-Path $env:ProgramFiles "DeviceMonitor"
$svcName = "DeviceMonitorAgent"

if (Get-Service $svcName -ErrorAction SilentlyContinue) {
    Stop-Service $svcName -Force
    sc.exe delete $svcName | Out-Null
    Start-Sleep -Seconds 2
}
Get-Process -Name "DeviceMonitor.Tray" -ErrorAction SilentlyContinue | Stop-Process -Force

New-Item -ItemType Directory -Force -Path $installDir | Out-Null
Copy-Item -Path (Join-Path $PSScriptRoot "agent\*") -Destination $installDir -Recurse -Force
Copy-Item -Path (Join-Path $PSScriptRoot "tray\*")  -Destination $installDir -Recurse -Force

# Tulis konfigurasi (override appsettings.json bawaan)
$cfg = @{
    Agent = @{
        IntervalSeconds = $IntervalSeconds
        ServerUrl       = $ServerUrl
        ApiKey          = $ApiKey
        MaxOutboxFiles  = 500
        HistoryMaxMb    = 20
    }
} | ConvertTo-Json -Depth 5
Set-Content -Path (Join-Path $installDir "appsettings.json") -Value $cfg -Encoding UTF8

# Batasi file config (berisi ApiKey): hanya SYSTEM & Administrators
icacls (Join-Path $installDir "appsettings.json") /inheritance:r /grant:r "SYSTEM:(R)" "Administrators:(F)" | Out-Null

New-Service -Name $svcName -BinaryPathName (Join-Path $installDir "DeviceMonitor.Agent.exe") `
    -DisplayName "Device Monitor Agent" `
    -Description "Memantau kesehatan perangkat kantor (CPU, RAM, disk, keamanan)." `
    -StartupType Automatic | Out-Null
sc.exe failure $svcName reset= 86400 actions= restart/60000/restart/60000/restart/60000 | Out-Null
Start-Service $svcName

# Ikon tray otomatis jalan saat login
New-ItemProperty -Path "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run" -Name "DeviceMonitorTray" `
    -Value "`"$(Join-Path $installDir 'DeviceMonitor.Tray.exe')`"" -PropertyType String -Force | Out-Null

Write-Host "Terpasang. Service: $svcName. Data: C:\ProgramData\DeviceMonitor"
Write-Host "Ikon tray muncul saat staff login berikutnya."
