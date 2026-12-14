Unicode true
RequestExecutionLevel user
SetCompress off
!include "LogicLib.nsh"
!include "x64.nsh"
!include "WordFunc.nsh"
!include "FileFunc.nsh"

Name "Photo Desk"
OutFile "${OUTPUT}"
VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "Photo Desk"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "FileDescription" "Photo Desk 安装程序"
VIAddVersionKey "LegalCopyright" "Photo Desk contributors"
Icon "..\app\PhotoDesk.ico"
UninstallIcon "..\app\PhotoDesk.ico"

; The smoke build redirects every persistent change to its own test namespace.
!ifdef TEST_ID
  InstallDir "${TEST_ROOT}\Test App"
  !define SHORTCUT "${TEST_ROOT}\Photo Desk.lnk"
  !define KEY "Software\PhotoDesk-Test-${TEST_ID}"
  !define MUTEX "Local\PhotoDesk.Test.${TEST_ID}"
!else
  InstallDir "$LOCALAPPDATA\Programs\PhotoDesk"
  !define SHORTCUT "$SMPROGRAMS\Photo Desk.lnk"
  !define KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\PhotoDesk"
  !define MUTEX "Local\PhotoDesk.LocalLibrary.v1"
!endif

InstallDirRegKey HKCU "${KEY}" "InstallLocation"
Var Previous
Var OldDir
Var OldUninstall

; Only the interactive entry point extracts the UI. The same executable runs
; /S as the worker. For removal NSIS has already copied itself to a temp path.
!macro Wizard mode
  IfSilent worker
  SetSilent silent
  InitPluginsDir
  File "/oname=$PLUGINSDIR\Wizard.exe" "${WIZARD}"
  ClearErrors
  ExecWait '"$PLUGINSDIR\Wizard.exe" ${mode} "$EXEPATH" "$INSTDIR" "$Previous" "${VERSION}"' $0
  IfErrors 0 +2
    StrCpy $0 5
  SetErrorLevel $0
  Quit
  worker:
!macroend

!macro CheckClosed
  ; Hold the same mutex as the desktop app until the worker exits.
  System::Call 'kernel32::CreateMutexW(p 0, i 0, w "${MUTEX}") p.r0 ?e'
  Pop $1
  ${If} $0 == 0
  ${OrIf} $1 == 183
    SetErrorLevel 2
    Quit
  ${EndIf}
!macroend

Function .onInit
  ${IfNot} ${RunningX64}
    MessageBox MB_ICONSTOP "Photo Desk 需要 64 位 Windows。" /SD IDOK
    SetErrorLevel 2
    Abort
  ${EndIf}
  SetRegView 64
  ReadRegStr $Previous HKCU "${KEY}" "DisplayVersion"
  ReadRegStr $OldDir HKCU "${KEY}" "InstallLocation"
  ReadRegStr $OldUninstall HKCU "${KEY}" "UninstallString"
  !insertmacro Wizard install
  ${If} $Previous != ""
    ${VersionCompare} $Previous "${VERSION}" $1
    ${If} $1 == 1
      SetErrorLevel 4
      Quit
    ${EndIf}
  ${EndIf}
FunctionEnd

Function un.onInit
  SetRegView 64
  !insertmacro Wizard remove
FunctionEnd

Section "Photo Desk"
  !insertmacro CheckClosed
  SetShellVarContext current
  ; Accept the registered directory for repairs. Never take over another
  ; application's executable or uninstaller in a newly selected folder.
  ${If} $OldDir != $INSTDIR
    ${If} ${FileExists} "$INSTDIR\PhotoDesk.exe"
    ${OrIf} ${FileExists} "$INSTDIR\Uninstall.exe"
      SetErrorLevel 3
      Quit
    ${EndIf}
  ${EndIf}
  ClearErrors
  SetOutPath "$INSTDIR"
  IfErrors failed
  ; Stage on the same volume, keeping the previous executable until replacement succeeds.
  GetTempFileName $0 "$INSTDIR"
  IfErrors failed
  File "/oname=$0" "${APP_EXE}"
  System::Call 'kernel32::MoveFileExW(w r0, w "$INSTDIR\PhotoDesk.exe", i 1) i.r1'
  ${If} $1 == 0
    Delete "$0"
    Goto failed
  ${EndIf}
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  CreateShortcut "${SHORTCUT}" "$INSTDIR\PhotoDesk.exe"
  WriteRegStr HKCU "${KEY}" "DisplayName" "Photo Desk"
  WriteRegStr HKCU "${KEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${KEY}" "Publisher" "rayyu999"
  WriteRegStr HKCU "${KEY}" "DisplayIcon" "$INSTDIR\PhotoDesk.exe"
  WriteRegStr HKCU "${KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "${KEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegStr HKCU "${KEY}" "URLInfoAbout" "https://github.com/rayyu999/photo-desk"
  WriteRegDWORD HKCU "${KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${KEY}" "NoRepair" 1
  IfErrors failed
  ; Retire the previous pair only after the new installation is registered.
  ; If the old files no longer match the registration, leave them in place.
  ${If} $OldDir != ""
  ${AndIf} $OldDir != $INSTDIR
    GetFullPathName $0 "$OldDir"
    StrCmp $0 "$OldDir" 0 retained
    StrCmp $OldUninstall '"$OldDir\Uninstall.exe"' 0 retained
    ${GetFileVersion} "$OldDir\PhotoDesk.exe" $0
    StrCmp $0 "$Previous.0" 0 retained
    ${GetFileVersion} "$OldDir\Uninstall.exe" $0
    StrCmp $0 "$Previous.0" 0 retained
    ClearErrors
    Delete "$OldDir\PhotoDesk.exe"
    IfErrors retained
    Delete "$OldDir\Uninstall.exe"
    IfErrors retained
    RMDir "$OldDir"
  ${EndIf}
  Goto done
  retained:
    SetErrorLevel 6
    Quit
  failed:
    SetErrorLevel 5
    Quit
  done:
SectionEnd

Section "Uninstall"
  SetRegView 64
  SetShellVarContext current
  ReadRegStr $0 HKCU "${KEY}" "InstallLocation"
  ${If} $0 != $INSTDIR
    SetErrorLevel 2
    Abort
  ${EndIf}
  !insertmacro CheckClosed
  ClearErrors
  Delete "$INSTDIR\PhotoDesk.exe"
  IfErrors 0 +3
    SetErrorLevel 5
    Quit
  Delete "${SHORTCUT}"
  DeleteRegKey HKCU "${KEY}"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
SectionEnd
