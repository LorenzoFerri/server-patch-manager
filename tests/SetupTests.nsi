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
  StrCpy $FrameworkMajor 4
  Call SelectPrerequisites
  ${If} $Runtime != ${ExpectedRuntime}
  ${OrIf} $SharedUpdate != ""
    SetErrorLevel ${Build}
    Quit
  ${EndIf}
!macroend

!macro CheckLoader Build Platform Major Release ExpectedUpdate ExpectedRuntime
  StrCpy $BuildNumber ${Build}
  StrCpy $Platform "${Platform}"
  StrCpy $FrameworkMajor ${Major}
  StrCpy $FrameworkRelease ${Release}
  Call SelectPrerequisites
  ${StrStr} $1 "$RequiredComponents" "KB956250"
  ${StrStr} $2 "$RequiredComponents" "4.6.2"
  ${If} $SharedUpdate != "${ExpectedUpdate}"
  ${OrIf} $Runtime != ${ExpectedRuntime}
    SetErrorLevel 1
    Quit
  ${EndIf}
  !if "${ExpectedUpdate}" == ""
    ${If} $1 != ""
  !else
    ${If} $1 == ""
  !endif
    SetErrorLevel 2
    Quit
  ${EndIf}
  !if ${ExpectedRuntime} == 462
    ${If} $2 == ""
  !else
    ${If} $2 != ""
  !endif
    SetErrorLevel 3
    Quit
  ${EndIf}
!macroend

!macro CheckWusa Result Pending Expected
  StrCpy $Code ${Result}
  StrCpy $SharedUpdate "${Pending}"
  Call CheckSharedUpdateResult
  ${If} $Code != ${Expected}
    SetErrorLevel 4
    Quit
  ${EndIf}
!macroend

Section
  ; A working registry key does not imply a usable native .NET loader.
  !insertmacro CheckLoader 6002 x86 2 394806 "Windows6.0-KB956250-v6001-x86.msu" 0
  !insertmacro CheckLoader 6003 x64 0 394806 "Windows6.0-KB956250-v6001-x64.msu" 0
  !insertmacro CheckLoader 6002 x64 3 0 "Windows6.0-KB956250-v6001-x64.msu" 462
  !insertmacro CheckLoader 6003 x86 2 0 "Windows6.0-KB956250-v6001-x86.msu" 462
  !insertmacro CheckLoader 6002 x86 4 0 "" 462
  !insertmacro CheckLoader 6003 x64 4 394806 "" 0
  !insertmacro CheckLoader 6001 x86 2 0 "" -1
  !insertmacro CheckLoader 7601 x64 2 0 "" 462
  !insertmacro CheckLoader 20348 x64 0 528040 "" 0
  !insertmacro CheckWusa 0 "" 0
  !insertmacro CheckWusa 2359302 "" 0
  !insertmacro CheckWusa 0 "pending" 1603
  !insertmacro CheckWusa 2359302 "pending" 1603
  !insertmacro CheckWusa 2359301 "pending" 3010
  !insertmacro CheckWusa 3010 "" 3010
  !insertmacro CheckWusa 1641 "pending" 3010
  !insertmacro CheckWusa -2145124329 "pending" -2145124329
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
