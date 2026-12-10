<#
.SYNOPSIS
    Builds the app and installs it for the current user, with Desktop shortcuts.

.DESCRIPTION
    Two things here are not obvious and both cost a debugging session to find:

    1. The Desktop is not necessarily %USERPROFILE%\Desktop. With OneDrive backup on it
       is redirected — here to "C:\Users\<user>\OneDrive\שולחן העבודה" — and the old
       folder still exists on disk while Explorer shows the new one. Writing to the
       literal path puts files somewhere the user cannot see. Always ask Windows.

    2. The app is installed to %LOCALAPPDATA%\Programs, not to the Desktop. A 74MB
       executable on a synced Desktop uploads itself to OneDrive on every rebuild.

    Shortcuts are built at an ASCII temp path and copied into place with .NET, because
    WScript.Shell cannot save to a Hebrew path from Windows PowerShell 5.1.

.EXAMPLE
    .\scripts\install-local.ps1
#>
[CmdletBinding()]
param([switch]$SkipBuild)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8

$repo    = Split-Path -Parent $PSScriptRoot
$install = "$env:LOCALAPPDATA\Programs\Ahabal"
$desktop = [Environment]::GetFolderPath('Desktop')

Set-Location $repo
$env:Path += ";$env:LOCALAPPDATA\Microsoft\dotnet"
$env:DOTNET_NOLOGO = '1'

Get-Process AhabalHaMishpat -ErrorAction SilentlyContinue | Stop-Process -Force

if (-not $SkipBuild) {
    Write-Host "בונה את ממשק המשתמש..." -ForegroundColor Cyan
    npm run build --prefix web | Out-Null

    Write-Host "בונה קובץ הרצה יחיד..." -ForegroundColor Cyan
    # An argument array rather than backtick continuations: a backtick only continues a
    # line when it is the very last character, so a stray trailing space — invisible in
    # any editor — turns the whole script into a parse error.
    $publishArgs = @(
        'publish', 'src\Ahabal.Shell\Ahabal.Shell.csproj',
        '-c', 'Release',
        '-r', 'win-x64',
        '--self-contained', 'true',
        '-p:PublishSingleFile=true',
        '-p:IncludeNativeLibrariesForSelfExtract=true',
        '-p:EnableCompressionInSingleFile=true',
        '-o', $install
    )
    & dotnet @publishArgs | Out-Null

    foreach ($ext in @('pdb', 'xml')) {
        Get-ChildItem -LiteralPath $install -Filter "*.$ext" -File -ErrorAction SilentlyContinue |
            ForEach-Object { Remove-Item -LiteralPath $_.FullName -Force }
    }

    # Bundles left behind by previous installs.
    #
    # `dotnet publish -o` copies into the folder and never clears it, and Vite names every
    # bundle by a hash of its contents — so each install left its predecessor behind and
    # the folder collected a new pair of orphans every time. Harmless while index.html
    # names the current pair, and exactly the wrong thing to have lying around while
    # diagnosing a stale build: several bundles on disk and no way to tell by eye which one
    # the running application loaded.
    #
    # Done *after* publishing, by comparing against what the build just produced. Clearing
    # the folder first is the obvious version and it is wrong: it opens a window in which
    # the application is installed with no interface at all, and an install interrupted
    # there — a timeout, a Ctrl+C — leaves it that way. This order has no such window.
    $built = Join-Path $repo 'src\Ahabal.Shell\wwwroot\assets'
    $shipped = Join-Path $install 'wwwroot\assets'

    if ((Test-Path -LiteralPath $built) -and (Test-Path -LiteralPath $shipped)) {
        $current = @(Get-ChildItem -LiteralPath $built -File | Select-Object -ExpandProperty Name)
        Get-ChildItem -LiteralPath $shipped -File |
            Where-Object { $current -notcontains $_.Name } |
            ForEach-Object {
                Write-Host "  מסיר נכס ישן: $($_.Name)" -ForegroundColor DarkGray
                Remove-Item -LiteralPath $_.FullName -Force
            }
    }
    # The fixtures folder is deliberately kept: demo mode reads it. Deleting it as a
    # "build by-product" turned "הרצה במצב הדגמה" into an unexplained error on every
    # screen, which is exactly the kind of break a user cannot diagnose.
}

# Demo launcher. ASCII filename so no shortcut or COM call has to carry Hebrew.
#
# AHABAL_DATA_ROOT is the important line. Demo mode swaps the SOAP transport for fixtures
# and never opens the portal browser, so it promises no card and no network — but the case
# store, the archive and the change log all resolve through AppPaths, and without an
# override those are the lawyer's real ones. It showed: a demo case appeared in the real
# tracked list, got a real archive folder, and would have been synced against נט המשפט as
# if it were theirs. A demo that writes into a live court file is not a demo.
#
# The same override the test suite uses, for the same reason.
$demo = @(
    '@echo off',
    'rem Demo mode - embedded fixtures, no smart card, no network, separate data.',
    'set AHABAL_FIXTURES=1',
    'set AHABAL_DATA_ROOT=%LOCALAPPDATA%\Ahabal-demo',
    'start "" "%~dp0AhabalHaMishpat.exe"'
) -join "`r`n"
[IO.File]::WriteAllText("$install\demo-mode.cmd", "$demo`r`n", [Text.Encoding]::ASCII)

$tmp = "$env:TEMP\ahabal-lnk"
New-Item -ItemType Directory -Force -Path $tmp | Out-Null
$shell = New-Object -ComObject WScript.Shell

$live = $shell.CreateShortcut("$tmp\live.lnk")
$live.TargetPath       = "$install\AhabalHaMishpat.exe"
$live.WorkingDirectory = $install
$live.Description      = "Net HaMishpat client - live mode with the smart card"
$live.Save()

$demoLnk = $shell.CreateShortcut("$tmp\demo.lnk")
$demoLnk.TargetPath       = "$install\demo-mode.cmd"
$demoLnk.WorkingDirectory = $install
$demoLnk.Description      = "Net HaMishpat client - demo data, no card, no network"
$demoLnk.IconLocation     = "$install\AhabalHaMishpat.exe,0"
$demoLnk.WindowStyle      = 7
$demoLnk.Save()

[IO.File]::Copy("$tmp\live.lnk", (Join-Path $desktop "אהבל המשפט.lnk"), $true)
[IO.File]::Copy("$tmp\demo.lnk", (Join-Path $desktop "אהבל המשפט - הדגמה.lnk"), $true)

# The Start menu as well as the Desktop.
#
# An installed Windows application is expected to be findable by typing its name, and this
# one was reachable only from a Desktop icon — so a user who tidied their Desktop, or who
# simply searches instead of minimising windows, had no way to open it. It is also what
# makes the application addressable to anything that works from the installed-app list
# rather than from a path.
$startMenu = Join-Path ([Environment]::GetFolderPath('Programs')) 'אהבל המשפט'
New-Item -ItemType Directory -Force -Path $startMenu | Out-Null
[IO.File]::Copy("$tmp\live.lnk", (Join-Path $startMenu "אהבל המשפט.lnk"), $true)
[IO.File]::Copy("$tmp\demo.lnk", (Join-Path $startMenu "אהבל המשפט - הדגמה.lnk"), $true)

[IO.Directory]::Delete($tmp, $true)

$size = [math]::Round((Get-ChildItem -LiteralPath $install -Recurse -File | Measure-Object Length -Sum).Sum / 1MB, 1)
Write-Host "`nהותקן ב-$install  ($size MB)" -ForegroundColor Green
Write-Host "קיצורי דרך נוצרו ב-$desktop" -ForegroundColor Green
Write-Host "ובתפריט התחל: $startMenu" -ForegroundColor Green
