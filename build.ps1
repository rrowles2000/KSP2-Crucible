# Builds Crucible.dll against an installed KSP2 Redux and installs it to <game>\mods\Crucible (Windows, best effort).
#   .\build.ps1 [-GamePath "C:\...\Kerbal Space Program 2"] [-Parts "Core Recorder"] [-Out obj\Crucible.dll] [-NoInstall] [-Csc path\to\csc.exe]
# csc: -Csc, else Roslyn from Visual Studio / Build Tools (vswhere), else the .NET SDK's csc.dll (run with dotnet).
# Install copies Crucible.dll, swinfo.json, lib\, flights\; never overwrites crucible.cfg, never deletes logs\ or builds\.
param(
    [string]$GamePath = "C:\Program Files (x86)\Steam\steamapps\common\Kerbal Space Program 2",
    [string]$Parts = "",
    [string]$Out = "obj\Crucible.dll",
    [string]$Csc = "",
    [switch]$NoInstall
)
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot
$managed = Join-Path $GamePath "KSP2_x64_Data\Managed"
if (-not (Test-Path $managed)) { throw "Game not found at $GamePath (use -GamePath)" }

# find a compiler
$cscCmd = @()
if ($Csc -ne "") { $cscCmd = @($Csc) }
if ($cscCmd.Count -eq 0) {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer\vswhere.exe"
    if (Test-Path $vswhere) {
        $vs = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -property installationPath
        if ($vs) { $c = Join-Path $vs "MSBuild\Current\Bin\Roslyn\csc.exe"; if (Test-Path $c) { $cscCmd = @($c) } }
    }
}
if ($cscCmd.Count -eq 0 -and (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    $sdk = (& dotnet --list-sdks | Select-Object -Last 1) -replace '^(\S+) \[(.*)\]$', '$2\$1'
    $c = Join-Path $sdk "Roslyn\bincore\csc.dll"
    if (Test-Path $c) { $cscCmd = @("dotnet", $c) }
}
if ($cscCmd.Count -eq 0) { throw "csc not found: install Visual Studio Build Tools or the .NET SDK, or pass -Csc" }

if ($Parts -eq "") { $Parts = (Get-ChildItem src -Directory | ForEach-Object { $_.Name }) -join " " }
$partList = @($Parts -split '\s+' | Where-Object { $_ -ne "" })
if ($partList -notcontains "Core") { $partList = @("Core") + $partList }

New-Item -ItemType Directory -Force -Path (Split-Path $Out), obj | Out-Null
$rsp = "obj\" + [IO.Path]::GetFileNameWithoutExtension($Out) + ".rsp"
$lines = @("-target:library -nostdlib+ -langversion:9.0 -optimize+ -unsafe+ -nologo", "-out:`"$Out`"")
Get-ChildItem $managed -Filter *.dll | ForEach-Object { $lines += "-r:`"$($_.FullName)`"" }
$lines += "-r:lib\Mono.Cecil.dll"
foreach ($p in $partList) {
    if (-not (Test-Path "src\$p")) { throw "no such part: src\$p" }
    Get-ChildItem "src\$p" -Recurse -Filter *.cs | Sort-Object FullName | ForEach-Object { $lines += "`"$($_.FullName)`"" }
}
Set-Content -Path $rsp -Value $lines -Encoding ASCII
$exe = $cscCmd[0]; $rest = @(); if ($cscCmd.Count -gt 1) { $rest = $cscCmd[1..($cscCmd.Count - 1)] }
& $exe @rest "@$rsp"
if ($LASTEXITCODE -ne 0) { throw "build failed" }
Write-Host "Built $Out (parts: $($partList -join ' '))"
if ($NoInstall) { exit 0 }

if (Get-Process -Name KSP2_x64 -ErrorAction SilentlyContinue) { Write-Warning "KSP2 is running - built $Out, NOT installed (quit the game first)"; exit 2 }
$dest = Join-Path $GamePath "mods\Crucible"
New-Item -ItemType Directory -Force -Path (Join-Path $dest "lib") | Out-Null
Copy-Item $Out (Join-Path $dest "Crucible.dll") -Force
Copy-Item swinfo.json $dest -Force
Copy-Item lib\*.dll (Join-Path $dest "lib") -Force
if (Test-Path flights\*.txt) { New-Item -ItemType Directory -Force -Path (Join-Path $dest "flights") | Out-Null; Copy-Item flights\*.txt (Join-Path $dest "flights") -Force }
Write-Host "Installed to $dest"
