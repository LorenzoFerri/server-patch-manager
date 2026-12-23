Unicode true
ManifestSupportedOS all
RequestExecutionLevel admin
!include x64.nsh
!include FileFunc.nsh
!include "Prerequisites.nsh"

!define Product "Server Patch Manager"
!define App "..\src\App\bin\Release\net462"
Name "${Product}"
Caption "${Product}"
OutFile "..\artifacts\ServerPatchManager.exe"
LoadLanguageFile "${NSISDIR}\Contrib\Language files\Italian.nlf"
VIProductVersion "${FileVersion}"
VIAddVersionKey /LANG=${LANG_ITALIAN} "ProductName" "${Product}"
VIAddVersionKey /LANG=${LANG_ITALIAN} "FileDescription" "${Product} portabile"
VIAddVersionKey /LANG=${LANG_ITALIAN} "FileVersion" "${FileVersion}"
VIAddVersionKey /LANG=${LANG_ITALIAN} "ProductVersion" "${ProductVersion}"
VIAddVersionKey /LANG=${LANG_ITALIAN} "LegalCopyright" "Server Patch Manager contributors"
CRCCheck force
SilentInstall silent

Var Arguments
Var Workspace
Var NativeSystem

Function Cleanup
  ${If} $Workspace != ""
    SetOutPath "$WINDIR"
    Delete "$Workspace\dotnet40.exe"
    RMDir /r "$Workspace\shared"
    Delete "$Workspace\framework.exe"
    Delete "$Workspace\ServerPatch.exe"
    Delete "$Workspace\ServerPatch.exe.config"
    Delete "$Workspace\ServerPatch.Core.dll"
    Delete "$Workspace\ServerPatch.Windows.dll"
    Delete "$Workspace\ServerPatch.Desktop.dll"
    ClearErrors
    RMDir "$Workspace"
    ${If} ${Errors}
    ${AndIf} $Code == 0
      ${If} $Arguments == ""
        MessageBox MB_OK|MB_ICONEXCLAMATION "Impossibile eliminare la cartella temporanea $Workspace."
      ${EndIf}
      StrCpy $Code 1603
    ${EndIf}
    StrCpy $Workspace ""
  ${EndIf}
FunctionEnd

!macro Stop CodeValue Reason
  ${If} $Arguments == ""
    !if ${CodeValue} == 3010
      MessageBox MB_OK|MB_ICONINFORMATION "${Reason}"
    !else
      MessageBox MB_OK|MB_ICONSTOP "${Reason}"
    !endif
  ${EndIf}
  StrCpy $Code ${CodeValue}
  Call Cleanup
  SetErrorLevel $Code
  Quit
!macroend

Function .onInstFailed
  StrCpy $Code 1603
  Call Cleanup
  SetErrorLevel $Code
FunctionEnd

; Never run an elevated child from a pre-existing or user-selected directory.
; CreateDirectoryW atomically applies the protected SYSTEM and Administrators ACL.
Function CreateWorkspace
  System::Call 'ole32::CoCreateGuid(g .r0) i.r1'
  ${If} $1 != 0
  ${OrIf} $0 == ""
  ${OrIf} $PROGRAMFILES == ""
    !insertmacro Stop 1603 "Impossibile individuare un percorso protetto per i file temporanei."
  ${EndIf}
  StrCpy $0 "$PROGRAMFILES\ServerPatchManager-$0"
  System::Call 'advapi32::ConvertStringSecurityDescriptorToSecurityDescriptorW(w "O:BAG:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)", i 1, *p .r1, p 0) i.r2'
  ${If} $2 != 1
    !insertmacro Stop 1603 "Impossibile proteggere la cartella temporanea."
  ${EndIf}
  ; SECURITY_ATTRIBUTES in the x86 launcher on both x86 and x64 Windows.
  System::Call '*(i 12, p r1, i 0) p.r3'
  ${If} $3 == 0
    System::Call 'kernel32::LocalFree(p r1)'
    !insertmacro Stop 1603 "Memoria insufficiente per impostare le autorizzazioni della cartella temporanea."
  ${EndIf}
  System::Call 'kernel32::CreateDirectoryW(w r0, p r3) i.r2'
  System::Free $3
  System::Call 'kernel32::LocalFree(p r1)'
  ${If} $2 != 1
    !insertmacro Stop 1603 "Impossibile creare la cartella temporanea."
  ${EndIf}
  StrCpy $Workspace $0
  SetOutPath "$Workspace"
  ${If} ${Errors}
    !insertmacro Stop 1603 "Impossibile aprire la cartella temporanea."
  ${EndIf}
FunctionEnd

Function ReadSharedVersion
  ${If} $BuildNumber == 6002
  ${OrIf} $BuildNumber == 6003
    StrCpy $FrameworkMajor 0
    ClearErrors
    GetDLLVersion "$NativeSystem\mscoree.dll" $0 $1
    ${Unless} ${Errors}
      IntOp $FrameworkMajor $0 >> 16
    ${EndUnless}
  ${EndIf}
  Call SelectPrerequisites
FunctionEnd

Function ReadFramework
  ClearErrors
  ReadRegDWORD $FrameworkRelease HKLM "SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full" "Release"
  ${If} ${Errors}
    StrCpy $FrameworkRelease 0
  ${EndIf}
  Call ReadSharedVersion
FunctionEnd

; Keep the Microsoft redistributables intact. Only extract the older one,
; never run its .NET 4.0 setup or replace Windows DLLs directly.
SetCompress off
Function InstallSharedUpdate
  ClearErrors
  File /oname=dotnet40.exe "..\artifacts\prerequisites\dotnet40.exe"
  CreateDirectory "$Workspace\shared"
  ${If} ${Errors}
    !insertmacro Stop 1603 "Impossibile preparare i file di Microsoft per KB956250."
  ${EndIf}
  ExecWait '"$Workspace\dotnet40.exe" /x:"$Workspace\shared" /q' $Code
  ${If} ${Errors}
  ${OrIf} $Code != 0
  ${OrIfNot} ${FileExists} "$Workspace\shared\$SharedUpdate"
    !insertmacro Stop 1603 "Impossibile estrarre l’aggiornamento Microsoft KB956250 per $Platform."
  ${EndIf}
  ClearErrors
  ExecWait '"$NativeSystem\wusa.exe" "$Workspace\shared\$SharedUpdate" /quiet /norestart' $Code
  ${If} ${Errors}
    !insertmacro Stop 1603 "Windows non è riuscito ad avviare il programma di installazione di KB956250."
  ${EndIf}
  ; Recheck only the loader, keeping the original consent to install 4.6.2.
  Call ReadSharedVersion
  Call CheckSharedUpdateResult
  ${If} $Code == 3010
    !insertmacro Stop 3010 "Per completare l’installazione di KB956250, Windows richiede un riavvio. Riavvia il server quando è sicuro farlo, quindi riapri lo stesso file di Server Patch Manager."
  ${ElseIf} $Code != 0
    !insertmacro Stop 1603 "Il componente condiviso di Windows per .NET non è pronto (KB956250, codice $Code). Controlla il registro di installazione di Windows e gli eventuali riavvii in sospeso."
  ${EndIf}
  Delete "$Workspace\dotnet40.exe"
  RMDir /r "$Workspace\shared"
FunctionEnd

Function InstallFramework
  ClearErrors
  File /oname=framework.exe "..\artifacts\prerequisites\ndp462.exe"
  ${If} ${Errors}
    !insertmacro Stop 1603 "Impossibile estrarre il programma di installazione di Microsoft .NET Framework."
  ${EndIf}
  ExecWait '"$Workspace\framework.exe" /passive /norestart /ChainingPackage ServerPatchManager' $Code
  ${If} ${Errors}
    !insertmacro Stop 1603 "Windows non è riuscito ad avviare il programma di installazione di .NET Framework."
  ${EndIf}
  ${If} $Code == 3010
  ${OrIf} $Code == 1641
    !insertmacro Stop 3010 "Per completare l’installazione di .NET Framework, Windows richiede un riavvio. Riavvia il server quando è sicuro farlo, quindi riapri lo stesso file di Server Patch Manager."
  ${EndIf}
  Call ReadFramework
  ${If} $RequiredComponents != ""
  ${OrIf} $Code != 0
    Call DescribeFrameworkFailure
    !insertmacro Stop 1603 "$FrameworkError"
  ${EndIf}
FunctionEnd

SetCompress auto
Section
  ; Read the original invocation, including switches NSIS normally consumes.
  ; No user-controlled arguments or paths are passed to either child process.
  System::Call 'kernel32::GetCommandLineW() w.s'
  Pop $CMDLINE
  ${GetParameters} $Arguments
  ${If} $Arguments != ""
  ${AndIf} $Arguments S!= "/S"
    SetErrorLevel 87
    Quit
  ${EndIf}

  ${If} ${RunningX64}
    SetRegView 64
    ; Sysnative avoids WOW64 redirection for both mscoree.dll and WUSA
    ; without changing redirection for any other operation.
    StrCpy $NativeSystem "$WINDIR\Sysnative"
    StrCpy $Platform "x64"
  ${Else}
    StrCpy $NativeSystem "$WINDIR\System32"
    StrCpy $Platform "x86"
  ${EndIf}
  ReadRegStr $BuildNumber HKLM "SOFTWARE\Microsoft\Windows NT\CurrentVersion" "CurrentBuildNumber"
  Call ReadFramework
  ${If} $Runtime == -1
    !insertmacro Stop 1633 "È necessario Windows Server 2008 SP2, Windows Server 2008 R2 SP1 o una versione successiva."
  ${EndIf}
  ${If} $RequiredComponents != ""
    ${If} $Arguments == "/S"
      SetErrorLevel 1603
      Quit
    ${EndIf}
    MessageBox MB_YESNO|MB_DEFBUTTON2|MB_ICONQUESTION "Per avviare Server Patch Manager occorre installare $RequiredComponents.$\r$\n$\r$\nVuoi procedere ora con i pacchetti Microsoft inclusi? I componenti resteranno installati sul server. Il server non verrà riavviato automaticamente." IDYES accepted
    SetErrorLevel 1602
    Quit
  ${EndIf}

  accepted:
  ClearErrors
  Call CreateWorkspace
  ${If} $SharedUpdate != ""
    Call InstallSharedUpdate
  ${EndIf}
  ${If} $Runtime == 462
    Call InstallFramework
    Delete "$Workspace\framework.exe"
  ${EndIf}

  ClearErrors
  File "${App}\ServerPatch.exe"
  File "${App}\ServerPatch.exe.config"
  File "${App}\ServerPatch.Core.dll"
  File "${App}\ServerPatch.Windows.dll"
  File "${App}\ServerPatch.Desktop.dll"
  ${If} ${Errors}
    !insertmacro Stop 1603 "Impossibile estrarre i file di Server Patch Manager."
  ${EndIf}
  ${If} $Arguments == "/S"
    ExecWait '"$Workspace\ServerPatch.exe" portable-check' $Code
  ${Else}
    ExecWait '"$Workspace\ServerPatch.exe"' $Code
  ${EndIf}
  ${If} ${Errors}
    !insertmacro Stop 1603 "Windows non è riuscito ad avviare Server Patch Manager."
  ${EndIf}
  Call Cleanup
  SetErrorLevel $Code
SectionEnd
