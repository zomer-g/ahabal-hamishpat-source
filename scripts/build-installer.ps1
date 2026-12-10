<#
.SYNOPSIS
    Builds the setup program, ahabal-setup-<version>.exe, with Inno Setup.

.DESCRIPTION
    release.ps1 calls this with the folder it has just published and zipped, so the setup
    program and the update package carry the same files. Run on its own it publishes a build
    first — for trying the installer out without signing or releasing anything.

    Needs Inno Setup 6 (once per machine):
        winget install --id JRSoftware.InnoSetup -e --scope user

.EXAMPLE
    .\scripts\build-installer.ps1
    .\scripts\build-installer.ps1 -Version 0.6.0 -SourceDir artifacts\app-0.6.0
#>
[CmdletBinding()]
param(
    [string]$Version,
    [string]$SourceDir,
    [string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8

$repoRoot = Split-Path -Parent $PSScriptRoot
Set-Location $repoRoot
$env:Path += ";$env:LOCALAPPDATA\Microsoft\dotnet"
$env:DOTNET_NOLOGO = '1'

if (-not $Version) {
    $Version = ([xml](Get-Content -LiteralPath (Join-Path $repoRoot 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version |
        Where-Object { $_ } | Select-Object -First 1
}
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $repoRoot 'artifacts' }
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null

# Per-user first (where winget puts it with --scope user), then the machine-wide location.
$iscc = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1

if (-not $iscc) {
    throw "Inno Setup 6 אינו מותקן. התקינו אותו פעם אחת: winget install --id JRSoftware.InnoSetup -e --scope user"
}

$ownStage = $false
if (-not $SourceDir) {
    $SourceDir = Join-Path $OutputDirectory "installer-app-$Version"
    $ownStage = $true
    Remove-Item -LiteralPath $SourceDir -Recurse -Force -ErrorAction SilentlyContinue

    Write-Host "בונה את ממשק המשתמש..." -ForegroundColor Cyan
    npm run build --prefix web | Out-Null

    Write-Host "בונה קובץ הרצה יחיד (גרסה $Version)..." -ForegroundColor Cyan
    $publishArgs = @(
        'publish', 'src\Ahabal.Shell\Ahabal.Shell.csproj',
        '-c', 'Release',
        '-r', 'win-x64',
        '--self-contained', 'true',
        '-p:PublishSingleFile=true',
        '-p:IncludeNativeLibrariesForSelfExtract=true',
        '-p:EnableCompressionInSingleFile=true',
        "-p:Version=$Version",
        '-o', $SourceDir
    )
    & dotnet @publishArgs | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "הבנייה נכשלה." }

    # The update helper — see release.ps1 and src/Ahabal.Updater. Native code; needs the C++
    # toolchain.
    & dotnet publish 'src\Ahabal.Updater\Ahabal.Updater.csproj' -c Release -r win-x64 "-p:Version=$Version" -o $SourceDir | Out-Null
    if ($LASTEXITCODE -ne 0) {
        throw "בניית רכיב העדכון נכשלה. הוא נבנה כקוד מקומי (NativeAOT) ודורש את רכיב 'Desktop development with C++' של Visual Studio או של Build Tools."
    }

    foreach ($ext in @('pdb', 'xml')) {
        Get-ChildItem -LiteralPath $SourceDir -Filter "*.$ext" -File -Recurse -ErrorAction SilentlyContinue |
            ForEach-Object { Remove-Item -LiteralPath $_.FullName -Force }
    }

    # The same demo launcher release.ps1 and install-local.ps1 write; the Start-menu entry
    # "אהבל המשפט - הדגמה" points at it.
    $demo = @(
        '@echo off',
        'rem Demo mode - embedded fixtures, no smart card, no network, separate data.',
        'set AHABAL_FIXTURES=1',
        'set AHABAL_DATA_ROOT=%LOCALAPPDATA%\Ahabal-demo',
        'start "" "%~dp0AhabalHaMishpat.exe"'
    ) -join "`r`n"
    [IO.File]::WriteAllText("$SourceDir\demo-mode.cmd", "$demo`r`n", [Text.Encoding]::ASCII)
}

$SourceDir = (Resolve-Path -LiteralPath $SourceDir).Path
foreach ($required in @('AhabalHaMishpat.exe', 'AhabalUpdater.exe', 'wwwroot\index.html', 'demo-mode.cmd')) {
    if (-not (Test-Path -LiteralPath (Join-Path $SourceDir $required))) {
        throw "חסר $required ב-$SourceDir — לא בונים מתקין לתוכנה חלקית."
    }
}

Write-Host "בונה את תוכנת ההתקנה..." -ForegroundColor Cyan
& $iscc /Qp "/DAppVersion=$Version" "/DSourceDir=$SourceDir" "/DOutputDir=$((Resolve-Path -LiteralPath $OutputDirectory).Path)" (Join-Path $repoRoot 'installer\ahabal.iss')
if ($LASTEXITCODE -ne 0) { throw "בניית תוכנת ההתקנה נכשלה." }

if ($ownStage) { Remove-Item -LiteralPath $SourceDir -Recurse -Force }

$setup = Join-Path $OutputDirectory "ahabal-setup-$Version.exe"
Write-Host ""
Write-Host "תוכנת ההתקנה: $setup  ($([math]::Round((Get-Item -LiteralPath $setup).Length / 1MB, 1)) MB)" -ForegroundColor Green
