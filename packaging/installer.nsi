Unicode true
!include "MUI2.nsh"
!include "FileFunc.nsh"
!include "LogicLib.nsh"
!ifdef WH_CANDIDATE
  !ifdef WH_BETA
    !error "A stable candidate cannot use the beta installation channel"
  !endif
  !define WH_VERSION_DIR
!endif
!ifdef WH_LOCAL_BETA
  !ifndef WH_BETA
    !error "A local beta must use the beta installation channel"
  !endif
  !define WH_VERSION_DIR
!endif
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
!ifdef WH_VERSION_DIR
  OutFile "..\dist\v${VERSION}\AI-Whale-Launcher-${VERSION}-windows-x64-setup.exe"
!else
  OutFile "..\dist\AI-Whale-Launcher-${VERSION}-windows-x64-setup.exe"
!endif
InstallDir "$LOCALAPPDATA\Programs\${FOLDER}"
InstallDirRegKey HKCU "${REGKEY}" "InstallLocation"
RequestExecutionLevel user
AllowSkipFiles off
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

; Both channels share the launcher lifecycle. A second setup or uninstall
; must not be able to change ownership while the first one is running.
Var SetupGuard
Var LauncherGuard
!macro ReserveMutex MUTEX_NAME OUTPUT
  System::Call 'kernel32::CreateMutexW(p 0, i 0, w "${MUTEX_NAME}") p .r0 ?e'
  Pop $1
  ${If} $0 P= 0
  ${OrIf} $1 = 183
    MessageBox MB_ICONEXCLAMATION|MB_OK "请右键点击系统托盘中的 AI Whale 图标，选择「退出」。等待其他安装或卸载操作完成后重试。" /SD IDOK
    SetErrorLevel 3
    Abort
  ${EndIf}
  StrCpy ${OUTPUT} $0
!macroend
!macro ReleaseGuards
  StrCpy $0 $LauncherGuard
  System::Call 'kernel32::CloseHandle(p r0)'
  StrCpy $0 $SetupGuard
  System::Call 'kernel32::CloseHandle(p r0)'
!macroend
!macro CheckLauncher
  SetRegView 32
  SetShellVarContext current
  !insertmacro ReserveMutex "Local\AIWhaleLauncher.Installing" $SetupGuard
  System::Call 'kernel32::OpenMutexW(i 0x100000,i 0,w "Local\AIWhaleLauncher.Main") p .r0'
  ${If} $0 P<> 0
    System::Call 'kernel32::CloseHandle(p r0)'
    MessageBox MB_ICONEXCLAMATION|MB_OK "请右键点击系统托盘中的 AI Whale 图标，选择「退出」后重试。" /SD IDOK
    SetErrorLevel 3
    Abort
  ${EndIf}
!macroend
; Run only payload embedded in this setup, with a private working directory.
; The validation command has no user interface, update or account side effects.
!macro ExtractWorker FAILED
  ClearErrors
  InitPluginsDir
  IfErrors ${FAILED}
  StrCmp $PLUGINSDIR "" ${FAILED}
  SetOutPath "$PLUGINSDIR"
  IfErrors ${FAILED}
  File "..\build\app\AIWhaleLauncher.exe"
  File "..\build\app\Tomlyn.dll"
  File "..\build\app\Newtonsoft.Json.dll"
  IfErrors ${FAILED}
!macroend
Function .onInit
  !insertmacro CheckLauncher
  !insertmacro ExtractWorker worker_failed
  Return
  worker_failed:
    MessageBox MB_ICONEXCLAMATION|MB_OK "无法准备安装目录检查，请核对临时目录的权限和可用空间。" /SD IDOK
    SetErrorLevel 2
    Abort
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
  StrCpy $4 $INSTDIR
  System::Call 'kernel32::GetFullPathNameW(w r4, i 256, w .r2, p 0) i .r5'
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
  StrCmp $INSTDIR $2 normalized
  StrCmp $INSTDIR "$2\" 0 done
  normalized:
  StrCpy $INSTDIR $2
  StrCpy $0 "无法核对安装目录或版本。首次安装请选择独立的空文件夹，升级请沿用当前版本的安装位置。正式版和测试版的目录不能重叠。"
  ClearErrors
  SetOutPath "$PLUGINSDIR"
  IfErrors done
  ExecWait '"$PLUGINSDIR\AIWhaleLauncher.exe" --check-install-dir "$INSTDIR"' $1
  IfErrors done
  StrCmp $1 0 0 done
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
  IfErrors probe_failed
  GetTempFileName $1 "$INSTDIR"
  IfErrors probe_failed
  Delete "$1"
  IfErrors probe_failed
  Return
  probe_failed:
    MessageBox MB_ICONEXCLAMATION|MB_OK "无法写入此文件夹，请选择当前用户可写的位置。"
    Abort
FunctionEnd
Function un.onInit
  !insertmacro CheckLauncher
  IfSilent accepted
  MessageBox MB_OKCANCEL|MB_ICONINFORMATION "卸载会移除此安装管理的生图入口，保留已生成的图片、Codex、登录状态和当前对话通道。已开始的生图请求仍可能结算。若当前通道为 AI Whale，直接打开 Codex 仍会按中转计费。要恢复官方通道，请先取消，在「对话与项目」中还原设置。转交电脑前请先撤销设备授权并退出官方账号。是否继续卸载？" IDOK accepted
  Abort
  accepted:
FunctionEnd

; Match the registry view and ownership fields used by InstalledUpdate.cs.
; Re-read after the worker exits, before deleting any part of an installation.
!macro CheckRegistration FAILED
  ClearErrors
  ReadRegStr $0 HKCU "${REGKEY}" "InstallLocation"
  StrCmp $0 "$INSTDIR" 0 ${FAILED}
  ReadRegStr $0 HKCU "${REGKEY}" "DisplayIcon"
  StrCmp $0 "$INSTDIR\AIWhaleLauncher.exe" 0 ${FAILED}
  ReadRegStr $0 HKCU "${REGKEY}" "UninstallString"
  StrCmp $0 '"$INSTDIR\Uninstall.exe"' 0 ${FAILED}
  ReadRegStr $0 HKCU "${REGKEY}" "DisplayName"
  StrCmp $0 "${NAME}" 0 ${FAILED}
  ReadRegStr $0 HKCU "${REGKEY}" "Publisher"
  StrCmp $0 "AI Whale" 0 ${FAILED}
  ReadRegStr $0 HKCU "${REGKEY}" "DisplayVersion"
  StrCmp $0 "${VERSION}" 0 ${FAILED}
  IfErrors ${FAILED}
!macroend

; Existing links may have been customized. On uninstall check the actual
; target, including for links created by versions before this release.
!macro AddLink LOCATION
  ${IfNot} ${FileExists} "${LOCATION}\${NAME}.lnk"
    CreateShortCut "${LOCATION}\${NAME}.lnk" "$INSTDIR\AIWhaleLauncher.exe"
  ${EndIf}
  ClearErrors
!macroend
!macro RemoveLink LOCATION
  ${If} ${FileExists} "${LOCATION}\${NAME}.lnk"
    ClearErrors
    ExecWait '"$PLUGINSDIR\AIWhaleLauncher.exe" --owns-shortcut "$INSTDIR" "${LOCATION}\${NAME}.lnk"' $1
    ${IfNot} ${Errors}
    ${AndIf} $1 == 0
      Delete "${LOCATION}\${NAME}.lnk"
      IfErrors remove_failed
    ${EndIf}
  ${EndIf}
  ClearErrors
!macroend
Section "${NAME}"
  SetShellVarContext current
  SetRegView 32
  ; The official update worker owns Updating during /S /D= upgrades.
  ; Reserve only Main to prevent a launch while payload files are replaced.
  !insertmacro ReserveMutex "Local\AIWhaleLauncher.Main" $LauncherGuard
  Call ValidateDirectory
  ${If} $0 != ""
    MessageBox MB_ICONEXCLAMATION|MB_OK "$0" /SD IDOK
    SetErrorLevel 2
    Abort
  ${EndIf}
  SetErrorLevel 5
  ClearErrors
  SetOutPath "$INSTDIR"
  IfErrors write_failed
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
  IfErrors write_failed
  SetOutPath "$INSTDIR\licenses"
  IfErrors write_failed
  File "..\licenses\WebView2.txt"
  File "..\licenses\Tomlyn.txt"
  File "..\licenses\Codex-App-Manager.txt"
  File "..\licenses\NSIS.txt"
  File "..\licenses\Newtonsoft.Json.txt"
  File "..\licenses\Zstandard.txt"
  File "..\build\app\licenses\CodexPlusNative.txt"
  IfErrors write_failed
  SetOutPath "$INSTDIR"
  IfErrors write_failed
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  IfErrors write_failed
  WriteRegStr HKCU "${REGKEY}" "DisplayName" "${NAME}"
  WriteRegStr HKCU "${REGKEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${REGKEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${REGKEY}" "Publisher" "AI Whale"
  WriteRegStr HKCU "${REGKEY}" "DisplayIcon" "$INSTDIR\AIWhaleLauncher.exe"
  WriteRegStr HKCU "${REGKEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegDWORD HKCU "${REGKEY}" "NoModify" 1
  WriteRegDWORD HKCU "${REGKEY}" "NoRepair" 1
  IfErrors write_failed
  !insertmacro CheckRegistration write_failed
  !insertmacro AddLink "$SMPROGRAMS"
  !insertmacro AddLink "$DESKTOP"
  !insertmacro ReleaseGuards
  SetErrorLevel 0
  Goto installed
  write_failed:
    MessageBox MB_ICONEXCLAMATION|MB_OK "安装未完成。请从系统托盘右键退出启动器，并检查文件占用、目录权限和磁盘空间后重试。" /SD IDOK
    SetErrorLevel 5
    Abort
  installed:
SectionEnd

Section "Uninstall"
  SetShellVarContext current
  SetRegView 32
  ; Never execute the EXE or load libraries from an unverified $INSTDIR.
  ; The embedded copy checks registration and local ownership before it
  ; touches the image grant or the exact managed block in Codex settings.
  !insertmacro CheckRegistration cleanup_failed
  !insertmacro ExtractWorker cleanup_failed
  ExecWait '"$PLUGINSDIR\AIWhaleLauncher.exe" --remove-image-mcp "$INSTDIR"' $1
  IfErrors cleanup_failed
  StrCmp $1 0 cleanup_done
  cleanup_failed:
    MessageBox MB_ICONEXCLAMATION|MB_OK "无法核对安装或移除生图入口，卸载已停止。请先退出 Codex，在启动器中关闭生图，再从系统托盘右键退出启动器，等待更新完成后重试。" /SD IDOK
    SetErrorLevel 4
    Abort
  cleanup_done:
  !insertmacro ReserveMutex "Local\AIWhaleLauncher.Main" $LauncherGuard
  !insertmacro CheckRegistration cleanup_failed
  SetOutPath "$PLUGINSDIR"
  IfErrors cleanup_failed
  !insertmacro RemoveLink "$SMPROGRAMS"
  !insertmacro RemoveLink "$DESKTOP"
  SetOutPath "$SYSDIR"
  IfErrors cleanup_failed
  SetErrorLevel 6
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
  IfErrors remove_failed
  Delete "$INSTDIR\AIWhaleLauncher.exe"
  IfErrors remove_failed
  Delete "$INSTDIR\Uninstall.exe"
  IfErrors remove_failed
  DeleteRegKey HKCU "${REGKEY}"
  IfErrors remove_failed
  ; User files do not belong to this package. Remove empty folders only.
  RMDir "$INSTDIR\licenses"
  RMDir "$INSTDIR"
  ClearErrors
  !insertmacro ReleaseGuards
  SetErrorLevel 0
  Goto removed
  remove_failed:
    MessageBox MB_ICONEXCLAMATION|MB_OK "卸载未完成。请检查文件占用和目录权限后重试。已保存图片和账号数据不会删除。" /SD IDOK
    SetErrorLevel 6
    Abort
  removed:
SectionEnd
