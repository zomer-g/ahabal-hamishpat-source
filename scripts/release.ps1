<#
.SYNOPSIS
    Builds a release, packages it, signs the manifest, and optionally publishes it.

.DESCRIPTION
    Produces the setup program a new user downloads, and the three files an installation reads:

      ahabal-setup-<version>.exe     the setup program: one file, Program Files, shortcuts
      ahabal-<version>-win-x64.zip   the published application, exactly as it is installed
      manifest.json                  version, notes, and the package's digest and length
      manifest.json.sig              a detached signature over manifest.json's exact bytes

    The signature covers the manifest's *bytes*, not a re-serialisation of it. That is what
    lets the application verify what it received before parsing it, with no question of
    whitespace, key order or number formatting making a signer and a verifier disagree — and
    it means untrusted input never reaches a parser before its origin is established.

    The package is what install-local.ps1 installs, demo launcher included, so that the
    applier can mirror it over an installation with no post-processing. Anything the package
    lacks that a hand-install has would go missing on the first automatic update.

    Publishing uploads to a **public** repository holding only releases. The source stays
    private; a private repository's release assets need a token to download, which would
    mean shipping a token to every installation — a credential in every user's hands, for a
    repository that would then not really be private.

.PARAMETER Version
    The version to publish, e.g. 0.2.0. Written into the build and into the manifest, and
    an installation only accepts it if it is higher than what it is running.

.PARAMETER Notes
    No longer accepted. The notes are derived from this version's entry in
    web/src/changelog/changelog.json — its kind ("תיקוני באגים בלבד" / "כולל יכולות חדשות")
    and its summary — so the update window and the in-application history can never say two
    different things about the same version. Passing -Notes is an error. See CLAUDE.md.

.PARAMETER Key
    The private signing key from new-release-key.ps1.

.PARAMETER Repo
    The public releases repository, owner/name.

.PARAMETER Publish
    Actually create the GitHub release and upload. Without it, everything is built and
    signed into the output directory and nothing leaves this machine — which is the right
    default for a step that is hard to take back.

.PARAMETER Resign
    Re-sign the published manifest of -Version with a new expiry, without building anything.
    A manifest expires (see -ValidDays), so that an old one served in place of a new one is
    noticed rather than read as "up to date" (docs/SECURITY-AUDIT.md, S7). When no version
    has been released for a while, run this before the current manifest runs out. With
    -Publish it replaces manifest.json and its signature on the release.

.PARAMETER ValidDays
    How long the signed manifest is good for. 180 days by default: the longest an old manifest
    could be replayed to hold installations back, and the longest between two -Resign runs.

.PARAMETER CodeSigningThumbprint
    The thumbprint of an Authenticode code-signing certificate in the current user's store.
    When given (or set in AHABAL_CODESIGN_THUMBPRINT), the two executables, the setup program
    and the uninstaller inside it are signed and timestamped, so Smart App Control lets them run
    and the approval window names the publisher instead of "unknown publisher". Without it the
    release is built unsigned, with a warning, as before. See docs/CODE-SIGNING.md.

.EXAMPLE
    .\scripts\release.ps1 -Version 0.3.2

.EXAMPLE
    .\scripts\release.ps1 -Version 0.3.2 -Publish
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Version,
    [string]$Notes,
    [string]$Key = "$env:USERPROFILE\.ahabal\release-signing-key.pem",
    [string]$Repo = 'zomer-g/ahabal-releases',
    [string]$OutputDirectory,
    [switch]$Publish,
    [switch]$Resign,
    [int]$ValidDays = 180,
    [string]$CodeSigningThumbprint = $env:AHABAL_CODESIGN_THUMBPRINT,
    [string]$TimestampUrl = 'http://time.certum.pl'
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8

$repoRoot = Split-Path -Parent $PSScriptRoot
Set-Location $repoRoot
$env:Path += ";$env:LOCALAPPDATA\Microsoft\dotnet"
$env:DOTNET_NOLOGO = '1'

if ($Version -notmatch '^\d+\.\d+\.\d+$') {
    throw "הגרסה חייבת להיות בתבנית X.Y.Z (התקבל '$Version')."
}

if ($ValidDays -lt 7 -or $ValidDays -gt 400) {
    throw "-ValidDays חייב להיות בין 7 ל-400 (התקבל $ValidDays)."
}

# Signed in C#, not here — see release-crypto.cs. Windows PowerShell 5.1 is .NET Framework
# 4.8, and ImportFromEncryptedPem and the DSASignatureFormat overloads both arrived later.
# Inline, this script would parse cleanly and fail at the moment of signing. It also
# re-verifies what it just signed, so a disagreement about curve, hash or signature format
# fails here rather than on a lawyer's machine, where it is indistinguishable from a forgery.
#
# The key is encrypted, and the passphrase is asked for here, typed without an echo.
function Invoke-ManifestSignature([string]$ManifestPath, [string]$SignaturePath) {
    if (-not (Test-Path -LiteralPath $Key)) {
        throw "לא נמצא מפתח חתימה ב-$Key. הריצו קודם .\scripts\new-release-key.ps1."
    }

    # Built here and signed with the same certificate as the application, then run through
    # dotnet.exe. `dotnet run` rebuilt it into %TEMP% as an unsigned DLL whenever the SDK or
    # the file changed, and Smart App Control in enforcement mode blocked that DLL too ("An
    # Application Control policy has blocked this file") — at the very last step of a
    # release, after everything else had been built and signed. Signed, it runs.
    $cryptoDir = Join-Path ([IO.Path]::GetTempPath()) "ahabal-release-crypto-$PID"
    Remove-Item -LiteralPath $cryptoDir -Recurse -Force -ErrorAction SilentlyContinue
    & dotnet build (Join-Path $PSScriptRoot 'release-crypto.cs') -o $cryptoDir --nologo -v q | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "בניית כלי החתימה (release-crypto.cs) נכשלה." }
    $cryptoDll = Join-Path $cryptoDir 'release-crypto.dll'
    $signtoolVar = Get-Variable -Name signtool -Scope Script -ErrorAction SilentlyContinue
    # To the screen, not into this function's result: whatever signtool prints would otherwise
    # become part of the fingerprint returned below (0.7.4 printed "נחתם במפתח Done Adding
    # Additional Store File: …" before the key).
    if ($signtoolVar -and $signtoolVar.Value) { Invoke-CodeSignature @($cryptoDll) | Out-Host }

    try {
        $out = & dotnet $cryptoDll sign $Key $ManifestPath $SignaturePath
    }
    finally {
        Remove-Item -LiteralPath $cryptoDir -Recurse -Force -ErrorAction SilentlyContinue
    }
    if ($LASTEXITCODE -eq 3) { throw "מפתח החתימה אינו מוצפן. הצפינו אותו פעם אחת: .\scripts\new-release-key.ps1 -Encrypt" }
    if ($LASTEXITCODE -ne 0) { throw "החתימה נכשלה." }

    return (($out | Where-Object { $_ -like 'FINGERPRINT *' }) -replace '^FINGERPRINT ', '')
}

# UTF-8 with no BOM, and the bytes written once. The signature covers this file exactly as
# it lands on disk, so anything that rewrites it afterwards — an editor adding a BOM, a
# tool normalising line endings — invalidates the signature and the update is refused.
function Write-Manifest([string]$Path, $Fields) {
    $json = $Fields | ConvertTo-Json -Depth 5
    [IO.File]::WriteAllText($Path, $json, (New-Object Text.UTF8Encoding $false))
}

# --- Re-signing an existing release -----------------------------------------------------

if ($Resign) {
    if (-not $OutputDirectory) { $OutputDirectory = Join-Path $repoRoot 'artifacts' }
    $resignDir = Join-Path $OutputDirectory "resign-$Version"
    Remove-Item -LiteralPath $resignDir -Recurse -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force -Path $resignDir | Out-Null

    & gh release download "v$Version" --repo $Repo --pattern 'manifest.json' --dir $resignDir
    if ($LASTEXITCODE -ne 0) { throw "לא ניתן היה להוריד את manifest.json של v$Version מ-$Repo." }

    $published = Get-Content -LiteralPath (Join-Path $resignDir 'manifest.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($published.version -ne $Version) { throw "הקובץ שהורד הוא של גרסה $($published.version), לא $Version." }

    # Everything as it was, the package above all: only the expiry moves. A re-signed manifest
    # that pointed somewhere new would be a release nobody built.
    $manifestPath = Join-Path $resignDir 'manifest.json'
    $expires = (Get-Date).AddDays($ValidDays)
    Write-Manifest $manifestPath ([ordered]@{
        schema     = 1
        product    = 'ahabal'
        channel    = 'stable'
        version    = $published.version
        releasedAt = $published.releasedAt
        expiresAt  = $expires.ToString('o')
        notes      = $published.notes
        package    = [ordered]@{
            url       = $published.package.url
            sizeBytes = $published.package.sizeBytes
            sha256    = $published.package.sha256
        }
    })

    $signaturePath = Join-Path $resignDir 'manifest.json.sig'
    $fingerprint = Invoke-ManifestSignature $manifestPath $signaturePath
    Write-Host "נחתם מחדש במפתח $fingerprint, בתוקף עד $($expires.ToString('dd.MM.yyyy'))." -ForegroundColor Green

    if (-not $Publish) {
        Write-Host "לא פורסם. להעלאה: הריצו שוב עם -Resign -Publish" -ForegroundColor Yellow
        return
    }

    & gh release upload "v$Version" $manifestPath $signaturePath --repo $Repo --clobber
    if ($LASTEXITCODE -ne 0) { throw "ההעלאה נכשלה. הקובץ הקודם נשאר בתוקף עד שיפוג." }
    Write-Host "הקובץ החתום מחדש פורסם." -ForegroundColor Green
    return
}

# --- 0. The change summary -----------------------------------------------------------
#
# Every version carries its own account of what changed, written before this script runs
# (CLAUDE.md, "שחרור גרסה"). It is read here, checked, and turned into the notes — so the
# update window and the in-application history cannot say two different things about one
# version, and a version with nothing to say about itself does not ship.

if ($PSBoundParameters.ContainsKey('Notes')) {
    throw "-Notes אינו מתקבל עוד. כתבו את השינויים בראש web\src\changelog\changelog.json והריצו שוב."
}

$changelogPath = Join-Path $repoRoot 'web\src\changelog\changelog.json'
if (-not (Test-Path -LiteralPath $changelogPath)) {
    throw "לא נמצא $changelogPath."
}

$changelog = Get-Content -LiteralPath $changelogPath -Raw -Encoding UTF8 | ConvertFrom-Json
$releases = @($changelog.releases)
$entry = $releases | Where-Object { $_.version -eq $Version } | Select-Object -First 1

if (-not $entry) {
    throw "אין רשומה לגרסה $Version ב-changelog.json. הוסיפו אותה בראש הקובץ לפני השחרור."
}
if ($releases[0].version -ne $Version) {
    throw "הרשומה של $Version אינה הראשונה ב-changelog.json. הגרסה החדשה נכתבת בראש הקובץ."
}
if ([string]::IsNullOrWhiteSpace($entry.summary) -or @($entry.items).Count -eq 0) {
    throw "לרשומה של $Version חסר סיכום או רשימת שינויים."
}

$hasFeature = @($entry.items | Where-Object { $_.type -eq 'feature' }).Count -gt 0
$expectedKind = if ($hasFeature) { 'features' } else { 'fixes' }
if ($entry.kind -ne $expectedKind) {
    throw "הרשומה של $Version מסומנת '$($entry.kind)', אבל לפי הפריטים שלה היא '$expectedKind'."
}

# The public download page is part of every release. Its source lives in this repository, and the
# entry has to say it was read for this version: "updated", or "reviewed" when nothing in it changed.
$releasesReadmePath = Join-Path $repoRoot 'docs\RELEASES-README.md'
if (-not (Test-Path -LiteralPath $releasesReadmePath)) {
    throw "לא נמצא $releasesReadmePath — מקור הדף הציבורי בריפו השחרורים."
}
if ($entry.releasesReadme -notin @('updated', 'reviewed')) {
    throw "הרשומה של $Version אינה אומרת שדף ההורדה הציבורי נבדק. עדכנו את docs\RELEASES-README.md והוסיפו לרשומה `"releasesReadme`": `"updated`" — או `"reviewed`" אם נקרא ואין בו מה לשנות."
}

$kindLabel = if ($entry.kind -eq 'features') { 'כולל יכולות חדשות' } else { 'תיקוני באגים בלבד' }

# The notes the signed manifest carries. The kind leads, so even an installation that
# predates the in-application history — which shows only these notes — says what it is.
$Notes = "$kindLabel · $($entry.summary)"

$propsVersion = ([xml](Get-Content -LiteralPath (Join-Path $repoRoot 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version
if ($propsVersion -and $propsVersion -ne $Version) {
    Write-Warning "Directory.Build.props אומר $propsVersion, והשחרור הוא $Version."
}

# The GitHub release page, for whoever reads it there: the summary, then every change.
$releaseBody = (@("$kindLabel — $($entry.summary)", '') + @($entry.items | ForEach-Object {
    $prefix = if ($_.type -eq 'feature') { 'חדש' } else { 'תיקון' }
    "- ${prefix}: $($_.text)"
}) + @(
    '',
    '## מה להוריד',
    '',
    "- **``ahabal-setup-$Version.exe``** — תוכנת ההתקנה. זה הקובץ היחיד שצריך.",
    "- ``ahabal-$Version-win-x64.zip``, ``manifest.json`` ו־``manifest.json.sig`` — התוכנה משתמשת בהם כדי להתעדכן. אין צורך להוריד.",
    '- **Source code (zip / tar.gz)** — גיטהאב מוסיף אותם לכל שחרור, ואי אפשר להסיר אותם. יש בהם רק את דף ההסבר של הריפו הזה: לא את התוכנה ולא את קוד המקור שלה.',
    '',
    "הוראות התקנה, צעד אחר צעד: https://github.com/$Repo#readme"
)) -join "`n"

if (-not (Test-Path -LiteralPath $Key)) {
    throw "לא נמצא מפתח חתימה ב-$Key. הריצו קודם .\scripts\new-release-key.ps1."
}

# Authenticode, when there is a certificate to do it with. The approval window of every update
# shows the publisher of the executable it is about to elevate; unsigned, that is "unknown
# publisher" — exactly what a piece of malware raising its own prompt shows too, and a lawyer
# trained to approve one will approve the other (docs/SECURITY-AUDIT.md, S8).
$signtool = $null
if ($CodeSigningThumbprint) {
    $signtool = Get-ChildItem -Path "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" -ErrorAction SilentlyContinue |
        Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
    if (-not $signtool) { throw "לא נמצא signtool.exe. התקינו את Windows SDK, או הריצו בלי -CodeSigningThumbprint." }
}
else {
    Write-Warning "הגרסה נבנית בלי חתימת Authenticode: חלון האישור יציג 'מפרסם לא ידוע'. ראו docs/UPDATES.md."
}

function Invoke-CodeSignature([string[]]$Files) {
    if (-not $signtool) { return }
    foreach ($file in $Files) {
        & $signtool sign /sha1 $CodeSigningThumbprint /fd SHA256 /tr $TimestampUrl /td SHA256 /q $file
        if ($LASTEXITCODE -ne 0) { throw "חתימת Authenticode נכשלה על $file." }
        & $signtool verify /pa /q $file
        if ($LASTEXITCODE -ne 0) { throw "חתימת Authenticode על $file אינה מאומתת." }
    }
}

if (-not $OutputDirectory) { $OutputDirectory = Join-Path $repoRoot 'artifacts' }
$stage = Join-Path $OutputDirectory "app-$Version"

# Everything from an earlier build goes, and a file that will not go stops the build here. It
# used to be removed silently, so a file held open (the setup program still running, a virus
# scan) survived, and the build failed minutes later at Compress-Archive with "already exists"
# — or, worse, could have published a package beside a manifest of a different build.
if (Test-Path -LiteralPath $OutputDirectory) {
    try {
        Remove-Item -LiteralPath $OutputDirectory -Recurse -Force -ErrorAction Stop
    }
    catch {
        throw "לא ניתן למחוק את $OutputDirectory מבנייה קודמת: $($_.Exception.Message) " +
            "סגרו את תוכנת ההתקנה ואת כל חלון שפתוח על התיקייה, והריצו שוב."
    }
}
New-Item -ItemType Directory -Force -Path $stage | Out-Null

# --- 1. Build ------------------------------------------------------------------------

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
    # The version the running application reports, and the one an installation compares a
    # manifest against. A package whose assembly version is lower than the manifest claims
    # would be downloaded, installed, and then offered to itself again on the next check.
    "-p:Version=$Version",
    '-o', $stage
)
& dotnet @publishArgs | Out-Null
if ($LASTEXITCODE -ne 0) { throw "הבנייה נכשלה." }

# The update helper, the one executable an update ever runs as administrator. Native code,
# compiled ahead of time — see src/Ahabal.Updater for why. It needs the C++ toolchain, which
# a machine that has only ever built .NET may not have.
#
# vcvarsall.bat, which the NativeAOT linker step calls, runs vswhere.exe by bare name. The
# Build Tools installer does not put its folder on PATH, so on a fresh window the error text
# lands inside the linker's path and the link fails with "exited with code 123". This
# process only; the machine's PATH is left as it is.
$vsInstaller = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer'
if ((Test-Path -LiteralPath (Join-Path $vsInstaller 'vswhere.exe')) -and
    -not (Get-Command vswhere.exe -ErrorAction SilentlyContinue)) {
    $env:PATH = "$vsInstaller;$env:PATH"
}
Write-Host "בונה את רכיב העדכון (קוד מקומי)..." -ForegroundColor Cyan
& dotnet publish 'src\Ahabal.Updater\Ahabal.Updater.csproj' -c Release -r win-x64 "-p:Version=$Version" -o $stage | Out-Null
if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath "$stage\AhabalUpdater.exe")) {
    throw "בניית רכיב העדכון נכשלה. הוא נבנה כקוד מקומי (NativeAOT) ודורש את רכיב 'Desktop development with C++' של Visual Studio או של Build Tools. התקינו אותו פעם אחת והריצו שוב."
}

foreach ($ext in @('pdb', 'xml')) {
    Get-ChildItem -LiteralPath $stage -Filter "*.$ext" -File -Recurse -ErrorAction SilentlyContinue |
        ForEach-Object { Remove-Item -LiteralPath $_.FullName -Force }
}

# The demo launcher, byte-identical to the one install-local.ps1 writes. It is part of an
# installation, and a package without it would quietly delete it from every machine that
# updated — the demo shortcut on the desktop would stop working, with nothing to explain it.
$demo = @(
    '@echo off',
    'rem Demo mode - embedded fixtures, no smart card, no network, separate data.',
    'set AHABAL_FIXTURES=1',
    'set AHABAL_DATA_ROOT=%LOCALAPPDATA%\Ahabal-demo',
    'start "" "%~dp0AhabalHaMishpat.exe"'
) -join "`r`n"
[IO.File]::WriteAllText("$stage\demo-mode.cmd", "$demo`r`n", [Text.Encoding]::ASCII)

if (-not (Test-Path -LiteralPath "$stage\AhabalHaMishpat.exe")) {
    throw "הבנייה לא הפיקה AhabalHaMishpat.exe."
}
if (-not (Test-Path -LiteralPath "$stage\wwwroot\index.html")) {
    throw "הבנייה לא הפיקה את ממשק המשתמש (wwwroot\index.html חסר)."
}

Invoke-CodeSignature @("$stage\AhabalHaMishpat.exe", "$stage\AhabalUpdater.exe")

# --- 2. Package ----------------------------------------------------------------------

$zipName = "ahabal-$Version-win-x64.zip"
$zipPath = Join-Path $OutputDirectory $zipName

Write-Host "אורז..." -ForegroundColor Cyan
Compress-Archive -Path "$stage\*" -DestinationPath $zipPath -CompressionLevel Optimal

$digest = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
$size = (Get-Item -LiteralPath $zipPath).Length

# The setup program, from the very folder just zipped: a new installation and an updated one
# are then the same files, and neither can drift from the other.
# Inno signs the setup program and the uninstaller inside it during the build; here the result is
# only checked, so a setup program that came out unsigned stops the release rather than ships.
& (Join-Path $PSScriptRoot 'build-installer.ps1') -Version $Version -SourceDir $stage -OutputDirectory $OutputDirectory `
    -CodeSigningThumbprint $CodeSigningThumbprint -TimestampUrl $TimestampUrl
$setupPath = Join-Path $OutputDirectory "ahabal-setup-$Version.exe"
if (-not (Test-Path -LiteralPath $setupPath)) { throw "תוכנת ההתקנה לא נבנתה." }
if ($signtool) {
    & $signtool verify /pa /q $setupPath
    if ($LASTEXITCODE -ne 0) { throw "תוכנת ההתקנה נבנתה בלי חתימת Authenticode תקפה." }
}

# --- 3. Manifest ---------------------------------------------------------------------

$url = "https://github.com/$Repo/releases/latest/download/$zipName"

# ConvertTo-Json rather than a here-string: the notes are free Hebrew text and may contain a
# quotation mark, and hand-built JSON is how a release ends up with a manifest that no
# installation can parse — after it has been signed and published.
#
# Product, channel and expiry are signed with everything else, and an installation refuses a
# manifest without them: an old manifest served in place of this one is then noticed, rather
# than read as "up to date" (docs/SECURITY-AUDIT.md, S7).
$expires = (Get-Date).AddDays($ValidDays)
$manifestPath = Join-Path $OutputDirectory 'manifest.json'
Write-Manifest $manifestPath ([ordered]@{
    schema     = 1
    product    = 'ahabal'
    channel    = 'stable'
    version    = $Version
    releasedAt = (Get-Date).ToString('o')
    expiresAt  = $expires.ToString('o')
    notes      = $Notes
    package    = [ordered]@{
        url       = $url
        sizeBytes = $size
        sha256    = $digest
    }
})

# --- 4. Sign -------------------------------------------------------------------------

Write-Host "חותם..." -ForegroundColor Cyan
$signaturePath = Join-Path $OutputDirectory 'manifest.json.sig'
$fingerprint = Invoke-ManifestSignature $manifestPath $signaturePath

Remove-Item -LiteralPath $stage -Recurse -Force

Write-Host ""
Write-Host "מוכן ב-$OutputDirectory" -ForegroundColor Green
Write-Host "  ahabal-setup-$Version.exe  ($([math]::Round((Get-Item -LiteralPath $setupPath).Length / 1MB, 1)) MB)"
Write-Host "  $zipName  ($([math]::Round($size / 1MB, 1)) MB)"
Write-Host "  manifest.json  ·  manifest.json.sig  (בתוקף עד $($expires.ToString('dd.MM.yyyy')))"
Write-Host "  SHA-256: $digest"
Write-Host ""
Write-Host "נחתם במפתח $fingerprint — ודאו שהוא מופיע ב-ReleaseKeys.cs של הבנייה" -ForegroundColor Cyan
Write-Host "שהמשתמשים כבר מריצים, אחרת הם ידחו את העדכון הזה." -ForegroundColor Cyan
Write-Host "לפני $($expires.ToString('dd.MM.yyyy')) — שחררו גרסה, או הריצו: .\scripts\release.ps1 -Version $Version -Resign -Publish" -ForegroundColor Cyan

# --- 5. Publish ----------------------------------------------------------------------

if (-not $Publish) {
    Write-Host ""
    Write-Host "לא פורסם. להעלאה: הריצו שוב עם -Publish" -ForegroundColor Yellow
    return
}

Write-Host ""
Write-Host "מפרסם ל-$Repo..." -ForegroundColor Cyan

# The release page's text goes through a file, not an argument. Windows PowerShell 5.1 does not
# escape a double quote inside an argument it hands to a native program, so notes quoting a
# screen's name ("מה השתנה בכל גרסה") split into several arguments — and gh read the words as
# file names to upload: "no matches found for `השתנה`". UTF-8 without a BOM, so the page does
# not open with a stray character.
$releaseBodyPath = Join-Path $OutputDirectory 'release-notes.md'
[IO.File]::WriteAllText($releaseBodyPath, $releaseBody, (New-Object Text.UTF8Encoding $false))

# The tag is what "releases/latest/download/" resolves against, so creating it *is* the act
# of publishing: the moment this succeeds, every installation's next check finds this version.
& gh release create "v$Version" `
    $setupPath `
    $zipPath `
    $manifestPath `
    $signaturePath `
    --repo $Repo `
    --title "אהבל המשפט $Version" `
    --notes-file $releaseBodyPath

if ($LASTEXITCODE -ne 0) { throw "הפרסום נכשל." }

# The download page, from docs\RELEASES-README.md. Uploaded only when it differs, then read back:
# a page left describing an older version is what a new user installs from.
Write-Host "מעדכן את דף ההורדה בריפו השחרורים..." -ForegroundColor Cyan

$localReadme = [IO.File]::ReadAllBytes($releasesReadmePath)
$localReadmeB64 = [Convert]::ToBase64String($localReadme)

$currentReadme = (& gh api "repos/$Repo/contents/README.md") | Out-String | ConvertFrom-Json
if ($LASTEXITCODE -ne 0 -or -not $currentReadme.sha) { throw "לא ניתן היה לקרוא את ה-README הנוכחי מ-$Repo." }

$liveB64 = ($currentReadme.content -replace '\s', '')

if ($liveB64 -eq $localReadmeB64) {
    Write-Host "דף ההורדה כבר זהה ל-docs\RELEASES-README.md." -ForegroundColor Green
}
else {
    $putPath = Join-Path $OutputDirectory 'readme-put.json'
    $put = @{
        message = "README for $Version"
        content = $localReadmeB64
        sha     = $currentReadme.sha
        branch  = 'main'
    } | ConvertTo-Json
    [IO.File]::WriteAllText($putPath, $put, (New-Object Text.UTF8Encoding $false))

    & gh api -X PUT "repos/$Repo/contents/README.md" --input $putPath | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "הגרסה פורסמה, אבל עדכון דף ההורדה נכשל. הריצו את העדכון שוב לפני שמפנים אליו." }

    $check = (& gh api "repos/$Repo/contents/README.md") | Out-String | ConvertFrom-Json
    if (($check.content -replace '\s', '') -ne $localReadmeB64) {
        throw "דף ההורדה בריפו השחרורים אינו זהה ל-docs\RELEASES-README.md אחרי העדכון."
    }

    Write-Host "דף ההורדה עודכן ונבדק." -ForegroundColor Green
}

Write-Host ""
Write-Host "פורסם. כל התקנה תמצא את הגרסה בבדיקה הבאה שלה." -ForegroundColor Green

# --- 6. Source --------------------------------------------------------------------------
# The Certum Open Source certificate holds only while the code is public, so every release
# brings zomer-g/ahabal-hamishpat-source up to it — one clean commit, scanned, pushed only when
# Guy types the version back. A failure here is reported and nothing else: the release above
# is already out and correct.

Write-Host ""
try {
    & (Join-Path $PSScriptRoot 'publish-source.ps1') -Version $Version
}
catch {
    Write-Host "הגרסה פורסמה, אבל עדכון קוד המקור הציבורי לא הושלם: $($_.Exception.Message)" -ForegroundColor Yellow
    Write-Host "להשלמה: .\scripts\publish-source.ps1 -Version $Version" -ForegroundColor Yellow
}
