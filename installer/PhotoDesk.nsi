Unicode true
RequestExecutionLevel user
SetCompress off
!include "MUI2.nsh"
!include "x64.nsh"
!include "WordFunc.nsh"

Name "Photo Desk"
OutFile "${OUTPUT}"
VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "Photo Desk"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "FileDescription" "Photo Desk 安装程序"
VIAddVersionKey "LegalCopyright" "Photo Desk contributors"
!define MUI_ICON "..\app\PhotoDesk.ico"
!define MUI_UNICON "..\app\PhotoDesk.ico"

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

!define MUI_WELCOMEPAGE_TITLE "安装 Photo Desk v${VERSION}"
!define MUI_WELCOMEPAGE_TEXT "将为当前用户安装 Photo Desk，并在开始菜单中创建快捷方式。$\r$\n$\r$\n升级将保留图库、评分和回收站。请先退出正在运行的 Photo Desk。$\r$\n$\r$\n运行需要 Microsoft Edge WebView2。"
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\PhotoDesk.exe"
!define MUI_FINISHPAGE_RUN_TEXT "启动 Photo Desk"
!insertmacro MUI_PAGE_FINISH
!define MUI_UNCONFIRMPAGE_TEXT_TOP "将移除 Photo Desk 和开始菜单快捷方式。图库、评分、缓存、回收站和原图均会保留。"
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "SimpChinese"

!macro CheckClosed
  retry:
  System::Call 'kernel32::OpenMutexW(i 0x100000, i 0, w "${MUTEX}") p.r0'
  ${If} $0 != 0
    System::Call 'kernel32::CloseHandle(p r0)'
    MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "请退出 Photo Desk，再点击「重试」。" /SD IDCANCEL IDRETRY retry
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
  ReadRegStr $0 HKCU "${KEY}" "DisplayVersion"
  ${If} $0 != ""
    ${VersionCompare} $0 "${VERSION}" $1
    ${If} $1 == 1
      MessageBox MB_ICONSTOP "已安装更高版本 v$0，已取消安装。" /SD IDOK
      SetErrorLevel 2
      Abort
    ${EndIf}
  ${EndIf}
FunctionEnd

Section "Photo Desk"
  !insertmacro CheckClosed
  SetShellVarContext current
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
  Goto done
  failed:
    MessageBox MB_ICONSTOP "安装失败。请检查磁盘空间和写入权限，退出 Photo Desk 后再试。" /SD IDOK
    SetErrorLevel 2
    Abort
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
  IfErrors 0 +4
    MessageBox MB_ICONSTOP "无法移除程序，请退出 Photo Desk 后重试。" /SD IDOK
    SetErrorLevel 2
    Abort
  Delete "${SHORTCUT}"
  DeleteRegKey HKCU "${KEY}"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
SectionEnd
