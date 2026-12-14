Unicode true
!include "MUI2.nsh"
!include "x64.nsh"

!define APP_NAME "NetStealth"
!define APP_VERSION "1.2.2"
; makensis on Windows needs backslashes in File paths; cross-builds on Linux need forward slashes.
!ifdef NSIS_WIN32_MAKENSIS
  !define APP_PUBLISH "bin\Release\net8.0-windows\win-x64\publish"
  !define APP_OUTFILE "dist\NetStealth-Setup-x64.exe"
  !define SEP "\"
!else
  !define APP_PUBLISH "bin/Release/net8.0-windows/win-x64/publish"
  !define APP_OUTFILE "dist/NetStealth-Setup-x64.exe"
  !define SEP "/"
!endif
!define UNINSTALL_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\NetStealth"

Name "${APP_NAME} ${APP_VERSION}"
OutFile "${APP_OUTFILE}"
InstallDir "$PROGRAMFILES64\${APP_NAME}"
RequestExecutionLevel admin
ShowInstDetails show
ShowUninstDetails show

!define MUI_ABORTWARNING
!define MUI_FINISHPAGE_RUN "$INSTDIR\NetStealth.exe"
!define MUI_FINISHPAGE_RUN_TEXT "Launch NetStealth"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "English"

Section "Install NetStealth" SEC_INSTALL
  SetRegView 64
  SetShellVarContext all
  SetOutPath "$INSTDIR"
  File "${APP_PUBLISH}${SEP}NetStealth.exe"
  File "${APP_PUBLISH}${SEP}D3DCompiler_47_cor3.dll"
  File "${APP_PUBLISH}${SEP}PresentationNative_cor3.dll"
  File "${APP_PUBLISH}${SEP}PenImc_cor3.dll"
  File "${APP_PUBLISH}${SEP}vcruntime140_cor3.dll"
  File "${APP_PUBLISH}${SEP}wpfgfx_cor3.dll"
  File "README.md"

  CreateDirectory "$SMPROGRAMS\${APP_NAME}"
  CreateShortcut "$SMPROGRAMS\${APP_NAME}\NetStealth.lnk" "$INSTDIR\NetStealth.exe"
  CreateShortcut "$SMPROGRAMS\${APP_NAME}\Uninstall NetStealth.lnk" "$INSTDIR\Uninstall.exe"
  CreateShortcut "$DESKTOP\NetStealth.lnk" "$INSTDIR\NetStealth.exe"

  WriteUninstaller "$INSTDIR\Uninstall.exe"
  WriteRegStr HKLM "${UNINSTALL_KEY}" "DisplayName" "${APP_NAME}"
  WriteRegStr HKLM "${UNINSTALL_KEY}" "DisplayVersion" "${APP_VERSION}"
  WriteRegStr HKLM "${UNINSTALL_KEY}" "Publisher" "NetStealth"
  WriteRegStr HKLM "${UNINSTALL_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKLM "${UNINSTALL_KEY}" "DisplayIcon" "$INSTDIR\NetStealth.exe"
  WriteRegStr HKLM "${UNINSTALL_KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegDWORD HKLM "${UNINSTALL_KEY}" "NoModify" 1
  WriteRegDWORD HKLM "${UNINSTALL_KEY}" "NoRepair" 1
SectionEnd

Function un.onInit
  MessageBox MB_YESNO|MB_ICONEXCLAMATION "Before uninstalling, restore the network in NetStealth if you ever hid the network status or blocked an app. Click YES only if you have already used 'Get everything back to normal'. Click NO to open NetStealth and cancel this uninstall so you can restore first." IDYES un_ready
  Exec '"$INSTDIR\NetStealth.exe"'
  Abort
  un_ready:
FunctionEnd

Section "Uninstall"
  SetRegView 64
  SetShellVarContext all
  Delete "$DESKTOP\NetStealth.lnk"
  Delete "$SMPROGRAMS\${APP_NAME}\NetStealth.lnk"
  Delete "$SMPROGRAMS\${APP_NAME}\Uninstall NetStealth.lnk"
  RMDir "$SMPROGRAMS\${APP_NAME}"
  DeleteRegKey HKLM "${UNINSTALL_KEY}"
  RMDir /r "$INSTDIR"
SectionEnd
