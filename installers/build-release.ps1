<#
.SYNOPSIS
  Builds the release artifacts: self-contained application folder, portable zip and per-user MSI.

.DESCRIPTION
  Output goes to <repo>\artifacts:
    publish\app\                                     the self-contained application (also the MSI payload)
    ThermalrightControlCenter-<ver>-x64-portable.zip portable build (data stored next to the exe)
    ThermalrightControlCenter-<ver>-x64.exe          single-file executable (no install; settings in the user profile)
    ThermalrightControlCenter-<ver>-x64.msi          per-user installer (no administrator rights)
    SHA256SUMS.txt
  Only the .NET 10 SDK is required; WiX is restored from NuGet as an MSBuild SDK.

.EXAMPLE
  ./installers/build-release.ps1
  ./installers/build-release.ps1 -SkipTests -SkipMsi
#>
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [switch]$SkipTests,
    [switch]$SkipMsi
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$artifacts = Join-Path $root 'artifacts'
$publish = Join-Path $artifacts 'publish\app'

function Invoke-Step([string]$Name, [scriptblock]$Body) {
    Write-Host "==> $Name" -ForegroundColor Cyan
    & $Body
    if ($LASTEXITCODE -and $LASTEXITCODE -ne 0) { throw "$Name failed (exit code $LASTEXITCODE)" }
}

$props = [xml](Get-Content (Join-Path $root 'Directory.Build.props'))
$version = ($props.Project.PropertyGroup | ForEach-Object { $_.Version } | Where-Object { $_ } | Select-Object -First 1)
if (-not $version) { throw 'Version not found in Directory.Build.props' }
Write-Host "Thermalright Control Center $version ($Configuration)"

if (Test-Path $artifacts) { Remove-Item $artifacts -Recurse -Force }
New-Item -ItemType Directory -Force $publish | Out-Null

if (-not $SkipTests) {
    Invoke-Step 'Tests' { dotnet test (Join-Path $root 'ThermalrightControlCenter.slnx') -c $Configuration --nologo }
}

Invoke-Step 'Publish application' {
    dotnet publish (Join-Path $root 'src\TCC.App\TCC.App.csproj') -c $Configuration -r win-x64 --self-contained true -o $publish --nologo
}
Invoke-Step 'Publish diagnostic tool' {
    dotnet publish (Join-Path $root 'src\TCC.DiagTool\TCC.DiagTool.csproj') -c $Configuration -r win-x64 --self-contained true -o $publish --nologo
}

# SkiaSharp's NuGet package ships a ~96 MB native symbol file; it is not needed at run time.
Get-ChildItem $publish -Filter 'libSkiaSharp.pdb' -Recurse | Remove-Item -Force

Write-Host '==> Documentation and licenses' -ForegroundColor Cyan
Copy-Item (Join-Path $root 'LICENSE') $publish
Copy-Item (Join-Path $root 'THIRD-PARTY-NOTICES.md') $publish
Copy-Item (Join-Path $root 'README.md') $publish
$docs = Join-Path $publish 'docs'
New-Item -ItemType Directory -Force $docs | Out-Null
'USER_GUIDE.md', 'COMPATIBILITY.md', 'DRIVERS_AND_PERMISSIONS.md' | ForEach-Object { Copy-Item (Join-Path $root "docs\$_") $docs }

foreach ($exe in 'ThermalrightControlCenter.exe', 'tcc-diag.exe') {
    if (-not (Test-Path (Join-Path $publish $exe))) { throw "$exe missing from the publish folder" }
}

Write-Host '==> Portable zip' -ForegroundColor Cyan
$stage = Join-Path $artifacts 'portable\ThermalrightControlCenter'
New-Item -ItemType Directory -Force $stage | Out-Null
Copy-Item (Join-Path $publish '*') $stage -Recurse
Set-Content (Join-Path $stage 'portable.txt') "This file makes Thermalright Control Center store its settings, themes and logs in the 'Data' folder next to the program instead of your user profile. Delete it to use the profile folders."
$zip = Join-Path $artifacts "ThermalrightControlCenter-$version-x64-portable.zip"
Compress-Archive -Path $stage -DestinationPath $zip -CompressionLevel Optimal
Remove-Item (Join-Path $artifacts 'portable') -Recurse -Force

Invoke-Step 'Single-file executable' {
    $single = Join-Path $artifacts 'singlefile'
    dotnet publish (Join-Path $root 'src\TCC.App\TCC.App.csproj') -c $Configuration -r win-x64 --self-contained true -o $single --nologo `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:IncludeAllContentForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true
}
Move-Item (Join-Path $artifacts 'singlefile\ThermalrightControlCenter.exe') (Join-Path $artifacts "ThermalrightControlCenter-$version-x64.exe")
Remove-Item (Join-Path $artifacts 'singlefile') -Recurse -Force

if (-not $SkipMsi) {
    Invoke-Step 'MSI installer' {
        dotnet build (Join-Path $PSScriptRoot 'TCC.Installer\TCC.Installer.wixproj') -c $Configuration --nologo `
            -p:AppDir="$publish" -p:ProductVersion=$version -o $artifacts
    }
    Get-ChildItem $artifacts -Filter '*.wixpdb' | Remove-Item -Force
}

Write-Host '==> Checksums' -ForegroundColor Cyan
# LF line endings and no BOM, so `sha256sum -c SHA256SUMS.txt` works on Linux/macOS as well as in Git Bash.
$sums = Get-ChildItem $artifacts -File | Where-Object Extension -in '.zip', '.msi', '.exe' | ForEach-Object {
    "{0}  {1}" -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name
}
[IO.File]::WriteAllText((Join-Path $artifacts 'SHA256SUMS.txt'), (($sums -join "`n") + "`n"), [Text.UTF8Encoding]::new($false))

Get-ChildItem $artifacts -File | Format-Table Name, @{ n = 'Size (MB)'; e = { [math]::Round($_.Length / 1MB, 1) } } -AutoSize
