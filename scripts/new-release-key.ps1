<#
.SYNOPSIS
    Generates the signing key that update packages are published under. Run once, ever.

.DESCRIPTION
    The whole trust model of the update channel rests on this key, so it is worth being
    plain about what it is for. The application authenticates a lawyer to נט המשפט with a
    smart card and keeps privileged court documents on disk. A channel able to put new code
    on that machine is therefore the highest-value target in the product, and TLS alone does
    not cover it: HTTPS proves who served the bytes, not who wrote them, and the release
    host is a third party with its own compromise modes.

    So every manifest is signed here, offline, with a key that never reaches the release
    host, the source repository or a build machine. Someone who takes over the GitHub
    account, the repository or the network still cannot install anything, because none of
    those holds this file.

    Two rules follow, and they are not ceremony:

      1. **The private key never goes into the repository.** The default path below is
         outside it deliberately. If it is ever committed, it is burned — generate a new one
         and rotate.

      2. **Back it up somewhere you will still have in five years.** Losing it does not
         break the installed application, but it ends the update channel: every installation
         will refuse every future release, and the only way back is a build with a new key
         in it, installed by hand on every machine.

    The public half is printed at the end, ready to paste into ReleaseKeys.cs. That constant
    is what an installation checks against — putting it in the source is the point, because
    it means the trust anchor ships inside the signed executable rather than being fetched
    from anywhere.

    ECDSA over NIST P-256 with SHA-256. Chosen because .NET has verified it in the box since
    .NET Core 3.0 with no package to trust, and because a 64-byte signature keeps the
    detached .sig file trivially small.

.PARAMETER Path
    Where to write the private key. Outside the repository, and it must stay that way.

.PARAMETER Force
    Overwrite an existing key file. Ends the update channel for every installation that
    trusts the old key, so it is never the default.

.PARAMETER Encrypt
    Encrypt the existing key at -Path with a passphrase, in place. The key does not change, so
    neither does what installations trust. Run once on a key made before keys were encrypted;
    release.ps1 refuses to sign with a plain one (docs/SECURITY-AUDIT.md, S9).

.PARAMETER Backup
    Make the backup key: a second key, kept offline, whose public half ships in every build so
    that a lost or exposed main key is a key change rather than the end of the update channel.
    Give -Path a removable drive — not this disk — and keep the drive somewhere safe.

.EXAMPLE
    .\scripts\new-release-key.ps1

.EXAMPLE
    .\scripts\new-release-key.ps1 -Encrypt

.EXAMPLE
    .\scripts\new-release-key.ps1 -Backup -Path E:\ahabal-backup-signing-key.pem
#>
[CmdletBinding()]
param(
    [string]$Path = "$env:USERPROFILE\.ahabal\release-signing-key.pem",
    [switch]$Force,
    [switch]$Encrypt,
    [switch]$Backup
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8

# A key inside the working tree is a key one `git add -A` away from being public, and a
# signing key that has been public once is not a signing key any more. Refused rather than
# warned about.
$repo = (Resolve-Path (Split-Path -Parent $PSScriptRoot)).Path
$full = [IO.Path]::GetFullPath($Path)

if ($full.StartsWith($repo.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw "המפתח הפרטי לא ייכתב לתוך תיקיית הקוד ($repo). בחרו נתיב מחוץ לה."
}

$env:Path += ";$env:LOCALAPPDATA\Microsoft\dotnet"
$env:DOTNET_NOLOGO = '1'

if ($Encrypt) {
    if (-not (Test-Path -LiteralPath $full)) { throw "לא נמצא מפתח ב-$full." }
    Write-Host "מצפין את המפתח ב-$full. בחרו סיסמה ארוכה ושמרו אותה במנהל סיסמאות — בלעדיה המפתח אבוד." -ForegroundColor Cyan
    & dotnet run (Join-Path $PSScriptRoot 'release-crypto.cs') -- encrypt $full
    if ($LASTEXITCODE -ne 0) { throw "ההצפנה נכשלה. הקובץ לא שונה." }
    Write-Host ""
    Write-Host "המפתח מוצפן. release.ps1 ישאל את הסיסמה בכל שחרור." -ForegroundColor Green
    Write-Host "אם היה לו גיבוי לא מוצפן — מחקו אותו או הצפינו גם אותו." -ForegroundColor Yellow
    return
}

if ($Backup -and -not $PSBoundParameters.ContainsKey('Path')) {
    throw "מפתח הגיבוי נשמר מחוץ למחשב הזה. ציינו -Path על כונן נשלף, למשל -Path E:\ahabal-backup-signing-key.pem."
}

if ((Test-Path -LiteralPath $full) -and -not $Force) {
    Write-Host "כבר קיים מפתח ב-$full." -ForegroundColor Yellow
    Write-Host "יצירת מפתח חדש תנתק כל התקנה שסומכת על הישן. אם זו הכוונה: -Force." -ForegroundColor Yellow
    exit 1
}

New-Item -ItemType Directory -Force -Path (Split-Path -Parent $full) | Out-Null

# The key itself is generated in C#, not here.
#
# Windows PowerShell 5.1 is .NET Framework 4.8, and every API this needs arrived later:
# ExportSubjectPublicKeyInfo in .NET Core 3.0, ExportECPrivateKeyPem in .NET 7. Written
# inline, this script parses cleanly and then fails at the moment of generating the key —
# and PowerShell 7, which would have them, is not a prerequisite of this repository.
Write-Host "בחרו סיסמה ארוכה למפתח ושמרו אותה במנהל סיסמאות. המפתח נשמר מוצפן בה, ובלעדיה הוא אבוד." -ForegroundColor Cyan
$output = & dotnet run (Join-Path $PSScriptRoot 'release-crypto.cs') -- newkey $full
if ($LASTEXITCODE -ne 0) { throw "יצירת המפתח נכשלה." }

$publicKey  = ($output | Where-Object { $_ -like 'PUBLIC *' })      -replace '^PUBLIC ', ''
$fingerprint = ($output | Where-Object { $_ -like 'FINGERPRINT *' }) -replace '^FINGERPRINT ', ''

if (-not $publicKey) { throw "יצירת המפתח לא החזירה מפתח ציבורי." }

# Readable by this account only — and encrypted with the passphrase as well. Permissions alone
# do not tell the release author from anything else running as them (an npm install script,
# a tool with shell access); the passphrase does. Not DPAPI: DPAPI opens for any process of
# this account, which is the case the passphrase is for.
try {
    $acl = Get-Acl -LiteralPath $full
    $acl.SetAccessRuleProtection($true, $false)
    $acl.SetAccessRule((New-Object Security.AccessControl.FileSystemAccessRule(
        [Security.Principal.WindowsIdentity]::GetCurrent().Name, 'FullControl', 'Allow')))
    Set-Acl -LiteralPath $full -AclObject $acl
}
catch {
    # A USB drive formatted FAT or exFAT has no permissions to set. The backup key is
    # protected by its passphrase and by where the drive is kept.
    if (-not $Backup) { throw }
}

Write-Host ""
Write-Host "המפתח הפרטי נכתב ל:" -ForegroundColor Green
Write-Host "  $full"
Write-Host ""
Write-Host "  · אל תכניסו אותו ל-git, לענן משותף או לשרת." -ForegroundColor Yellow
Write-Host "  · גבו אותו. אובדן שלו מסיים את ערוץ העדכונים לכל ההתקנות." -ForegroundColor Yellow
Write-Host ""
Write-Host "טביעת אצבע ציבורית: $fingerprint" -ForegroundColor Cyan
Write-Host ""
if ($Backup) {
    Write-Host "זה מפתח הגיבוי. הוסיפו את השורה הבאה ל-TrustedPublicKeys ב-src\Ahabal.Core\Updates\ReleaseKeys.cs," -ForegroundColor Cyan
    Write-Host "מתחת למפתח הראשי, ובנו את הגרסה הבאה. משם והלאה כל התקנה תסמוך גם עליו." -ForegroundColor Cyan
    Write-Host "את הכונן הוציאו ושמרו במקום אחר מהמחשב. לא חותמים במפתח הזה עד שהראשי אבד או נחשף." -ForegroundColor Yellow
    Write-Host ""
    Write-Host "        `"$publicKey`","
    Write-Host ""
    return
}

Write-Host "הדביקו את השורה הבאה ב-src\Ahabal.Core\Updates\ReleaseKeys.cs," -ForegroundColor Cyan
Write-Host "בתוך TrustedPublicKeys, ובנו מחדש — רק אז התוכנה תוכל לאמת עדכונים:" -ForegroundColor Cyan
Write-Host ""
Write-Host "        `"$publicKey`","
Write-Host ""
