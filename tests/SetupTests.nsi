Unicode true
Name "Setup decisions"
RequestExecutionLevel user
SilentInstall silent
OutFile "..\artifacts\SetupTests.exe"
!include "..\installer\Prerequisites.nsh"

!macro Check Build Release ExpectedRuntime ExpectedPackages
  StrCpy $BuildNumber ${Build}
  StrCpy $FrameworkRelease ${Release}
  Call SelectPrerequisites
  ${If} $Runtime != ${ExpectedRuntime}
  ${OrIf} $Packages != ${ExpectedPackages}
    SetErrorLevel ${Build}
    Quit
  ${EndIf}
!macroend

Section
  !insertmacro Check 6001 0 -1 0
  !insertmacro Check 6002 0 462 0
  !insertmacro Check 6003 394801 462 0
  !insertmacro Check 6002 394806 0 0
  !insertmacro Check 6003 528049 0 0
  !insertmacro Check 7600 0 -1 0
  !insertmacro Check 7601 0 48 1
  !insertmacro Check 7601 528049 0 1
  !insertmacro Check 9200 378389 48 1
  !insertmacro Check 9600 378675 48 1
  !insertmacro Check 14393 394802 48 1
  !insertmacro Check 17763 461814 48 1
  !insertmacro Check 20348 528040 0 1
  !insertmacro Check 26100 533325 0 1
  SetErrorLevel 0
SectionEnd
