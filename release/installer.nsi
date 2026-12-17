; Per-user Windows installer (no admin rights, so the in-app updater can write to the folder).
; Built by build_installer.sh: makensis -DVERSION=... -DSOURCE_DIR=... -DOUT_FILE=...
; YFAppCenter runs it with --silent; NSIS itself only knows /S.
Unicode true
!include MUI2.nsh
!include FileFunc.nsh
!include x64.nsh

!define UNINSTALL_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\YFMirror"
!define RUN_KEY "Software\Microsoft\Windows\CurrentVersion\Run"
; Fixed folder: the uninstaller deletes it completely. Settings live in $LOCALAPPDATA\YFMirror.
!define APP_DIR "$LOCALAPPDATA\Programs\YFMirror"

Name "YFMirror"
OutFile "${OUT_FILE}"
RequestExecutionLevel user
SetCompressor /SOLID lzma
BrandingText "YFMirror ${VERSION}"

!define MUI_ICON "${ICON}"
!define MUI_UNICON "${ICON}"
!define MUI_FINISHPAGE_RUN "$INSTDIR\YFMirror.exe"
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "German"

; Running copies (tray, scrcpy, adb) lock their files. CIM because this 32-bit process cannot see the
; paths of 64-bit processes through Get-Process.
!macro StopRunning
  nsExec::Exec `powershell.exe -NoProfile -NonInteractive -Command "$$d = $$env:LOCALAPPDATA + '\Programs\YFMirror\'; Get-CimInstance Win32_Process | Where-Object { $$_.ExecutablePath -and $$_.ExecutablePath.StartsWith($$d, 'OrdinalIgnoreCase') -and $$_.Name -ne 'Uninstall.exe' } | ForEach-Object { Stop-Process -Id $$_.ProcessId -Force }; Start-Sleep -Milliseconds 500"`
  Pop $0
!macroend

Function .onInit
  ${GetParameters} $0
  ClearErrors
  ${GetOptions} $0 "--silent" $1
  ${IfNot} ${Errors}
    SetSilent silent
  ${EndIf}
  ${IfNot} ${RunningX64}
    MessageBox MB_ICONSTOP "YFMirror braucht hier ein 64-Bit-Windows. Für 32 Bit gibt es die ZIP-Datei im Release." /SD IDOK
    Abort
  ${EndIf}
  StrCpy $INSTDIR "${APP_DIR}"
FunctionEnd

Section
  !insertmacro StopRunning
  SetOutPath "$INSTDIR"
  File /r "${SOURCE_DIR}/*"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  CreateShortcut "$SMPROGRAMS\YFMirror.lnk" "$INSTDIR\YFMirror.exe"

  ; YFMirror updates DisplayVersion itself after an in-app update.
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayName" "YFMirror"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayIcon" "$INSTDIR\YFMirror.exe"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "Publisher" "Yannik Fröhlich"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "${UNINSTALL_KEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoRepair" 1
  ${GetSize} "$INSTDIR" "/S=0K" $0 $1 $2
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "EstimatedSize" $0
SectionEnd

Function un.onInit
  StrCpy $INSTDIR "${APP_DIR}"
FunctionEnd

Section Uninstall
  !insertmacro StopRunning
  ; Autostart may belong to a portable copy in another folder, then it stays.
  ReadRegStr $0 HKCU "${RUN_KEY}" "YFMirror"
  ${If} $0 == '"$INSTDIR\YFMirror.exe" --minimized'
    DeleteRegValue HKCU "${RUN_KEY}" "YFMirror"
  ${EndIf}
  Delete "$SMPROGRAMS\YFMirror.lnk"
  RMDir /r "$INSTDIR"
  DeleteRegKey HKCU "${UNINSTALL_KEY}"
SectionEnd
