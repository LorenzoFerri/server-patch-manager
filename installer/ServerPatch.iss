; Build with Build-Setup.ps1. All input downloads happen on the build machine.
#define Output "..\artifacts"
#define Inputs Output + "\prerequisites"
#define App "..\src\App\bin\Release\net462"
#define Choco "chocolatey-2.8.0.0.msi"

[Setup]
AppId={{03608928-9C40-4208-A021-B53A1E526546}
AppName=Server Patch Manager
AppVersion={#ProductVersion}
AppSupportURL=https://github.com/LorenzoFerri/server-patch-manager
DefaultDirName={autopf}\Server Patch Manager
UninstallDisplayName=Server Patch Manager {#ProductVersion}
PrivilegesRequired=admin
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=6.1sp1
UsePreviousAppDir=no
DisableWelcomePage=yes
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
DisableFinishedPage=yes
ShowLanguageDialog=no
ChangesEnvironment=yes
CloseApplications=no
RestartApplications=no
SetupLogging=yes
OutputDir={#Output}
OutputBaseFilename=ServerPatchManager-Setup
Compression=zip
SolidCompression=no
WizardStyle=modern

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "it"; MessagesFile: "compiler:Languages\Italian.isl"
Name: "de"; MessagesFile: "compiler:Languages\German.isl"
Name: "fr"; MessagesFile: "compiler:Languages\French.isl"

[Files]
Source: "{#Output}\ServerPatchLegacyAudit.exe"; DestDir: "{app}"; Flags: ignoreversion; Check: not Modern
Source: "{#Inputs}\ndp48.exe"; Flags: dontcopy
Source: "{#Inputs}\{#Choco}"; Flags: dontcopy
Source: "{#App}\ServerPatch.exe"; DestDir: "{app}"; Flags: ignoreversion; Check: Modern
Source: "{#App}\ServerPatch.exe.config"; DestDir: "{app}"; Flags: ignoreversion; Check: Modern
Source: "{#App}\ServerPatch.Core.dll"; DestDir: "{app}"; Flags: ignoreversion; Check: Modern
Source: "{#App}\ServerPatch.Windows.dll"; DestDir: "{app}"; Flags: ignoreversion; Check: Modern
Source: "{#App}\ServerPatch.Desktop.dll"; DestDir: "{app}"; Flags: ignoreversion; Check: Modern
Source: "notices\*"; DestDir: "{app}\notices"; Flags: ignoreversion; Check: Modern
#ifdef ArchiveDigest
Source: "{#Output}\customer\Feed\*.nupkg"; DestDir: "{tmp}\Deployment\Feed"; Flags: deleteafterinstall; Check: Modern
Source: "{#Output}\customer\Feed\SHA256SUMS"; DestDir: "{tmp}\Deployment\Feed"; Flags: deleteafterinstall; Check: Modern
#ifdef IncludeProfile
Source: "{#Output}\customer\profile.json"; DestDir: "{tmp}\Deployment"; Flags: deleteafterinstall; Check: Modern
#endif
#endif

[Icons]
Name: "{commonprograms}\Server Patch Manager"; Filename: "{app}\ServerPatchLegacyAudit.exe"; Check: not Modern
Name: "{commondesktop}\Server Patch Manager"; Filename: "{app}\ServerPatchLegacyAudit.exe"; Check: not Modern
Name: "{commonprograms}\Server Patch Manager"; Filename: "{app}\ServerPatch.exe"; Check: Modern
Name: "{commondesktop}\Server Patch Manager"; Filename: "{app}\ServerPatch.exe"; Check: Modern

[Run]
Filename: "{app}\ServerPatchLegacyAudit.exe"; WorkingDir: "{app}"; Flags: nowait runascurrentuser skipifsilent; Check: not Modern
Filename: "{app}\ServerPatch.exe"; WorkingDir: "{app}"; Flags: nowait runascurrentuser skipifsilent; Check: Modern

[Code]
const
  EnvironmentKey = 'SYSTEM\CurrentControlSet\Control\Session Manager\Environment';

function Modern: Boolean;
var
  Version: TWindowsVersion;
begin
  GetWindowsVersionEx(Version);
  Result := (Version.Major >= 10) and (Version.Build >= 14393);
end;

function MachineChocolatey: String;
begin
  if not RegQueryStringValue(HKLM64, EnvironmentKey, 'ChocolateyInstall', Result) then
    Result := '';
end;

function CheckChocolatey: String;
var
  Root, Binary: String;
  Code: Integer;
  Output: TExecOutput;
begin
  Result := 'A compatible machine installation of Chocolatey CLI 2.x could not be confirmed. Check ChocolateyInstall and the setup log.';
  Root := MachineChocolatey;
  if (Length(Root) < 3) or (Copy(Root, 2, 2) <> ':\') then exit;
  Binary := AddBackslash(Root) + 'bin\choco.exe';
  if not FileExists(Binary) then exit;
  if not ExecAndCaptureOutput(Binary, '--version', Root, SW_HIDE, ewWaitUntilTerminated, Code, Output) then exit;
  if (Code <> 0) or Output.Error or (GetArrayLength(Output.StdOut) <> 1) then exit;
  if Copy(Trim(Output.StdOut[0]), 1, 2) <> '2.' then exit;
  Log('Verified Chocolatey ' + Trim(Output.StdOut[0]));
  Result := '';
end;

function InstallDependency(const LabelText, ProgramPath, Arguments: String): String;
var
  Code: Integer;
begin
  Result := '';
  WizardForm.PreparingLabel.Caption := LabelText;
  Log(LabelText);
  if not Exec(ProgramPath, Arguments, ExpandConstant('{tmp}'), SW_HIDE, ewWaitUntilTerminated, Code) then
    Result := LabelText + ' failed. ' + SysErrorMessage(Code)
  else if (Code = 3010) or (Code = 1641) then
    Result := 'Windows requires a restart. Restart when safe and open this setup file again. No restart was requested by Server Patch Manager.'
  else if Code <> 0 then
    Result := LabelText + ' failed with exit code ' + IntToStr(Code) + '. Check the setup log.';
  Log('Exit code ' + IntToStr(Code));
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Version, Root: String;
begin
  Result := '';
  if not Modern then exit;
  if not RegQueryStringValue(HKLM64, 'SOFTWARE\Microsoft\PowerShell\3\PowerShellEngine', 'PowerShellVersion', Version)
    or (Copy(Version, 1, 3) <> '5.1')
    or not FileExists(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe')) then
  begin
    Result := 'This setup requires the Windows PowerShell 5.1 component.';
    exit;
  end;
  Root := MachineChocolatey;
  if (Root = '') and DirExists(ExpandConstant('{commonappdata}\chocolatey')) then
  begin
    Result := 'An existing Chocolatey directory has no machine registration. Repair the installation before continuing.';
    exit;
  end;
  if not IsDotNetInstalled(net48, 0) then
  begin
    ExtractTemporaryFile('ndp48.exe');
    Result := InstallDependency('Installing .NET Framework 4.8', ExpandConstant('{tmp}\ndp48.exe'),
      '/passive /norestart /ChainingPackage ServerPatchManager');
    if Result <> '' then exit;
    if not IsDotNetInstalled(net48, 0) then
    begin
      Result := '.NET Framework 4.8 could not be confirmed. Check the Windows installer log.';
      exit;
    end;
  end;
  if Root = '' then
  begin
    ExtractTemporaryFile('{#Choco}');
    Result := InstallDependency('Installing Chocolatey CLI', ExpandConstant('{sys}\msiexec.exe'),
      ExpandConstant('/i "{tmp}\{#Choco}" /qn /norestart REBOOT=ReallySuppress'));
    if Result <> '' then exit;
  end;
  Result := CheckChocolatey;
end;

#ifdef ArchiveDigest
procedure CurStepChanged(CurStep: TSetupStep);
var
  Code: Integer;
begin
  if (CurStep <> ssPostInstall) or not Modern then exit;
  if not Exec(ExpandConstant('{app}\ServerPatch.exe'),
    ExpandConstant('provision "{tmp}\Deployment" {#ArchiveDigest}'), ExpandConstant('{app}'),
    SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then
    RaiseException('The approved archive could not be imported. Check the package manifest and active maintenance sessions.');
end;
#endif
