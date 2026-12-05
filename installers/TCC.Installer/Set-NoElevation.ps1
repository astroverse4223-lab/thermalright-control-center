<#
  Marks the MSI as "elevated privileges are not required" (Summary Information Word Count, bit 3).
  WiX sets this bit only for Scope="perUser"; this package is dual-purpose (perUserOrMachine), installs per-user by
  default (ALLUSERS=2, MSIINSTALLPERUSER=1) and must not show a UAC prompt. A machine-wide install is still possible
  from an elevated command prompt: msiexec /i <msi> ALLUSERS=1 MSIINSTALLPERUSER="".
#>
param([Parameter(Mandatory)][string]$Msi)
$ErrorActionPreference = 'Stop'
$wi = New-Object -ComObject WindowsInstaller.Installer
$si = $wi.GetType().InvokeMember('SummaryInformation', 'GetProperty', $null, $wi, @((Resolve-Path $Msi).Path, 1))
$count = [int]$si.GetType().InvokeMember('Property', 'GetProperty', $null, $si, 15)
$si.GetType().InvokeMember('Property', 'SetProperty', $null, $si, @(15, ($count -bor 8))) | Out-Null
$si.GetType().InvokeMember('Persist', 'InvokeMethod', $null, $si, $null) | Out-Null
[System.Runtime.InteropServices.Marshal]::ReleaseComObject($si) | Out-Null
[System.Runtime.InteropServices.Marshal]::ReleaseComObject($wi) | Out-Null
Write-Host "Word Count $count -> $($count -bor 8) (no elevation required): $Msi"
