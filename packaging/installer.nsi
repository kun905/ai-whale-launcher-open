Unicode true
!include "MUI2.nsh"
!include "FileFunc.nsh"
!ifdef WH_BETA
  !define NAME "AI Whale 启动器 测试版"
  !define FOLDER "AI Whale Launcher Beta"
  !define REGKEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\AIWhaleLauncherBeta"
!else
  !define NAME "AI Whale 启动器"
  !define FOLDER "AI Whale Launcher"
  !define REGKEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\AIWhaleLauncher"
!endif
Name "${NAME}"
!ifdef WH_LOCAL_BETA
  OutFile "..\dist\v${VERSION}\AI-Whale-Launcher-${VERSION}-windows-x64-setup.exe"
!else
  OutFile "..\dist\AI-Whale-Launcher-${VERSION}-windows-x64-setup.exe"
!endif
InstallDir "$LOCALAPPDATA\Programs\${FOLDER}"
InstallDirRegKey HKCU "${REGKEY}" "InstallLocation"
RequestExecutionLevel user
SetCompressor /SOLID lzma
BrandingText "AI Whale · ${VERSION}"
VIProductVersion "${NUMERIC}"
VIAddVersionKey "ProductName" "AI Whale 启动器"
VIAddVersionKey "CompanyName" "AI Whale"
VIAddVersionKey "LegalCopyright" "Copyright © 2026 AI Whale"
VIAddVersionKey "FileDescription" "AI Whale Launcher Setup"
VIAddVersionKey "FileVersion" "${VERSION}"
!define MUI_ICON "..\resources\whale.ico"
!define MUI_UNICON "..\resources\whale.ico"
!define MUI_FINISHPAGE_RUN "$INSTDIR\AIWhaleLauncher.exe"
!define MUI_FINISHPAGE_RUN_TEXT "打开 AI Whale 启动器"
!insertmacro MUI_PAGE_WELCOME
!define MUI_DIRECTORYPAGE_TEXT_TOP "选择 AI Whale 启动器的安装位置。建议使用默认路径或单独的空文件夹。此处只安装启动器，Codex 和账号数据单独存放。"
!define MUI_DIRECTORYPAGE_TEXT_DESTINATION "启动器安装文件夹"
!define MUI_PAGE_CUSTOMFUNCTION_LEAVE DirectoryLeave
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "SimpChinese"

!macro CheckLauncher
  System::Call 'kernel32::OpenMutexW(i 0x100000,i 0,w "Local\AIWhaleLauncher.Main") p .r0'
  ${If} $0 P<> 0
    System::Call 'kernel32::CloseHandle(p r0)'
    MessageBox MB_ICONEXCLAMATION|MB_OK "请先退出 AI Whale 启动器，然后重试。" /SD IDOK
    Abort
  ${EndIf}
!macroend
Function .onInit
  !insertmacro CheckLauncher
FunctionEnd

; Validate both the interactive page and /S /D= installs. Never overwrite
; an unrelated application's DLLs or Uninstall.exe in a shared directory.
Function ValidateDirectory
  StrCpy $0 "请选择本机磁盘上的独立文件夹。"
  StrCpy $1 $INSTDIR 2
  StrCmp $1 "\\" done
  ${GetRoot} "$INSTDIR" $1
  StrCmp $1 "" done
  ; The NSIS instruction requires an existing parent. Windows can normalize
  ; a new nested path without creating any directory during validation.
  StrCpy $3 $INSTDIR 1 2
  StrCmp $3 "\" 0 done
  System::Call 'kernel32::GetFullPathNameW(w "$INSTDIR", i 256, w .r2, p 0) i .r5'
  IntCmp $5 0 done done +1
  StrCpy $0 "路径过长，请选择较短的文件夹。"
  IntCmp $5 200 canonical canonical done
  canonical:
  StrCpy $0 "请选择本机磁盘上的独立文件夹。"
  StrCmp $2 "$1" done
  StrCmp $2 "$1\" done
  StrCmp $2 "" done
  StrCpy $3 $2 1 -1
  StrCmp $3 "\" 0 +2
  StrCpy $2 $2 -1
  StrCpy $INSTDIR $2
  StrCpy $0 "文件夹已有其他内容。请选择空文件夹或现有启动器的安装目录。"
  ReadRegStr $2 HKCU "${REGKEY}" "DisplayIcon"
  StrCmp $2 "$INSTDIR\AIWhaleLauncher.exe" upgrade
  FindFirst $3 $4 "$INSTDIR\*"
  loop:
    StrCmp $4 "" empty
    StrCmp $4 "." next
    StrCmp $4 ".." next
    FindClose $3
    Goto done
  next:
    FindNext $3 $4
    Goto loop
  empty:
    FindClose $3
    Goto valid
  upgrade:
    IfFileExists "$INSTDIR\AIWhaleLauncher.exe" valid done
  valid:
    StrCpy $0 ""
  done:
FunctionEnd

Function DirectoryLeave
  Call ValidateDirectory
  ${If} $0 != ""
    MessageBox MB_ICONEXCLAMATION|MB_OK "$0"
    Abort
  ${EndIf}
  ClearErrors
  CreateDirectory "$INSTDIR"
  GetTempFileName $1 "$INSTDIR"
  ${If} ${Errors}
    MessageBox MB_ICONEXCLAMATION|MB_OK "无法写入此文件夹，请选择当前用户可写的位置。"
    Abort
  ${EndIf}
  Delete "$1"
FunctionEnd
Function un.onInit
  !insertmacro CheckLauncher
  IfSilent accepted
  MessageBox MB_OKCANCEL|MB_ICONINFORMATION "卸载会保留 Codex、登录状态和当前通道。如果已切到 AI Whale，直接打开 Codex 仍会按中转计费。要恢复官方通道，请先取消，在启动器的「对话与项目」中还原设置。转交电脑前请先撤销设备授权并退出官方账号。是否继续卸载？" IDOK accepted
  Abort
  accepted:
FunctionEnd
Section "${NAME}"
  SetShellVarContext current
  Call ValidateDirectory
  ${If} $0 != ""
    MessageBox MB_ICONEXCLAMATION|MB_OK "$0" /SD IDOK
    SetErrorLevel 2
    Abort
  ${EndIf}
  SetOutPath "$INSTDIR"
  SetOverwrite on
  File "..\build\app\AIWhaleLauncher.exe"
  File "..\build\app\Microsoft.Web.WebView2.Core.dll"
  File "..\build\app\Microsoft.Web.WebView2.WinForms.dll"
  File "..\build\app\WebView2Loader.dll"
  File "..\build\app\Tomlyn.dll"
  File "..\build\app\Newtonsoft.Json.dll"
  File "..\build\app\libzstd.dll"
  File "..\build\app\使用说明.txt"
  File "..\LICENSE"
  File "..\NOTICE.md"
  SetOutPath "$INSTDIR\licenses"
  File "..\licenses\*.txt"
  File "..\build\app\licenses\CodexPlusNative.txt"
  SetOutPath "$INSTDIR"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  CreateShortCut "$SMPROGRAMS\${NAME}.lnk" "$INSTDIR\AIWhaleLauncher.exe"
  CreateShortCut "$DESKTOP\${NAME}.lnk" "$INSTDIR\AIWhaleLauncher.exe"
  WriteRegStr HKCU "${REGKEY}" "DisplayName" "${NAME}"
  WriteRegStr HKCU "${REGKEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${REGKEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${REGKEY}" "Publisher" "AI Whale"
  WriteRegStr HKCU "${REGKEY}" "DisplayIcon" "$INSTDIR\AIWhaleLauncher.exe"
  WriteRegStr HKCU "${REGKEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegDWORD HKCU "${REGKEY}" "NoModify" 1
  WriteRegDWORD HKCU "${REGKEY}" "NoRepair" 1
SectionEnd

Section "Uninstall"
  SetShellVarContext current
  ReadRegStr $0 HKCU "${REGKEY}" "DisplayIcon"
  ${If} $0 == "$INSTDIR\AIWhaleLauncher.exe"
    Delete "$SMPROGRAMS\${NAME}.lnk"
    Delete "$DESKTOP\${NAME}.lnk"
    DeleteRegKey HKCU "${REGKEY}"
  ${EndIf}
  Delete "$INSTDIR\AIWhaleLauncher.exe"
  Delete "$INSTDIR\Microsoft.Web.WebView2.Core.dll"
  Delete "$INSTDIR\Microsoft.Web.WebView2.WinForms.dll"
  Delete "$INSTDIR\WebView2Loader.dll"
  Delete "$INSTDIR\Tomlyn.dll"
  Delete "$INSTDIR\Newtonsoft.Json.dll"
  Delete "$INSTDIR\libzstd.dll"
  Delete "$INSTDIR\使用说明.txt"
  Delete "$INSTDIR\LICENSE"
  Delete "$INSTDIR\NOTICE.md"
  Delete "$INSTDIR\licenses\WebView2.txt"
  Delete "$INSTDIR\licenses\Tomlyn.txt"
  Delete "$INSTDIR\licenses\Codex-App-Manager.txt"
  Delete "$INSTDIR\licenses\NSIS.txt"
  Delete "$INSTDIR\licenses\Newtonsoft.Json.txt"
  Delete "$INSTDIR\licenses\Zstandard.txt"
  Delete "$INSTDIR\licenses\CodexPlusNative.txt"
  RMDir "$INSTDIR\licenses"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
SectionEnd
