!include LogicLib.nsh

Var BuildNumber
Var FrameworkRelease
Var Runtime
Var Packages

; Both the real installer and the test executable use this decision.
Function SelectPrerequisites
  StrCpy $Packages 0
  ${If} $BuildNumber == 6002
  ${OrIf} $BuildNumber == 6003
    StrCpy $Runtime 462
    ${If} $FrameworkRelease >= 394802
      StrCpy $Runtime 0
    ${EndIf}
  ${ElseIf} $BuildNumber == 7601
  ${OrIf} $BuildNumber >= 9200
    StrCpy $Packages 1
    StrCpy $Runtime 48
    ${If} $FrameworkRelease >= 528040
      StrCpy $Runtime 0
    ${EndIf}
  ${Else}
    StrCpy $Runtime -1
  ${EndIf}
FunctionEnd
