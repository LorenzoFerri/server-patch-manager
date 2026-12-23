!include LogicLib.nsh

Var BuildNumber
Var FrameworkRelease
Var Runtime

; Both architectures use the same .NET 4.6.2 application and redistributable.
Function SelectPrerequisites
  ${If} $BuildNumber == 6002
  ${OrIf} $BuildNumber == 6003
  ${OrIf} $BuildNumber == 7601
  ${OrIf} $BuildNumber >= 9200
    ${If} $FrameworkRelease >= 394802
      StrCpy $Runtime 0
    ${Else}
      StrCpy $Runtime 462
    ${EndIf}
  ${Else}
    StrCpy $Runtime -1
  ${EndIf}
FunctionEnd
