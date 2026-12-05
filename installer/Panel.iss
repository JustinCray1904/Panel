; Panel installer - built by GitHub Actions with Inno Setup.
; Version is passed on the command line:  ISCC /DMyAppVersion=1.2.3 installer\Panel.iss
#ifndef MyAppVersion
  #define MyAppVersion "0.0.0"
#endif

[Setup]
AppId={{8F3B8C2E-6B1D-4C7A-9E55-0D5E7A1C2B11}
AppName=Panel
AppVersion={#MyAppVersion}
AppVerName=Panel {#MyAppVersion}
AppPublisher=Panel
AppComments=A fast, offline-first comic and manga reader
VersionInfoVersion={#MyAppVersion}.0
DefaultDirName={autopf}\Panel
DefaultGroupName=Panel
AllowNoIcons=yes
UninstallDisplayName=Panel
UninstallDisplayIcon={app}\Panel.exe
SetupIconFile=..\src\Panel.Desktop\Assets\icon.ico
WizardStyle=modern
WizardImageFile=wizard-large.bmp
WizardSmallImageFile=wizard-small.bmp
OutputDir=..\Releases
OutputBaseFilename=Panel-Setup-{#MyAppVersion}
Compression=lzma2/ultra64
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Installs just for you (no admin prompt) unless you pick "all users" in the dialog.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ChangesAssociations=yes
CloseApplications=yes
RestartApplications=no
DisableWelcomePage=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Messages]
WelcomeLabel1=Welcome to Panel
WelcomeLabel2=This will install Panel {#MyAppVersion} on your computer.%n%nPanel is a fast, offline-first reader for comics and manga. Your library stays on your machine.%n%nClick Next to continue.
FinishedHeadingLabel=Panel is ready

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Shortcuts:"
Name: "assoc"; Description: "Open &.cbz and .cbt comic files with Panel"; GroupDescription: "File types:"

[Files]
Source: "..\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\Panel"; Filename: "{app}\Panel.exe"
Name: "{group}\Uninstall Panel"; Filename: "{uninstallexe}"
Name: "{autodesktop}\Panel"; Filename: "{app}\Panel.exe"; Tasks: desktopicon

[Registry]
; File associations (per-user or per-machine depending on how it was installed)
Root: HKA; Subkey: "Software\Classes\.cbz\OpenWithProgids"; ValueType: string; ValueName: "Panel.Comic"; ValueData: ""; Flags: uninsdeletevalue; Tasks: assoc
Root: HKA; Subkey: "Software\Classes\.cbt\OpenWithProgids"; ValueType: string; ValueName: "Panel.Comic"; ValueData: ""; Flags: uninsdeletevalue; Tasks: assoc
Root: HKA; Subkey: "Software\Classes\Panel.Comic"; ValueType: string; ValueName: ""; ValueData: "Comic book archive"; Flags: uninsdeletekey; Tasks: assoc
Root: HKA; Subkey: "Software\Classes\Panel.Comic\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\Panel.exe,0"; Tasks: assoc
Root: HKA; Subkey: "Software\Classes\Panel.Comic\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\Panel.exe"" ""%1"""; Tasks: assoc

[Run]
Filename: "{app}\Panel.exe"; Description: "Launch Panel"; Flags: nowait postinstall skipifsilent

[Code]
// On uninstall, offer to remove the library data (progress, bookmarks, covers) too.
procedure CurrentUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if (CurUninstallStep = usPostUninstall) and (not UninstallSilent) then
  begin
    if MsgBox('Panel has been removed.' + #13#10#13#10 +
              'Do you also want to delete your library data (reading progress, bookmarks and cover thumbnails)?' + #13#10 +
              'Your comic files are never touched. Choose No to keep this data in case you reinstall.',
              mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
      DelTree(ExpandConstant('{localappdata}\Panel'), True, True, True);
  end;
end;
