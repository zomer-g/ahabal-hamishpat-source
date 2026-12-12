; The setup program: one file a lawyer downloads, double-clicks, and is done with.
;
; Built by scripts\release.ps1 (and scripts\build-installer.ps1 on its own) from the same folder
; the update package is zipped from, so what the setup program installs and what an update
; later puts over it are the same files. See docs\INSTALLER.md.
;
; Two roads, chosen on the first screen:
;
;   מהירה    Program Files, shortcuts, open at the end. The screens after the choice are the
;            progress bar and the last one — nothing else to read or press.
;   מותאמת   The folder, the desktop shortcut and a summary before installing; the program
;            then opens on the full first-run wizard, where the archive's location is chosen.
;
; Program Files means an administrator approval, once here and once for each update. That is
; deliberate: a folder only an administrator can write is a folder nothing else on the machine
; can plant code in. See src\Ahabal.Core\Updates\ElevatedUpdate.cs for how updates get there.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\artifacts\app"
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts"
#endif

#define AppName "אהבל המשפט"
#define AppExe "AhabalHaMishpat.exe"

[Setup]
; Never change this. It is how a later setup program finds this installation to upgrade it,
; and how Windows' list of installed apps knows the two are one program.
AppId={{6F1E2C7A-3B54-4C0D-9A8E-2D7B5F41C9A3}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppName}
AppPublisherURL=https://github.com/zomer-g/ahabal-releases
AppSupportURL=https://github.com/zomer-g/ahabal-releases
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\Ahabal
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
DisableWelcomePage=yes
UsePreviousAppDir=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputDir={#OutputDir}
OutputBaseFilename=ahabal-setup-{#AppVersion}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
; A running copy holds the executable and the web bundle open. Windows' Restart Manager asks it
; to close rather than the install failing halfway with a locked file.
CloseApplications=yes
RestartApplications=no
SetupLogging=yes
; Authenticode, when build-installer.ps1 is given a certificate: it defines SignSetup and passes
; the signtool command as /Sahabal=…. Inno then signs both the setup program and the uninstaller
; it writes into the installation (unins000.exe), which is created during the build and so cannot
; be signed afterwards. Smart App Control blocks an unsigned uninstaller just as it blocks an
; unsigned program, and a lawyer would then be unable to remove the program.
#ifdef SignSetup
SignTool=ahabal
SignedUninstaller=yes
#endif

[Languages]
Name: "he"; MessagesFile: "compiler:Languages\Hebrew.isl"

[CustomMessages]
he.TypeCaption=סוג ההתקנה
he.TypeDescription=כמה שאלות לשאול אתכם?
he.TypeLabel=ההתקנה המהירה מתאימה כמעט לכולם. אפשר לשנות כל דבר אחר כך, בהגדרות של התוכנה.
he.TypeQuick=התקנה מהירה (מומלץ) — לתיקיית Program Files, עם קיצורי דרך בשולחן העבודה ובתפריט התחל. בסיום התוכנה נפתחת, מזהה את הכרטיס, סורקת את התיקים שלכם ומתחילה לסנכרן.
he.TypeCustom=התקנה מותאמת אישית — בחירת תיקיית ההתקנה וקיצורי הדרך, ובהפעלה הראשונה גם היכן יישמרו התיקים והמסמכים ואיך תתחברו לנט המשפט.
he.DesktopIcon=קיצור דרך בשולחן העבודה
he.LaunchApp=פתחו את אהבל המשפט ועברו להגדרה הראשונה
he.DemoShortcut={#AppName} - הדגמה

[Tasks]
Name: "desktopicon"; Description: "{cm:DesktopIcon}"

[InstallDelete]
; The subtrees the package owns completely — the same two UpdateApplier mirrors. The web
; bundles are named by a hash of their contents, so installing over an earlier version would
; otherwise leave its bundles beside the new ones, and nothing but index.html would say which
; is live. Cleared before the copy, inside the same install, so the program is never left
; without an interface. Nothing else in the folder is touched.
Type: filesandordirs; Name: "{app}\wwwroot"
Type: filesandordirs; Name: "{app}\fixtures"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"
Name: "{autoprograms}\{#AppName}\{cm:DemoShortcut}"; Filename: "{app}\demo-mode.cmd"; WorkingDir: "{app}"; IconFilename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
; As the person who started the setup program, not as the administrator who approved it. The
; application keeps a court archive, a WebView2 profile and the card session under the account
; it runs as, and an administrator's account is the wrong one for all three.
Filename: "{app}\{#AppExe}"; Parameters: "--setup={code:SetupModeArg}"; Description: "{cm:LaunchApp}"; Flags: nowait postinstall runasoriginaluser skipifsilent

[UninstallDelete]
; What an update leaves in the folder: the executable it displaced, and its work folder if it
; was interrupted. Nothing outside the program's own folder — the cases are the lawyer's.
Type: files; Name: "{app}\*.old"
Type: files; Name: "{app}\.update.zip"
Type: filesandordirs; Name: "{app}\.update"

[Code]
var
  TypePage: TInputOptionWizardPage;

function IsQuick: Boolean;
begin
  Result := TypePage.Values[0];
end;

function SetupModeArg(Param: String): String;
begin
  if IsQuick then
    Result := 'quick'
  else
    Result := 'custom';
end;

{ On the quick road the next press installs, so the button says so. }
procedure UpdateNextCaption;
begin
  if WizardForm.CurPageID = TypePage.ID then
  begin
    if IsQuick then
      WizardForm.NextButton.Caption := SetupMessage(msgButtonInstall)
    else
      WizardForm.NextButton.Caption := SetupMessage(msgButtonNext);
  end;
end;

procedure TypeClicked(Sender: TObject);
begin
  UpdateNextCaption;
end;

procedure InitializeWizard;
begin
  TypePage := CreateInputOptionPage(wpWelcome,
    CustomMessage('TypeCaption'), CustomMessage('TypeDescription'),
    CustomMessage('TypeLabel'), True, False);
  TypePage.Add(CustomMessage('TypeQuick'));
  TypePage.Add(CustomMessage('TypeCustom'));
  TypePage.Values[0] := True;
  TypePage.CheckListBox.OnClickCheck := @TypeClicked;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  UpdateNextCaption;
end;

{ The quick road skips every question it has an answer to. The folder is Program Files, the
  shortcut is made, and there is nothing to summarise before installing. }
function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := IsQuick and
    ((PageID = wpSelectDir) or (PageID = wpSelectTasks) or (PageID = wpReady));
end;
