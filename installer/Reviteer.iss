#ifndef PayloadRoot
  #error Define PayloadRoot with the staged desktop and bridge builds.
#endif
#ifndef ReleaseVersion
  #error Define ReleaseVersion with the release version.
#endif

[Setup]
AppId={{59924221-B3EE-48EB-B71E-49449EC60984}
AppName=Reviteer
AppVersion={#ReleaseVersion}
DefaultDirName={localappdata}\Programs\Reviteer
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputBaseFilename=Reviteer-Setup-{#ReleaseVersion}
Compression=lzma2
SolidCompression=yes
UninstallDisplayIcon={app}\desktop\Reviteer.Desktop.exe
CloseApplications=yes
CloseApplicationsFilter=Reviteer.Desktop.exe,Reviteer.RevitBridge.dll
RestartApplications=no
SignedUninstaller=yes
#ifdef SignToolName
SignTool={#SignToolName}
#endif

[Files]
Source: "{#PayloadRoot}\desktop\*"; DestDir: "{app}\desktop"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#PayloadRoot}\bridge\*"; DestDir: "{app}\bridge"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{tmp}\2025.addin"; DestDir: "{userappdata}\Autodesk\Revit\Addins\2025"; DestName: "Reviteer.addin"; Flags: external ignoreversion; Check: HasManifest('2025')
Source: "{tmp}\2026.addin"; DestDir: "{userappdata}\Autodesk\Revit\Addins\2026"; DestName: "Reviteer.addin"; Flags: external ignoreversion; Check: HasManifest('2026')
Source: "{tmp}\2027.addin"; DestDir: "{userappdata}\Autodesk\Revit\Addins\2027"; DestName: "Reviteer.addin"; Flags: external ignoreversion; Check: HasManifest('2027')

[Icons]
Name: "{userprograms}\Reviteer"; Filename: "{app}\desktop\Reviteer.Desktop.exe"; WorkingDir: "{app}\desktop"

[Code]
const
  DotNetDownloadUrl = 'https://dotnet.microsoft.com/download/dotnet/10.0/runtime';

function HasDesktopRuntime10(): Boolean;
var
  Names: TArrayOfString;
  I: Integer;
begin
  Result := False;
  if RegGetValueNames(HKLM64, 'SOFTWARE\dotnet\Setup\InstalledVersionsd\sharedfx\Microsoft.WindowsDesktop.App', Names) then
    for I := 0 to GetArrayLength(Names) - 1 do
      if Pos('10.', Names[I]) = 1 then
      begin
        Result := True;
        Exit;
      end;
end;

function IsRevitRunning(): Boolean;
var
  ResultCode: Integer;
begin
  Result := Exec(ExpandConstant('{sys}\cmd.exe'),
    '/C tasklist /FI "IMAGENAME eq Revit.exe" /NH | find /I "Revit.exe"',
    '', SW_HIDE, ewWaitUntilTerminated, ResultCode) and (ResultCode = 0);
end;

function InitializeSetup(): Boolean;
var
  ErrorCode: Integer;
begin
  Result := True;
  if not HasDesktopRuntime10() then
  begin
    Log('.NET 10 Desktop Runtime (x64) was not found.');
    if not WizardSilent() then
      if MsgBox('Reviteer needs the x64 .NET 10 Desktop Runtime, which was not found on this PC. ' +
          'Reviteer will not start without it.' + #13#10#13#10 +
          'Open the Microsoft download page now and cancel setup? Choose No to install anyway and add the runtime later.',
          mbConfirmation, MB_YESNO) = IDYES then
      begin
        ShellExec('open', DotNetDownloadUrl, '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode);
        Result := False;
        Exit;
      end;
  end;
  if IsRevitRunning() then
  begin
    Log('Revit is running; its Reviteer add-in files may be locked.');
    if not WizardSilent() then
      MsgBox('Revit is running. Close Revit before continuing so setup can update the Reviteer add-in. ' +
        'Setup will offer to close applications that lock Reviteer files.', mbInformation, MB_OK);
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
begin
  if CurUninstallStep <> usPostUninstall then
    Exit;
  DataDir := ExpandConstant('{localappdata}\Reviteer');
  if UninstallSilent() or not DirExists(DataDir) then
    Exit;
  if MsgBox('Also delete your Reviteer settings, templates, overrides and logs in' + #13#10 +
      DataDir + '?', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
    DelTree(DataDir, True, True, True);
end;

function RevitRuntime(const ExePath: String; Year: Integer): String;
var
  Major, Minor, Revision, Build: Word;
begin
  Result := '';
  if not GetVersionComponents(ExePath, Major, Minor, Revision, Build) then
    Exit;
  if Major <> Year - 2000 then
    Exit;
  if (Year = 2027) or (Minor >= 5) then
    Result := 'net10.0-windows'
  else
    Result := 'net8.0-windows';
end;

function DetectRuntime(Year: Integer): String;
var
  YearText, Key, Location, DisplayName: String;
  Entries: TArrayOfString;
  I: Integer;
begin
  YearText := IntToStr(Year);
  Result := RevitRuntime(
    ExpandConstant('{commonpf64}\Autodesk\Revit ' + YearText + '\Revit.exe'), Year);
  if Result <> '' then
    Exit;

  Key := 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\';
  if RegGetSubkeyNames(HKLM64, Key, Entries) then
    for I := 0 to GetArrayLength(Entries) - 1 do
      if RegQueryStringValue(HKLM64, Key + Entries[I], 'DisplayName', DisplayName) and
         (CompareText(DisplayName, 'Autodesk Revit ' + YearText) = 0) and
         RegQueryStringValue(HKLM64, Key + Entries[I], 'InstallLocation', Location) and
         (Location <> '') then
      begin
        Result := RevitRuntime(AddBackslash(Location) + 'Revit.exe', Year);
        if Result <> '' then
          Exit;
      end;
end;

function HasManifest(Year: String): Boolean;
begin
  Result := FileExists(ExpandConstant('{tmp}\' + Year + '.addin'));
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Year: Integer;
  YearText, Runtime, AssemblyPath, Manifest, ManifestPath: String;
begin
  Result := '';
  for Year := 2025 to 2027 do
  begin
    YearText := IntToStr(Year);
    ManifestPath := ExpandConstant('{tmp}\' + YearText + '.addin');
    Runtime := DetectRuntime(Year);
    if Runtime = '' then
    begin
      if DirExists(ExpandConstant('{userappdata}\Autodesk\Revit\Addins\' + YearText)) then
        Log('Revit ' + YearText + ' Addins folder exists, but the installed product version could not be verified.');
    end
    else
    begin
      Log('Revit ' + YearText + ' bridge target: ' + Runtime);
      AssemblyPath := ExpandConstant('{app}\bridge\' + YearText + '\' + Runtime + '\Reviteer.RevitBridge.dll');
      StringChangeEx(AssemblyPath, '&', '&amp;', True);
      StringChangeEx(AssemblyPath, '<', '&lt;', True);
      StringChangeEx(AssemblyPath, '>', '&gt;', True);
      Manifest := '<?xml version="1.0" encoding="utf-8"?>' + #13#10 +
        '<RevitAddIns><AddIn Type="Application"><Name>Reviteer</Name>' +
        '<Assembly>' + AssemblyPath + '</Assembly>' +
        '<AddInId>F8B5F81E-1B03-4975-BA5F-FF3E88D15F26</AddInId>' +
        '<FullClassName>Reviteer.RevitBridge.ReviteerApplication</FullClassName>' +
        '<VendorId>RVTR</VendorId><VendorDescription>Reviteer CAD-to-Revit bridge</VendorDescription>' +
        '</AddIn></RevitAddIns>';
      if not SaveStringToFile(ManifestPath, Utf8Encode(Manifest), False) then
      begin
        Result := 'Could not prepare the Reviteer add-in manifest for Revit ' + YearText + '.';
        Exit;
      end;
    end;
  end;
end;
