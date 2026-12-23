!include LogicLib.nsh

Var BuildNumber
Var FrameworkRelease
Var FrameworkMajor
Var Platform
Var SharedUpdate
Var RequiredComponents
Var Runtime
Var Code
Var FrameworkError

; Both architectures use the same .NET 4.6.2 application and redistributable.
Function SelectPrerequisites
  StrCpy $SharedUpdate ""
  StrCpy $RequiredComponents ""
  ; On Server 2008 SP2 the v4 Release key can exist while the Windows
  ; loader still lacks CLRCreateInstance. Server 2008 R2 is a different OS.
  ${If} $BuildNumber == 6002
  ${OrIf} $BuildNumber == 6003
    ${If} $FrameworkMajor < 4
      StrCpy $SharedUpdate "Windows6.0-KB956250-v6001-$Platform.msu"
      StrCpy $RequiredComponents "il componente condiviso di Windows per .NET (KB956250)"
    ${EndIf}
  ${EndIf}

  ${If} $BuildNumber == 6002
  ${OrIf} $BuildNumber == 6003
  ${OrIf} $BuildNumber == 7601
  ${OrIf} $BuildNumber >= 9200
    ${If} $FrameworkRelease >= 394802
      StrCpy $Runtime 0
    ${Else}
      StrCpy $Runtime 462
      ${If} $RequiredComponents != ""
        StrCpy $RequiredComponents "$RequiredComponents e Microsoft .NET Framework 4.6.2"
      ${Else}
        StrCpy $RequiredComponents "Microsoft .NET Framework 4.6.2"
      ${EndIf}
    ${EndIf}
  ${Else}
    StrCpy $Runtime -1
  ${EndIf}
FunctionEnd

; WUSA uses both Windows Update and Win32 status codes. A successful
; return alone is insufficient until the native loader has been rechecked.
Function CheckSharedUpdateResult
  ${If} $Code = 0x00240005 ; WU_S_REBOOT_REQUIRED
  ${OrIf} $Code == 3010
  ${OrIf} $Code == 1641
    StrCpy $Code 3010
  ${ElseIf} $Code = 0x00240006 ; WU_S_ALREADY_INSTALLED
  ${OrIf} $Code == 0
    StrCpy $Code 0
    ${If} $SharedUpdate != ""
      StrCpy $Code 1603
    ${EndIf}
  ${EndIf}
FunctionEnd

; Explain the HRESULT reported by the Microsoft setup process without treating a
; signature error as proof that a specific Windows update is missing.
Function DescribeFrameworkFailure
  StrCpy $FrameworkError "Installazione di .NET Framework 4.6.2 non riuscita (codice $Code). Verifica i prerequisiti di Windows e consulta il registro di installazione di Microsoft."
  ${If} $Code = 0x80096010
    StrCpy $FrameworkError "Windows non ha verificato la firma del pacchetto .NET Framework 4.6.2 (0x80096010). Controlla l’impronta SHA-256 dell’eseguibile scaricato."
    ${If} $BuildNumber == 6002
    ${OrIf} $BuildNumber == 6003
      StrCpy $FrameworkError "$FrameworkError$\r$\n$\r$\nSu Server 2008 SP2 verifica KB4493730 e KB4474419 aggiornato, o gli aggiornamenti che li sostituiscono. Completa gli eventuali riavvii prima di riprovare."
    ${ElseIf} $BuildNumber == 7601
      StrCpy $FrameworkError "$FrameworkError$\r$\n$\r$\nSu Server 2008 R2 SP1 verifica KB4490628 e KB4474419 aggiornato, o gli aggiornamenti che li sostituiscono. Completa gli eventuali riavvii prima di riprovare."
    ${EndIf}
  ${ElseIf} $Code = 0x800B0109
  ${OrIf} $Code = 0x800B010A
    IntFmt $0 "0x%08X" $Code
    StrCpy $FrameworkError "Windows non considera attendibile la catena di certificati del pacchetto .NET Framework 4.6.2 ($0). Verifica data, ora e certificati attendibili di Windows con l’amministratore."
  ${EndIf}
FunctionEnd
