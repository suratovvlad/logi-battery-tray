[Setup]
AppId={{942763CE-5FA8-49F2-A877-F820957148BD}
AppName=Logi Battery Tray
AppVersion={#AppVersion}
AppPublisher=suratovvlad
AppPublisherURL=https://github.com/suratovvlad/logi-battery-tray
AppSupportURL=https://github.com/suratovvlad/logi-battery-tray/issues
AppUpdatesURL=https://github.com/suratovvlad/logi-battery-tray/releases/latest
DefaultDirName={localappdata}\Programs\Logi Battery Tray
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.22000
WizardStyle=modern
OutputBaseFilename=LogiBatteryTray-Setup-x64
Compression=lzma2/fast
SolidCompression=yes
UninstallDisplayIcon={app}\LogiBatteryTray-WinUI.exe
AppMutex=Local\LogiBatteryTray.WinUI

[Files]
Source: "{#AppBinary}"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Logi Battery Tray"; Filename: "{app}\LogiBatteryTray-WinUI.exe"

[Run]
Filename: "{app}\LogiBatteryTray-WinUI.exe"; Description: "Open Logi Battery Tray"; Flags: nowait postinstall skipifsilent

[Code]
procedure CurUninstallStepChanged(Step: TUninstallStep);
var
  Command: String;
  Key, Name, InstalledApp: String;
begin
  if Step <> usUninstall then
    Exit;

  Key := 'Software\Microsoft\Windows\CurrentVersion\Run';
  Name := 'LogiBatteryTray';
  InstalledApp := '"' + ExpandConstant('{app}\LogiBatteryTray-WinUI.exe') + '" --tray';
  if RegQueryStringValue(HKCU, Key, Name, Command) and (CompareText(Command, InstalledApp) = 0) then
    RegDeleteValue(HKCU, Key, Name);
end;
