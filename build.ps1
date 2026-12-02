# Builds bin\UmcVolume.exe with the .NET Framework compiler that ships with Windows.
# Pass -Installer to also build the setup exe (needs Inno Setup 6).
param([switch]$Installer)
$ErrorActionPreference = 'Stop'
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$out = Join-Path $PSScriptRoot 'bin'
$ico = Join-Path $PSScriptRoot 'assets\app.ico'
if (-not (Test-Path $ico)) { & (Join-Path $PSScriptRoot 'tools\make-icon.ps1') | Out-Null }
New-Item -ItemType Directory -Force $out | Out-Null
& $csc /nologo /target:winexe /platform:x64 /optimize+ "/win32icon:$ico" "/out:$out\UmcVolume.exe" `
    /r:System.Windows.Forms.dll /r:System.Drawing.dll (Join-Path $PSScriptRoot 'UmcVolume.cs')
if ($LASTEXITCODE -ne 0) { throw "Build failed" }
"Built $out\UmcVolume.exe"

if ($Installer) {
    $iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
              "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
              "$env:ProgramFiles\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $iscc) { throw "Inno Setup 6 (ISCC.exe) not found" }
    & $iscc /Q (Join-Path $PSScriptRoot 'installer\UmcVolume.iss')
    if ($LASTEXITCODE -ne 0) { throw "Installer build failed" }
    Get-ChildItem (Join-Path $PSScriptRoot 'dist') -Filter *.exe | ForEach-Object { "Built $($_.FullName)" }
}
