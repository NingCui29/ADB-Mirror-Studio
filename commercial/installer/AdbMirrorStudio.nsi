Unicode True
RequestExecutionLevel user
SetCompressor /SOLID lzma
CRCCheck on

!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "x64.nsh"

!ifndef APP_FILE_VERSION
  !error "APP_FILE_VERSION must come from Directory.Build.props via build-installer.ps1."
!endif
!ifndef APP_DISPLAY_VERSION
  !error "APP_DISPLAY_VERSION must come from the verified portable package via build-installer.ps1."
!endif
!ifndef UNINSTALL_INCLUDE
  !error "UNINSTALL_INCLUDE must point to the generated payload removal manifest."
!endif
!include "${UNINSTALL_INCLUDE}"
!ifndef SOURCE_DIR
  !error "SOURCE_DIR must point to the unpacked self-contained release directory."
!endif
!ifndef LICENSE_FILE
  !error "LICENSE_FILE must point to the installer license text."
!endif
!ifndef OUTPUT_DIR
  !define OUTPUT_DIR "..\artifacts\installer"
!endif
!ifndef ESTIMATED_SIZE_KB
  !define ESTIMATED_SIZE_KB 0
!endif
!ifdef BASE_DISPLAY_VERSION
  !ifndef DELTA_MANIFEST
    !error "DELTA_MANIFEST must point to the incremental payload manifest."
  !endif
  !define INSTALLER_NAME "ADB-Mirror-Studio-Update-${BASE_DISPLAY_VERSION}-to-${APP_DISPLAY_VERSION}-win-x64.exe"
!else
  !define INSTALLER_NAME "ADB-Mirror-Studio-Setup-${APP_DISPLAY_VERSION}-win-x64.exe"
!endif

!define APP_NAME "ADB Mirror Studio"
!define APP_EXE "AdbMirrorStudio.App.exe"
!define APP_REGISTRY_KEY "Software\ADB Mirror Studio"
!define UNINSTALL_REGISTRY_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\{8AD894DA-F472-495E-9266-D074F1EA586E}_ADBMirrorStudio"
!define REPOSITORY_URL "https://github.com/NingCui29/ADB-Mirror-Studio"

Name "${APP_NAME} ${APP_DISPLAY_VERSION}"
Caption "${APP_NAME} ${APP_DISPLAY_VERSION} 安装程序"
OutFile "${OUTPUT_DIR}\${INSTALLER_NAME}"
InstallDir "$LOCALAPPDATA\Programs\ADB Mirror Studio"
InstallDirRegKey HKCU "${APP_REGISTRY_KEY}" "InstallDir"
Icon "..\src\AdbMirrorStudio.App\Assets\AppIcon.ico"
UninstallIcon "..\src\AdbMirrorStudio.App\Assets\AppIcon.ico"
BrandingText "ADB Mirror Studio · 全部功能免费"
ShowInstDetails show
ShowUninstDetails show
AutoCloseWindow false
ManifestDPIAware true
VIProductVersion "${APP_FILE_VERSION}"
VIFileVersion "${APP_FILE_VERSION}"
VIAddVersionKey /LANG=1033 "ProductName" "${APP_NAME}"
VIAddVersionKey /LANG=1033 "ProductVersion" "${APP_DISPLAY_VERSION}"
VIAddVersionKey /LANG=1033 "FileVersion" "${APP_FILE_VERSION}"
VIAddVersionKey /LANG=1033 "CompanyName" "ADB Mirror Studio"
VIAddVersionKey /LANG=1033 "FileDescription" "${APP_NAME} installer"
VIAddVersionKey /LANG=1033 "LegalCopyright" "Copyright (C) 2026 ADB Mirror Studio contributors"
VIAddVersionKey /LANG=1033 "OriginalFilename" "${INSTALLER_NAME}"

!ifdef SIGN_COMMAND
  !finalize '${SIGN_COMMAND}'
  !uninstfinalize '${SIGN_COMMAND}'
!endif

!define MUI_ABORTWARNING
!define MUI_ICON "..\src\AdbMirrorStudio.App\Assets\AppIcon.ico"
!define MUI_UNICON "..\src\AdbMirrorStudio.App\Assets\AppIcon.ico"
!define MUI_FINISHPAGE_RUN "$INSTDIR\${APP_EXE}"
!define MUI_FINISHPAGE_RUN_TEXT "启动 ADB Mirror Studio"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_LICENSE "${LICENSE_FILE}"
!ifndef BASE_DISPLAY_VERSION
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_DIRECTORY
!endif
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_UNPAGE_FINISH

!insertmacro MUI_LANGUAGE "SimpChinese"
!insertmacro MUI_LANGUAGE "English"

LangString MainSectionName ${LANG_SIMPCHINESE} "ADB Mirror Studio（必需）"
LangString MainSectionName ${LANG_ENGLISH} "ADB Mirror Studio (required)"
LangString DesktopSectionName ${LANG_SIMPCHINESE} "桌面快捷方式"
LangString DesktopSectionName ${LANG_ENGLISH} "Desktop shortcut"
LangString MainSectionDescription ${LANG_SIMPCHINESE} "安装程序本体、自包含 .NET/Windows App SDK、ADB、scrcpy 和许可文档。"
LangString MainSectionDescription ${LANG_ENGLISH} "Installs the application, self-contained runtimes, ADB, scrcpy, and license documents."
LangString DesktopSectionDescription ${LANG_SIMPCHINESE} "在当前用户桌面创建快捷方式。"
LangString DesktopSectionDescription ${LANG_ENGLISH} "Creates a shortcut on the current user's desktop."
LangString UnsupportedArchitecture ${LANG_SIMPCHINESE} "ADB Mirror Studio 仅支持 Windows x64。"
LangString UnsupportedArchitecture ${LANG_ENGLISH} "ADB Mirror Studio requires 64-bit Windows."
LangString SetupAlreadyRunning ${LANG_SIMPCHINESE} "另一个 Mirror Studio 安装或卸载程序正在运行。"
LangString SetupAlreadyRunning ${LANG_ENGLISH} "Another Mirror Studio installation or uninstallation is running."
!ifdef BASE_DISPLAY_VERSION
LangString IncrementalFailed ${LANG_SIMPCHINESE} "无法应用增量更新。请使用完整安装包继续升级。是否打开该版本的下载页面？"
LangString IncrementalFailed ${LANG_ENGLISH} "The incremental update could not be applied. Use the full installer to continue. Open this release’s download page?"
!endif
LangString CloseApplicationPrompt ${LANG_SIMPCHINESE} "安装目录中的 ADB Mirror Studio 正在运行或文件被占用。请先停止录屏并正常退出软件，然后重试。"
LangString CloseApplicationPrompt ${LANG_ENGLISH} "ADB Mirror Studio in the installation directory is running or its files are in use. Stop recording and exit the application, then retry."
LangString ClosingApplication ${LANG_SIMPCHINESE} "正在等待当前安装目录中的程序退出…"
LangString ClosingApplication ${LANG_ENGLISH} "Waiting for the application in the installation directory to close…"
LangString ForceCloseApplicationPrompt ${LANG_SIMPCHINESE} "当前安装目录中的 ADB Mirror Studio 或随包工具未能退出。是否强制关闭并继续安装？$\r$\n$\r$\n正在录制的文件可能不完整。"
LangString ForceCloseApplicationPrompt ${LANG_ENGLISH} "ADB Mirror Studio or its bundled tools are still running in this installation directory. Force them to close and continue installation?$\r$\n$\r$\nActive recordings may be incomplete."
LangString RemoveUserDataPrompt ${LANG_SIMPCHINESE} "是否同时删除本机设置、命令历史、崩溃日志和更新缓存？$\r$\n$LOCALAPPDATA\AdbMirrorStudio"
LangString RemoveUserDataPrompt ${LANG_ENGLISH} "Also delete local settings, command history, crash logs, and cached updates?$\r$\n$LOCALAPPDATA\AdbMirrorStudio"
LangString RemovePerformanceReportsPrompt ${LANG_SIMPCHINESE} "是否删除本机保存的性能检测报告？选择“否”会保留报告历史。$\r$\n$LOCALAPPDATA\AdbMirrorStudio\PerformanceReports"
LangString RemovePerformanceReportsPrompt ${LANG_ENGLISH} "Delete the saved performance reports? Choose No to keep report history.$\r$\n$LOCALAPPDATA\AdbMirrorStudio\PerformanceReports"

!macro RequireSetupMutex
  System::Call 'kernel32::CreateMutexW(p 0, i 0, w "Local\ADB-Mirror-Studio.Setup") p.r0 ?e'
  Pop $1
  ${If} $0 == 0
  ${OrIf} $1 == 183
    IfSilent +2
      MessageBox MB_OK|MB_ICONSTOP "$(SetupAlreadyRunning)"
    SetErrorLevel 2
    Abort
  ${EndIf}
!macroend

Function .onInit
  ${IfNot} ${RunningX64}
    MessageBox MB_OK|MB_ICONSTOP "$(UnsupportedArchitecture)"
    Abort
  ${EndIf}
  SetShellVarContext current
  SetRegView 64
  !insertmacro RequireSetupMutex
!ifdef BASE_DISPLAY_VERSION
  ReadRegStr $INSTDIR HKCU "${APP_REGISTRY_KEY}" "InstallDir"
  ReadRegStr $0 HKCU "${UNINSTALL_REGISTRY_KEY}" "InstallLocation"
  ReadRegStr $1 HKCU "${UNINSTALL_REGISTRY_KEY}" "DisplayVersion"
  ${If} $INSTDIR == ""
  ${OrIf} $INSTDIR != $0
  ${OrIf} $1 S!= "${BASE_DISPLAY_VERSION}"
    Call RejectIncrementalUpdate
  ${EndIf}
!endif
FunctionEnd

!ifdef BASE_DISPLAY_VERSION
Function RejectIncrementalUpdate
  IfSilent DeltaAbort
  MessageBox MB_YESNO|MB_ICONEXCLAMATION|MB_DEFBUTTON2 "$(IncrementalFailed)" IDNO DeltaAbort
  ExecShell "open" "${REPOSITORY_URL}/releases/tag/${APP_DISPLAY_VERSION}"
DeltaAbort:
  SetErrorLevel 3
  Abort
FunctionEnd
!endif

Function RunCloseInstalledApp
  Exch $R8
  InitPluginsDir
  File /oname=$PLUGINSDIR\Close-InstalledApp.ps1 "Close-InstalledApp.ps1"
  ; The x86 installer uses 64-bit PowerShell to inspect the x64 application.
  nsExec::Exec /TIMEOUT=5000 '"$WINDIR\Sysnative\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$PLUGINSDIR\Close-InstalledApp.ps1" -InstallDirectory "$INSTDIR\." -Action "$R8"'
  Pop $R9
  Pop $R8
FunctionEnd

!macro CheckApplicationFile Path Busy
  ${If} ${FileExists} "$INSTDIR\${Path}"
    ; OPEN_EXISTING with write access detects a running image without modifying the file.
    System::Call 'kernel32::CreateFileW(w "$INSTDIR\${Path}", i 0x40000000, i 0, p 0, i 3, i 0, p 0) p.r0'
    StrCmp $0 -1 ${Busy}
    System::Call 'kernel32::CloseHandle(p r0)'
  ${EndIf}
!macroend

!macro EnsureApplicationClosed Prefix
${Prefix}WaitStart:
  StrCpy $1 30
!if "${Prefix}" == "Install"
  StrCpy $2 "Request"
!endif
${Prefix}Retry:
  !insertmacro CheckApplicationFile "${APP_EXE}" ${Prefix}Busy
!if "${Prefix}" == "Install"
  !insertmacro CheckApplicationFile "Tools\adb.exe" ${Prefix}Busy
  !insertmacro CheckApplicationFile "Tools\scrcpy.exe" ${Prefix}Busy
!endif
  Goto ${Prefix}Ready
${Prefix}Busy:
!if "${Prefix}" == "Install"
  ${If} $2 == "Request"
    StrCpy $2 "Waiting"
    DetailPrint "$(ClosingApplication)"
    Push "Request"
    Call RunCloseInstalledApp
  ${EndIf}
!endif
  IntCmp $1 0 ${Prefix}Prompt
  Sleep 1000
  IntOp $1 $1 - 1
  Goto ${Prefix}Retry
${Prefix}Prompt:
  IfSilent ${Prefix}Abort
!if "${Prefix}" == "Install"
  ${If} $2 == "Waiting"
    Push "Check"
    Call RunCloseInstalledApp
    ${If} $R9 == 0
      MessageBox MB_YESNO|MB_ICONEXCLAMATION|MB_DEFBUTTON2 "$(ForceCloseApplicationPrompt)" IDNO ${Prefix}Abort
      Push "Force"
      Call RunCloseInstalledApp
      StrCpy $2 "Forced"
      StrCpy $1 10
      Goto ${Prefix}Retry
    ${EndIf}
  ${EndIf}
!endif
  MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "$(CloseApplicationPrompt)" IDRETRY ${Prefix}WaitStart
${Prefix}Abort:
  SetErrorLevel 2
  Abort
${Prefix}Ready:
!macroend

Section "$(MainSectionName)" MainSection
  SectionIn RO
  !insertmacro EnsureApplicationClosed Install

!ifdef BASE_DISPLAY_VERSION
  InitPluginsDir
  ClearErrors
  SetOutPath "$PLUGINSDIR\delta"
  File /r "${SOURCE_DIR}\*"
  SetOutPath "$PLUGINSDIR"
  File "Apply-IncrementalUpdate.ps1"
  File /oname=delta-manifest.json "${DELTA_MANIFEST}"
  WriteUninstaller "$PLUGINSDIR\NewUninstall.exe"
  ${If} ${Errors}
    Call RejectIncrementalUpdate
  ${EndIf}
  nsExec::ExecToLog '"$WINDIR\Sysnative\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$PLUGINSDIR\Apply-IncrementalUpdate.ps1" -InstallDirectory "$INSTDIR\." -DeltaDirectory "$PLUGINSDIR\delta" -ManifestPath "$PLUGINSDIR\delta-manifest.json" -UninstallerPath "$PLUGINSDIR\NewUninstall.exe"'
  Pop $0
  ${If} $0 S!= "0"
    Call RejectIncrementalUpdate
  ${EndIf}
!endif
  SetOutPath "$INSTDIR"
!ifndef BASE_DISPLAY_VERSION
  File /r "${SOURCE_DIR}\*"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
!endif

  ; Keep the existing install location and migrate legacy shell links.
  Rename "$DESKTOP\ADB Mirror Studio.lnk" "$DESKTOP\Mirror Studio.lnk"
  Rename "$QUICKLAUNCH\User Pinned\TaskBar\ADB Mirror Studio.lnk" "$QUICKLAUNCH\User Pinned\TaskBar\Mirror Studio.lnk"
  Delete "$SMPROGRAMS\ADB Mirror Studio\ADB Mirror Studio.lnk"
  Delete "$SMPROGRAMS\ADB Mirror Studio\卸载 ADB Mirror Studio.lnk"
  RMDir "$SMPROGRAMS\ADB Mirror Studio"
  ClearErrors
  CreateDirectory "$SMPROGRAMS\Mirror Studio"
  CreateShortcut "$SMPROGRAMS\Mirror Studio\Mirror Studio.lnk" "$INSTDIR\${APP_EXE}" "" "$INSTDIR\Assets\AppIcon.ico" 0 SW_SHOWNORMAL "" "Android 镜像与设备管理工作台"
  CreateShortcut "$SMPROGRAMS\Mirror Studio\卸载 Mirror Studio.lnk" "$INSTDIR\Uninstall.exe"

  IfFileExists "$QUICKLAUNCH\User Pinned\TaskBar\Mirror Studio.lnk" 0 +2
    CreateShortcut "$QUICKLAUNCH\User Pinned\TaskBar\Mirror Studio.lnk" "$INSTDIR\${APP_EXE}" "" "$INSTDIR\Assets\AppIcon.ico" 0 SW_SHOWNORMAL "" "Android 镜像与设备管理工作台"

  System::Call 'shell32::SHChangeNotify(i 0x08000000, i 0, p 0, p 0)'
  nsExec::Exec '"$SYSDIR\ie4uinit.exe" -show'
  Pop $0

  WriteRegStr HKCU "${APP_REGISTRY_KEY}" "InstallDir" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTALL_REGISTRY_KEY}" "DisplayName" "Mirror Studio ${APP_DISPLAY_VERSION}"
  WriteRegStr HKCU "${UNINSTALL_REGISTRY_KEY}" "DisplayVersion" "${APP_DISPLAY_VERSION}"
  WriteRegStr HKCU "${UNINSTALL_REGISTRY_KEY}" "DisplayIcon" "$INSTDIR\${APP_EXE},0"
  WriteRegStr HKCU "${UNINSTALL_REGISTRY_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTALL_REGISTRY_KEY}" "Publisher" "ADB Mirror Studio"
  WriteRegStr HKCU "${UNINSTALL_REGISTRY_KEY}" "URLInfoAbout" "${REPOSITORY_URL}"
  WriteRegStr HKCU "${UNINSTALL_REGISTRY_KEY}" "URLUpdateInfo" "${REPOSITORY_URL}/releases"
  WriteRegStr HKCU "${UNINSTALL_REGISTRY_KEY}" "HelpLink" "${REPOSITORY_URL}/issues"
  WriteRegStr HKCU "${UNINSTALL_REGISTRY_KEY}" "UninstallString" "$\"$INSTDIR\Uninstall.exe$\""
  WriteRegStr HKCU "${UNINSTALL_REGISTRY_KEY}" "QuietUninstallString" "$\"$INSTDIR\Uninstall.exe$\" /S"
  WriteRegDWORD HKCU "${UNINSTALL_REGISTRY_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINSTALL_REGISTRY_KEY}" "NoRepair" 1
  WriteRegDWORD HKCU "${UNINSTALL_REGISTRY_KEY}" "EstimatedSize" ${ESTIMATED_SIZE_KB}
SectionEnd

!ifndef BASE_DISPLAY_VERSION
Section /o "$(DesktopSectionName)" DesktopSection
  CreateShortcut "$DESKTOP\Mirror Studio.lnk" "$INSTDIR\${APP_EXE}" "" "$INSTDIR\Assets\AppIcon.ico" 0
SectionEnd
!endif

!ifndef BASE_DISPLAY_VERSION
!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
  !insertmacro MUI_DESCRIPTION_TEXT ${MainSection} "$(MainSectionDescription)"
  !insertmacro MUI_DESCRIPTION_TEXT ${DesktopSection} "$(DesktopSectionDescription)"
!insertmacro MUI_FUNCTION_DESCRIPTION_END
!endif

Function un.onInit
  SetShellVarContext current
  SetRegView 64
  !insertmacro RequireSetupMutex
FunctionEnd

Section "Uninstall"
  !insertmacro EnsureApplicationClosed Uninstall

  Delete "$DESKTOP\Mirror Studio.lnk"
  Delete "$QUICKLAUNCH\User Pinned\TaskBar\Mirror Studio.lnk"
  Delete "$SMPROGRAMS\Mirror Studio\Mirror Studio.lnk"
  Delete "$SMPROGRAMS\Mirror Studio\卸载 Mirror Studio.lnk"
  RMDir "$SMPROGRAMS\Mirror Studio"
  Delete "$DESKTOP\ADB Mirror Studio.lnk"
  Delete "$QUICKLAUNCH\User Pinned\TaskBar\ADB Mirror Studio.lnk"
  Delete "$SMPROGRAMS\ADB Mirror Studio\ADB Mirror Studio.lnk"
  Delete "$SMPROGRAMS\ADB Mirror Studio\卸载 ADB Mirror Studio.lnk"
  RMDir "$SMPROGRAMS\ADB Mirror Studio"
  DeleteRegKey HKCU "${UNINSTALL_REGISTRY_KEY}"
  DeleteRegKey HKCU "${APP_REGISTRY_KEY}"

  System::Call 'shell32::SHChangeNotify(i 0x08000000, i 0, p 0, p 0)'
  nsExec::Exec '"$SYSDIR\ie4uinit.exe" -show'
  Pop $0

  !insertmacro RemoveInstalledPayload

  IfSilent PreserveUserData
  MessageBox MB_YESNO|MB_ICONQUESTION|MB_DEFBUTTON2 "$(RemoveUserDataPrompt)" IDNO CheckPerformanceReports
  Delete "$LOCALAPPDATA\AdbMirrorStudio\settings.json"
  Delete "$LOCALAPPDATA\AdbMirrorStudio\settings.json.*.tmp"
  Delete "$LOCALAPPDATA\AdbMirrorStudio\settings.json.corrupt-*.bak"
  Delete "$LOCALAPPDATA\AdbMirrorStudio\settings.json.lock"
  RMDir /r "$LOCALAPPDATA\AdbMirrorStudio\Crash"
  RMDir /r "$LOCALAPPDATA\AdbMirrorStudio\Updates"
CheckPerformanceReports:
  IfFileExists "$LOCALAPPDATA\AdbMirrorStudio\PerformanceReports\performance-*.json" 0 FinishUserDataCleanup
  MessageBox MB_YESNO|MB_ICONQUESTION|MB_DEFBUTTON2 "$(RemovePerformanceReportsPrompt)" IDNO FinishUserDataCleanup
  Delete "$LOCALAPPDATA\AdbMirrorStudio\PerformanceReports\performance-*.json"
  Delete "$LOCALAPPDATA\AdbMirrorStudio\PerformanceReports\performance-*.json.tmp"
  RMDir "$LOCALAPPDATA\AdbMirrorStudio\PerformanceReports"
FinishUserDataCleanup:
  RMDir "$LOCALAPPDATA\AdbMirrorStudio"
PreserveUserData:
SectionEnd
