Unicode true
ManifestSupportedOS all
RequestExecutionLevel admin
!include x64.nsh
!include "Prerequisites.nsh"

!define Product "Server Patch Manager"
!define App "..\src\App\bin\Release\net462"
!define Inputs "..\artifacts\prerequisites"
; Keep a single Programs and Features entry when upgrading the original preview.
!define UninstallKey "Software\Microsoft\Windows\CurrentVersion\Uninstall\{03608928-9C40-4208-A021-B53A1E526546}_is1"

Name "${Product}"
OutFile "..\artifacts\ServerPatchManager-Setup.exe"
CRCCheck force
AutoCloseWindow true
Page instfiles
UninstPage uninstConfirm
UninstPage instfiles

Var Code
Var Status

!macro MachinePaths
  SetShellVarContext all
  ${If} ${RunningX64}
    SetRegView 64
    StrCpy $INSTDIR "$PROGRAMFILES64\${Product}"
  ${Else}
    StrCpy $INSTDIR "$PROGRAMFILES\${Product}"
  ${EndIf}
!macroend

!macro StopSetup ExitCode Reason
  MessageBox MB_OK|MB_ICONSTOP "${Reason}" /SD IDOK
  SetErrorLevel ${ExitCode}
  Quit
!macroend

Function ReadFramework
  ReadRegDWORD $FrameworkRelease HKLM "SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full" "Release"
  ${If} ${Errors}
    StrCpy $FrameworkRelease 0
  ${EndIf}
  Call SelectPrerequisites
FunctionEnd

Function CheckRestart
  ${If} $Code == 3010
  ${OrIf} $Code == 1641
    !insertmacro StopSetup 3010 "Windows requires a restart. Restart when safe and open this setup again."
  ${EndIf}
FunctionEnd

; The offline redistributables are already compressed and signed.
SetCompress off
Function PrepareFramework
  ReadRegStr $BuildNumber HKLM "SOFTWARE\Microsoft\Windows NT\CurrentVersion" "CurrentBuildNumber"
  Call ReadFramework
  ${If} $Runtime == -1
    !insertmacro StopSetup 1633 "This setup requires Windows Server 2008 SP2, 2008 R2 SP1 or a newer system."
  ${EndIf}
  ${If} $Runtime == 0
    Return
  ${EndIf}
  SetOutPath "$PLUGINSDIR"
  ${If} $Runtime == 462
    File /oname=framework.exe "${Inputs}\ndp462.exe"
  ${Else}
    File /oname=framework.exe "${Inputs}\ndp48.exe"
  ${EndIf}
  DetailPrint "Installing Microsoft .NET Framework"
  ClearErrors
  ExecWait '"$PLUGINSDIR\framework.exe" /q /norestart /ChainingPackage ServerPatchManager' $Code
  ${If} ${Errors}
    !insertmacro StopSetup 1603 "Windows could not start the .NET Framework installer."
  ${EndIf}
  Call CheckRestart
  Call ReadFramework
  ${If} $Runtime != 0
  ${OrIf} $Code != 0
    !insertmacro StopSetup 1603 "Could not install .NET Framework (exit $Code). Check servicing prerequisites and the Microsoft setup log."
  ${EndIf}
FunctionEnd

Function CheckPackages
  ClearErrors
  ExecWait '"$INSTDIR\ServerPatch.exe" setup-check' $Code
  ${If} ${Errors}
    !insertmacro StopSetup 1603 "Windows could not launch Server Patch Manager."
  ${EndIf}
FunctionEnd

Function PreparePackages
  ${If} $Packages == 0
    Return
  ${EndIf}
  Call CheckPackages
  ${If} $Code == 10
    SetOutPath "$PLUGINSDIR"
    File /oname=chocolatey.msi "${Inputs}\chocolatey-2.8.0.0.msi"
    DetailPrint "Installing Chocolatey CLI 2.8.0"
    ClearErrors
    ExecWait '"$SYSDIR\msiexec.exe" /i "$PLUGINSDIR\chocolatey.msi" /qn /norestart REBOOT=ReallySuppress' $Code
    ${If} ${Errors}
      StrCpy $Code 1603
    ${EndIf}
    Call CheckRestart
    ${If} $Code == 0
      Call CheckPackages
    ${EndIf}
  ${EndIf}
  ${If} $Code != 0
    StrCpy $Status 11
    MessageBox MB_OK|MB_ICONEXCLAMATION "Windows maintenance is installed. Application upgrades are unavailable (code $Code). Check Windows PowerShell and the machine-wide Chocolatey installation." /SD IDOK
  ${EndIf}
FunctionEnd

SetCompress auto
Section
  !insertmacro MachinePaths
  StrCpy $Status 0
  InitPluginsDir
  Call PrepareFramework

  ClearErrors
  SetOutPath "$INSTDIR"
  File "${App}\ServerPatch.exe"
  File "${App}\ServerPatch.exe.config"
  File "${App}\ServerPatch.Core.dll"
  File "${App}\ServerPatch.Windows.dll"
  File "${App}\ServerPatch.Desktop.dll"
  SetOutPath "$INSTDIR\notices"
  File "notices\*"
  SetOutPath "$INSTDIR"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  WriteRegStr HKLM "${UninstallKey}" "DisplayName" "${Product}"
  WriteRegStr HKLM "${UninstallKey}" "DisplayVersion" "${ProductVersion}"
  WriteRegStr HKLM "${UninstallKey}" "DisplayIcon" "$INSTDIR\ServerPatch.exe"
  WriteRegStr HKLM "${UninstallKey}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKLM "${UninstallKey}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKLM "${UninstallKey}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKLM "${UninstallKey}" "NoModify" 1
  WriteRegDWORD HKLM "${UninstallKey}" "NoRepair" 1
  CreateShortcut "$SMPROGRAMS\${Product}.lnk" "$INSTDIR\ServerPatch.exe"
  CreateShortcut "$DESKTOP\${Product}.lnk" "$INSTDIR\ServerPatch.exe"
  ${If} ${Errors}
    !insertmacro StopSetup 1603 "Setup could not install all files or shortcuts. Close the application and check permissions."
  ${EndIf}
  Call PreparePackages

!ifdef ArchiveDigest
  SetOutPath "$PLUGINSDIR\Deployment\Feed"
  File "..\artifacts\customer\Feed\*.nupkg"
  File "..\artifacts\customer\Feed\SHA256SUMS"
!ifdef IncludeProfile
  SetOutPath "$PLUGINSDIR\Deployment"
  File "..\artifacts\customer\profile.json"
!endif
  SetOutPath "$INSTDIR"
  ClearErrors
  ExecWait '"$INSTDIR\ServerPatch.exe" provision "$PLUGINSDIR\Deployment" ${ArchiveDigest}' $Code
  ${If} ${Errors}
  ${OrIf} $Code != 0
    !insertmacro StopSetup 1603 "The approved archive could not be imported. Check the package manifest and active maintenance sessions."
  ${EndIf}
!endif

  SetOutPath "$INSTDIR"
  ${IfNot} ${Silent}
    ClearErrors
    Exec '"$INSTDIR\ServerPatch.exe"'
    ${If} ${Errors}
      !insertmacro StopSetup 1603 "Windows could not launch Server Patch Manager."
    ${EndIf}
  ${EndIf}
  SetErrorLevel $Status
SectionEnd

Section "Uninstall"
  !insertmacro MachinePaths
  Delete "$SMPROGRAMS\${Product}.lnk"
  Delete "$DESKTOP\${Product}.lnk"
  Delete "$INSTDIR\ServerPatch.exe"
  Delete "$INSTDIR\ServerPatch.exe.config"
  Delete "$INSTDIR\ServerPatch.Core.dll"
  Delete "$INSTDIR\ServerPatch.Windows.dll"
  Delete "$INSTDIR\ServerPatch.Desktop.dll"
  Delete "$INSTDIR\notices\Chocolatey-LICENSE.txt"
  Delete "$INSTDIR\notices\Chocolatey-NOTICE.txt"
  Delete "$INSTDIR\notices\Chocolatey-CREDITS.md"
  RMDir "$INSTDIR\notices"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
  DeleteRegKey HKLM "${UninstallKey}"
SectionEnd
