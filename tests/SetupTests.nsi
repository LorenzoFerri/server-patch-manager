Unicode true
Name "Portable runtime decisions"
RequestExecutionLevel user
SilentInstall silent
OutFile "..\artifacts\SetupTests.exe"
!include "..\installer\Prerequisites.nsh"
!include StrFunc.nsh
${StrStr}

!macro CheckFailure Build Error Expected Excluded
  StrCpy $BuildNumber ${Build}
  StrCpy $Code ${Error}
  Call DescribeFrameworkFailure
  ${StrStr} $1 "$FrameworkError" "${Expected}"
  ${StrStr} $2 "$FrameworkError" "${Excluded}"
  ${If} $1 == ""
  ${OrIf} $2 != ""
    SetErrorLevel ${Build}
    Quit
  ${EndIf}
!macroend

!macro Check Build Release ExpectedRuntime
  StrCpy $BuildNumber ${Build}
  StrCpy $FrameworkRelease ${Release}
  Call SelectPrerequisites
  ${If} $Runtime != ${ExpectedRuntime}
    SetErrorLevel ${Build}
    Quit
  ${EndIf}
!macroend

Section
  !insertmacro Check 0 533325 -1
  !insertmacro Check 6001 0 -1
  !insertmacro Check 6002 0 462
  !insertmacro Check 6003 394801 462
  !insertmacro Check 6002 394806 0
  !insertmacro Check 6003 394806 0
  !insertmacro Check 7600 528049 -1
  !insertmacro Check 7601 0 462
  !insertmacro Check 7601 394806 0
  !insertmacro Check 7601 528049 0
  !insertmacro Check 9200 378389 462
  !insertmacro Check 9200 394806 0
  !insertmacro Check 9600 378675 462
  !insertmacro Check 9600 394806 0
  !insertmacro Check 14393 394802 0
  !insertmacro Check 17763 461814 0
  !insertmacro Check 20348 528040 0
  !insertmacro Check 26100 533325 0
  !insertmacro CheckFailure 6002 -2146869232 "KB4493730" "KB4490628"
  !insertmacro CheckFailure 6003 -2146869232 "KB4474419" "KB4490628"
  !insertmacro CheckFailure 7601 -2146869232 "KB4490628" "KB4493730"
  !insertmacro CheckFailure 9200 -2146869232 "0x80096010" "KB4474419"
  !insertmacro CheckFailure 6002 -2146762487 "0x800B0109" "KB4474419"
  !insertmacro CheckFailure 6002 -2146762486 "0x800B010A" "KB4474419"
  !insertmacro CheckFailure 6002 1603 "1603" "KB4474419"
  SetErrorLevel 0
SectionEnd
