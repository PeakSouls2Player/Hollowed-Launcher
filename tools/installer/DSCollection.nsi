; Dark Souls Hollowed Collection - per-user Windows installer (NSIS 3, Unicode).
;
;   makensis -DVERSION=0.9.0-alpha -DSTAGE=<exported launcher folder> -DOUTFILE=<setup.exe> tools/installer/DSCollection.nsi
;
; STAGE is the folder package-beta.ps1 (or the cloud export) builds: DSCollection.exe, data_*\, data\, the native dlls,
; THIRD-PARTY-NOTICES.txt and README. The mods pack (about 9.5 GB) is not inside: the installer extracts
; DSCollection-<VERSION>-mods.zip from beside itself (or one the player picks) into <install>\mods with Windows' tar.
;
; Per-user: %LocalAppData%\Programs\DSCollection, no admin prompt, so the launcher's updater can write there later.
; Uninstall removes only what the installer put there (and the updater's .dsc-update state). It never touches the games'
; saves; the launcher's own settings folder (%LocalAppData%\DSCollection) goes only when the player ticks that box.

!ifndef VERSION
  !error "pass -DVERSION=..."
!endif
!ifndef STAGE
  !error "pass -DSTAGE=<exported launcher folder>"
!endif
!ifndef OUTFILE
  !define OUTFILE "DSCollection-${VERSION}-setup.exe"
!endif

Unicode true
ManifestDPIAware true
RequestExecutionLevel user
SetCompressor /SOLID lzma
SetCompressorDictSize 64

!define APP "Dark Souls Hollowed Collection"
!define EXE "DSCollection.exe"
!define UNINST_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\DSCollection"
!define MODS_ZIP "DSCollection-${VERSION}-mods.zip"

Name "${APP}"
OutFile "${OUTFILE}"
InstallDir "$LOCALAPPDATA\Programs\DSCollection"
InstallDirRegKey HKCU "${UNINST_KEY}" "InstallLocation"
BrandingText "${APP} ${VERSION}"
VIProductVersion "0.9.0.0"
VIAddVersionKey "ProductName" "${APP}"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "FileDescription" "${APP} installer"
VIAddVersionKey "LegalCopyright" "Unofficial fan project. Dark Souls is a trademark of FromSoftware / Bandai Namco."

!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "FileFunc.nsh"
!include "nsDialogs.nsh"

!define MUI_ICON "${STAGE}\..\icon.ico"
!define MUI_UNICON "${STAGE}\..\icon.ico"
!define MUI_ABORTWARNING
!define MUI_WELCOMEPAGE_TITLE "${APP} ${VERSION}"
!define MUI_WELCOMEPAGE_TEXT "One character across Dark Souls Remastered, Dark Souls II: Scholar of the First Sin and Dark Souls III.$\r$\n$\r$\nYou need your own Steam copies of the games. No game files ship with this installer.$\r$\n$\r$\nBack up your saves before your first trip (the README lists where they are).$\r$\n$\r$\nNo administrator rights are needed."
!define MUI_FINISHPAGE_RUN "$INSTDIR\${EXE}"
!define MUI_FINISHPAGE_RUN_TEXT "Start ${APP}"
!define MUI_FINISHPAGE_SHOWREADME "$INSTDIR\README.txt"
!define MUI_FINISHPAGE_SHOWREADME_TEXT "Show the README"
!define MUI_FINISHPAGE_SHOWREADME_NOTCHECKED

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_LICENSE "${STAGE}\THIRD-PARTY-NOTICES.txt"
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
UninstPage custom un.KeepDataPage un.KeepDataLeave
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "English"

Var ModsZip
Var RemoveData
Var RemoveDataBox

Function .onInit
  ; One installer at a time.
  System::Call 'kernel32::CreateMutex(p 0, i 0, t "DSCollectionSetup") p .r1 ?e'
  Pop $R0
  ${If} $R0 == 183
    MessageBox MB_OK|MB_ICONEXCLAMATION "The ${APP} installer is already running." /SD IDOK
    Abort
  ${EndIf}
FunctionEnd

; The launcher must be closed: Windows keeps a running exe locked.
Function CheckLauncherClosed
  retry:
  ${IfNot} ${FileExists} "$INSTDIR\${EXE}"
    Return
  ${EndIf}
  ClearErrors
  FileOpen $0 "$INSTDIR\${EXE}" a
  ${IfNot} ${Errors}
    FileClose $0
    Return
  ${EndIf}
  MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "${APP} is running. Close it (and any game it started), then press Retry." /SD IDCANCEL IDRETRY retry
  Abort
FunctionEnd

Section "${APP} (required)" SecApp
  SectionIn RO
  SetOutPath "$INSTDIR"
  Call CheckLauncherClosed
  ; An update over an older install: its program files go first, so nothing stale is left beside the new ones.
  ; mods\ (the big pack) and .dsc-update are left for the mods section and the updater.
  RMDir /r "$INSTDIR\data_DSCollection.Launcher_windows_x86_64"
  RMDir /r "$INSTDIR\data"
  File /r "${STAGE}\*.*"
  WriteUninstaller "$INSTDIR\Uninstall.exe"

  CreateDirectory "$SMPROGRAMS\${APP}"
  CreateShortcut "$SMPROGRAMS\${APP}\${APP}.lnk" "$INSTDIR\${EXE}"
  CreateShortcut "$SMPROGRAMS\${APP}\Uninstall ${APP}.lnk" "$INSTDIR\Uninstall.exe"

  WriteRegStr HKCU "${UNINST_KEY}" "DisplayName" "${APP}"
  WriteRegStr HKCU "${UNINST_KEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${UNINST_KEY}" "Publisher" "${APP} (fan project)"
  WriteRegStr HKCU "${UNINST_KEY}" "DisplayIcon" "$INSTDIR\${EXE}"
  WriteRegStr HKCU "${UNINST_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINST_KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "${UNINST_KEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKCU "${UNINST_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINST_KEY}" "NoRepair" 1
SectionEnd

Section "Desktop shortcut" SecDesktop
  ; A shortcut of the same name that is already there (an older install's, or one the player made) is left as it is,
  ; and only a shortcut this installer made is removed by the uninstaller.
  ${IfNot} ${FileExists} "$DESKTOP\${APP}.lnk"
    CreateShortcut "$DESKTOP\${APP}.lnk" "$INSTDIR\${EXE}"
    WriteRegDWORD HKCU "${UNINST_KEY}" "DesktopShortcut" 1
  ${EndIf}
SectionEnd

Section "Mods pack (from ${MODS_ZIP})" SecMods
  StrCpy $ModsZip "$EXEDIR\${MODS_ZIP}"
  ${IfNot} ${FileExists} "$ModsZip"
    ; Any DSCollection-*-mods.zip beside the installer.
    FindFirst $0 $1 "$EXEDIR\DSCollection-*-mods.zip"
    ${If} $1 != ""
      StrCpy $ModsZip "$EXEDIR\$1"
    ${EndIf}
    FindClose $0
  ${EndIf}
  ${IfNot} ${FileExists} "$ModsZip"
    MessageBox MB_YESNO|MB_ICONQUESTION "The mods pack (${MODS_ZIP}) is not next to this installer.$\r$\n$\r$\nFind it now? Without it the launcher opens, but Cross Mode cannot start a game. You can run this installer again later." /SD IDNO IDNO mods_skip
    nsDialogs::SelectFileDialog open "$EXEDIR\${MODS_ZIP}" "Mods pack (*.zip)|*.zip"
    Pop $ModsZip
    ${If} $ModsZip == ""
      Goto mods_skip
    ${EndIf}
  ${EndIf}
  DetailPrint "Extracting the mods pack (about 9.5 GB; this takes a few minutes)..."
  SetDetailsPrint listonly
  RMDir /r "$INSTDIR\mods"
  ; Windows 10 1803+ ships bsdtar as tar.exe; it reads ZIP64 archives of any size.
  nsExec::ExecToLog '"$SYSDIR\tar.exe" -x -f "$ModsZip" -C "$INSTDIR"'
  Pop $0
  SetDetailsPrint both
  ${If} $0 == 0
    ; The pack holds each duplicate file once (mods\dedup.tsv); put the copies back.
    InitPluginsDir
    File "/oname=$PLUGINSDIR\restore-dups.ps1" "restore-dups.ps1"
    DetailPrint "Restoring the pack's duplicate files..."
    nsExec::ExecToLog '"$SYSDIR\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$PLUGINSDIR\restore-dups.ps1" -Mods "$INSTDIR\mods"'
    Pop $0
    StrCpy $0 "restore $0"
    ${If} $0 == "restore 0"
      StrCpy $0 0
    ${EndIf}
  ${EndIf}
  ${If} $0 != 0
  ${OrIfNot} ${FileExists} "$INSTDIR\mods\me3\*.*"
    MessageBox MB_OK|MB_ICONEXCLAMATION "The mods pack could not be extracted (tar exit $0). Check there are about 20 GB free, then run this installer again." /SD IDOK
  ${Else}
    DetailPrint "Mods pack installed."
  ${EndIf}
  Goto mods_done
  mods_skip:
    DetailPrint "Mods pack skipped."
  mods_done:
SectionEnd

Section "-size"
  ${GetSize} "$INSTDIR" "/S=0K" $0 $1 $2
  IntFmt $0 "0x%08X" $0
  WriteRegDWORD HKCU "${UNINST_KEY}" "EstimatedSize" "$0"
SectionEnd

!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
  !insertmacro MUI_DESCRIPTION_TEXT ${SecApp} "The launcher (about 250 MB)."
  !insertmacro MUI_DESCRIPTION_TEXT ${SecDesktop} "A shortcut on the desktop."
  !insertmacro MUI_DESCRIPTION_TEXT ${SecMods} "The Collection's mods for all three games, from ${MODS_ZIP} next to this installer (about 20 GB once extracted). Needed to play."
!insertmacro MUI_FUNCTION_DESCRIPTION_END

; ---------------------------------------------------------------- uninstall

Function un.KeepDataPage
  !insertmacro MUI_HEADER_TEXT "Your data" "Your games' saves are never touched."
  nsDialogs::Create 1018
  Pop $0
  ${NSD_CreateLabel} 0 0 100% 48u "The launcher keeps its settings, the shared character, travel backups and caches in %LocalAppData%\DSCollection. They stay unless you tick the box. The games' own save folders are never removed."
  Pop $0
  ${NSD_CreateCheckbox} 0 56u 100% 12u "Also remove the launcher's settings, backups and caches"
  Pop $RemoveDataBox
  nsDialogs::Show
FunctionEnd

Function un.KeepDataLeave
  ${NSD_GetState} $RemoveDataBox $RemoveData
FunctionEnd

Function un.CheckLauncherClosed
  ClearErrors
  FileOpen $0 "$INSTDIR\${EXE}" a
  ${If} ${Errors}
  ${AndIf} ${FileExists} "$INSTDIR\${EXE}"
    MessageBox MB_OK|MB_ICONEXCLAMATION "${APP} is running. Close it (and any game it started), then uninstall again." /SD IDOK
    Abort
  ${EndIf}
  FileClose $0
FunctionEnd

Section "Uninstall"
  Call un.CheckLauncherClosed
  ; Only what the installer and the updater put here; a folder the player shares with other files keeps them.
!include "uninstall-files.nsh"
  RMDir /r "$INSTDIR\mods"
  RMDir /r "$INSTDIR\.dsc-update"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"

  Delete "$SMPROGRAMS\${APP}\${APP}.lnk"
  Delete "$SMPROGRAMS\${APP}\Uninstall ${APP}.lnk"
  RMDir "$SMPROGRAMS\${APP}"
  ReadRegDWORD $0 HKCU "${UNINST_KEY}" "DesktopShortcut"
  ${If} $0 == 1
    Delete "$DESKTOP\${APP}.lnk"
  ${EndIf}
  DeleteRegKey HKCU "${UNINST_KEY}"

  ${If} $RemoveData == ${BST_CHECKED}
    RMDir /r "$LOCALAPPDATA\DSCollection"
  ${EndIf}
SectionEnd
