Unicode true
!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "x64.nsh"
!include "WinVer.nsh"
!include "Sections.nsh"
!include "FileFunc.nsh"

Name "${APP_NAME}"
OutFile "${OUTPUT_FILE}"
InstallDir "$LOCALAPPDATA\Programs\${APP_ID}"
InstallDirRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APP_ID}" "InstallLocation"
RequestExecutionLevel user
SetCompressor /SOLID lzma
SetCompressorDictSize 32
SetDatablockOptimize on
BrandingText "Coritex Network  /  ${RELEASE_NAME}"
AllowRootDirInstall false
ShowInstDetails show
ShowUninstDetails show
SetFont "Segoe UI" 9
ManifestDPIAware true
VIProductVersion "${APP_VERSION_QUAD}"
VIAddVersionKey /LANG=1033 "ProductName" "${APP_NAME}"
VIAddVersionKey /LANG=1033 "ProductVersion" "${APP_VERSION}"
VIAddVersionKey /LANG=1033 "FileVersion" "${APP_VERSION}"
VIAddVersionKey /LANG=1033 "CompanyName" "Coritex Network"
VIAddVersionKey /LANG=1033 "FileDescription" "${APP_NAME} Windows x64 Setup"
VIAddVersionKey /LANG=1033 "LegalCopyright" "Coritex Network; third-party notices included"

!define MUI_ICON "${BRAND_ICON}"
!define MUI_UNICON "${BRAND_ICON}"
!define MUI_BGCOLOR "171714"
!define MUI_TEXTCOLOR "EDE8DB"
!define MUI_INSTFILESPAGE_COLORS "EDE8DB 22231E"
!define MUI_INSTFILESPAGE_PROGRESSBAR "smooth colored"
!define MUI_FORCECLASSICCONTROLS
!define MUI_CUSTOMFUNCTION_GUIINIT CorionThemeWindow
!define MUI_CUSTOMFUNCTION_UNGUIINIT un.CorionThemeWindow
!define MUI_ABORTWARNING
!define MUI_CUSTOMFUNCTION_ABORT CorionUserAbort
!define MUI_WELCOMEPAGE_TITLE "Install ${APP_NAME}"
!define MUI_WELCOMEPAGE_TEXT "A calmer place to explore.$\r$\n$\r$\nClose Corion before updating. Your profiles, extensions and settings are kept."
!define MUI_FINISHPAGE_RUN "$INSTDIR\Corion.exe"
!define MUI_FINISHPAGE_RUN_TEXT "Open ${APP_NAME}"
!define MUI_FINISHPAGE_RUN_NOTCHECKED
!define MUI_FINISHPAGE_REBOOTLATER_DEFAULT
!define MUI_FINISHPAGE_TITLE "Corion is ready"
!define MUI_FINISHPAGE_TEXT "Installed for your Windows account.$\r$\n$\r$\nYour profiles, extensions and settings are ready where you left them."
!define MUI_PAGE_CUSTOMFUNCTION_SHOW CorionWelcomeShow
!define MUI_PAGE_CUSTOMFUNCTION_DESTROYED CorionHeroDestroy
!insertmacro MUI_PAGE_WELCOME
Page custom CorionOptionsCreate CorionOptionsLeave
!define MUI_PAGE_CUSTOMFUNCTION_SHOW CorionProgressShow
!insertmacro MUI_PAGE_INSTFILES
!define MUI_PAGE_CUSTOMFUNCTION_SHOW CorionFinishShow
!define MUI_PAGE_CUSTOMFUNCTION_DESTROYED CorionHeroDestroy
!insertmacro MUI_PAGE_FINISH
!define MUI_PAGE_CUSTOMFUNCTION_SHOW un.CorionConfirmShow
!insertmacro MUI_UNPAGE_CONFIRM
!define MUI_PAGE_CUSTOMFUNCTION_SHOW un.CorionProgressShow
!insertmacro MUI_UNPAGE_INSTFILES
!define MUI_FINISHPAGE_TITLE "Corion has been removed"
!define MUI_FINISHPAGE_TEXT "The browser files and shortcuts have been removed.$\r$\n$\r$\nYour browsing data and saved logins remain on this Windows account."
!define MUI_PAGE_CUSTOMFUNCTION_SHOW un.CorionFinishShow
!define MUI_PAGE_CUSTOMFUNCTION_DESTROYED un.CorionHeroDestroy
!insertmacro MUI_UNPAGE_FINISH
!insertmacro MUI_LANGUAGE "English"

Var PowerShellExe
Var PrerequisiteExit
Var CorionTransactionActive
Var CorionTransactionDirectory
Var CorionLogPath
Var CorionCancelRequested
Var CorionDesktopOption
Var CorionStartMenuOption
Var CorionDesktopShortcutPath
Var CorionStartMenuShortcutPath
Var CorionMutex
Var CorionFilesWritten
Var CorionCancelAfterFiles
Var CorionCancelAfterRegistration
Var CorionReasonPath
Var CorionFailureReason
Var CorionTargetExisted
Var CorionInSection
Var CorionDesktopArg
Var CorionStartMenuArg
Var CorionProgressPath
Var CorionCancelPath
Var CorionLogMessage

!macro RequireSuccessfulWrite
    ${If} ${Errors}
        StrCpy $9 "Setup could not write a required file, shortcut, or registration."
        Call CorionFail
        SetErrorLevel 1
        Abort
    ${EndIf}
!macroend

!macro InstallOwnedFile SOURCE
    Call CorionCheckCancellation
    ClearErrors
    File "${SOURCE}"
    !insertmacro RequireSuccessfulWrite
    IntOp $CorionFilesWritten $CorionFilesWritten + 1
    StrCpy $CorionLogMessage "copying"
    Call CorionWriteProgress
!ifdef TEST_BUILD
    ${If} $CorionCancelAfterFiles > 0
    ${AndIf} $CorionFilesWritten == $CorionCancelAfterFiles
        StrCpy $CorionCancelRequested 1
    ${EndIf}
!endif
    Call CorionCheckCancellation
!macroend

!macro DeleteOwnedFile TARGET
    ${If} ${FileExists} "${TARGET}"
        ClearErrors
        Delete "${TARGET}"
        ${If} ${Errors}
            Call un.RestoreRecovery
            MessageBox MB_ICONSTOP "Uninstall could not remove a required file. Close Corion/check file permissions and run uninstall again. Recovery information has been kept.$\r$\n$\r$\n${TARGET}" /SD IDOK
            SetErrorLevel 1
            Abort
        ${EndIf}
    ${EndIf}
!macroend

!macro Bootstrap
    ${IfNot} ${IsNativeAMD64}
        MessageBox MB_ICONSTOP "Corion requires an x64 Windows PC. ARM64 and 32-bit Windows are not supported by this package." /SD IDOK
        SetErrorLevel 1
        Quit
    ${EndIf}
    ${IfNot} ${AtLeastWin10}
        MessageBox MB_ICONSTOP "Corion requires Windows 10 build 19041 or later, or Windows 11." /SD IDOK
        SetErrorLevel 1
        Quit
    ${EndIf}
    SetRegView 64
    ReadRegStr $0 HKLM "SOFTWARE\Microsoft\Windows NT\CurrentVersion" "CurrentBuildNumber"
    IntCmpU $0 19041 CorionSupportedBuild CorionUnsupportedBuild CorionSupportedBuild
    CorionUnsupportedBuild:
        MessageBox MB_ICONSTOP "Corion requires Windows build 19041 or later. Update Windows before installing." /SD IDOK
        SetErrorLevel 1
        Quit
    CorionSupportedBuild:
    SetShellVarContext current
    SetRegView 64
    InitPluginsDir
    SetOutPath "$PLUGINSDIR"
    File /oname=install-checks.ps1 "${INSTALL_CHECK_SCRIPT}"
    StrCpy $PowerShellExe "$WINDIR\Sysnative\WindowsPowerShell\v1.0\powershell.exe"
    IfFileExists "$PowerShellExe" +2
        StrCpy $PowerShellExe "$WINDIR\System32\WindowsPowerShell\v1.0\powershell.exe"
!macroend

!macro AcquireSetupMutex
    System::Call 'kernel32::CreateMutexW(p 0, i 0, w "Local\${APP_ID}Setup")p.r0 ?e'
    Pop $1
    StrCpy $CorionMutex $0
    ${If} $0 == 0
        MessageBox MB_ICONSTOP "Corion setup could not acquire its installation lock. Try again after other setup operations finish." /SD IDOK
        SetErrorLevel 1
        Quit
    ${EndIf}
    ${If} $1 == 183
        System::Call 'kernel32::CloseHandle(p $CorionMutex)'
        StrCpy $CorionMutex 0
        MessageBox MB_ICONSTOP "Another Corion setup or uninstall is open. Close it before continuing." /SD IDOK
        SetErrorLevel 1
        Quit
    ${EndIf}
!macroend

!macro ReleaseSetupMutex
    ${If} $CorionMutex != 0
        System::Call 'kernel32::CloseHandle(p $CorionMutex)'
        StrCpy $CorionMutex 0
    ${EndIf}
!macroend

!macro SetShortcutPaths
    StrCpy $CorionDesktopShortcutPath "$DESKTOP\${APP_NAME}.lnk"
    StrCpy $CorionStartMenuShortcutPath "$SMPROGRAMS\${APP_NAME}\${APP_NAME}.lnk"
!ifdef TEST_BUILD
    StrCpy $CorionDesktopShortcutPath "$INSTDIR\.installer-smoke-shortcuts\Desktop.lnk"
    StrCpy $CorionStartMenuShortcutPath "$INSTDIR\.installer-smoke-shortcuts\StartMenu.lnk"
!endif
!macroend

Function .onInit
    !insertmacro Bootstrap
    StrCpy $CorionTransactionActive 0
    StrCpy $CorionCancelRequested 0
    StrCpy $CorionDesktopOption 1
    StrCpy $CorionStartMenuOption 1
    ReadINIStr $0 "$INSTDIR\install-state.ini" "Corion" "DesktopShortcut"
    ${If} $0 == 0
        StrCpy $CorionDesktopOption 0
    ${EndIf}
    ReadINIStr $0 "$INSTDIR\install-state.ini" "Corion" "StartMenuShortcut"
    ${If} $0 == 0
        StrCpy $CorionStartMenuOption 0
    ${EndIf}
    StrCpy $CorionFilesWritten 0
    StrCpy $CorionCancelAfterFiles 0
    StrCpy $CorionCancelAfterRegistration 0
    StrCpy $CorionTransactionDirectory "$LOCALAPPDATA\${APP_ID}Setup\Recovery"
    CreateDirectory "$LOCALAPPDATA\${APP_ID}Setup\Logs"
    StrCpy $CorionLogPath "$LOCALAPPDATA\${APP_ID}Setup\Logs\setup.log"
    StrCpy $CorionReasonPath "$PLUGINSDIR\failure-reason.txt"
    StrCpy $CorionProgressPath ""
    StrCpy $CorionCancelPath ""
    StrCpy $CorionInSection 0
    StrCpy $CorionFailureReason ""
    # Options used by the animated Corion Setup window, which runs this engine silently.
    ${GetParameters} $0
    ClearErrors
    ${GetOptions} $0 "/NODESKTOP" $1
    ${IfNot} ${Errors}
        StrCpy $CorionDesktopOption 0
    ${EndIf}
    ClearErrors
    ${GetOptions} $0 "/NOSTARTMENU" $1
    ${IfNot} ${Errors}
        StrCpy $CorionStartMenuOption 0
    ${EndIf}
    ClearErrors
    ${GetOptions} $0 "/PROGRESSFILE=" $1
    ${IfNot} ${Errors}
        StrCpy $CorionProgressPath $1
    ${EndIf}
    ClearErrors
    ${GetOptions} $0 "/CANCELFILE=" $1
    ${IfNot} ${Errors}
        StrCpy $CorionCancelPath $1
    ${EndIf}
    ClearErrors
    ${GetOptions} $0 "/REASONFILE=" $1
    ${IfNot} ${Errors}
        StrCpy $CorionReasonPath $1
    ${EndIf}
    ClearErrors
    Call CorionCaptureTargetState
    !insertmacro AcquireSetupMutex
!ifdef TEST_BUILD
    ${GetParameters} $0
    ClearErrors
    ${GetOptions} $0 "/CANCELAFTERFILES=" $CorionCancelAfterFiles
    ClearErrors
    ${GetOptions} $0 "/CANCELAFTERREGISTRATION=" $CorionCancelAfterRegistration
!endif
    File /oname=install-transaction.ps1 "${TRANSACTION_SCRIPT}"
    File /oname=install-prerequisites.ps1 "${PREREQUISITE_SCRIPT}"
    File /oname=runtime-manifest.json "${GENERATED_DIR}\runtime-manifest.json"
    File /oname=payload-files.json "${GENERATED_DIR}\payload-files.json"
    File /oname=set-taskbar-shortcuts.ps1 "${__FILEDIR__}\set-taskbar-shortcuts.ps1"
    File /oname=WindowsShortcutIdentity.cs "${__FILEDIR__}\WindowsShortcutIdentity.cs"
!if "${APP_ID}" == "Corion"
    File /oname=takeover-early.ps1 "${__FILEDIR__}\takeover-early.ps1"
!endif
FunctionEnd

!macro ConfigureTaskbarShortcut SHORTCUT
    nsExec::ExecToLog '"$PowerShellExe" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$PLUGINSDIR\set-taskbar-shortcuts.ps1" -ShortcutPath "${SHORTCUT}" -ExpectedExecutable "$INSTDIR\Corion.exe" -AppId "${TASKBAR_APP_ID}"'
    Pop $0
    ${If} $0 != 0
        StrCpy $9 "Setup could not configure the taskbar shortcut."
        Call CorionFail
        SetErrorLevel 1
        Abort
    ${EndIf}
!macroend

Function un.onInit
    !insertmacro Bootstrap
    !insertmacro AcquireSetupMutex
    !insertmacro SetShortcutPaths
    File /oname=install-transaction.ps1 "${TRANSACTION_SCRIPT}"
FunctionEnd

Function un.onGUIEnd
    !insertmacro ReleaseSetupMutex
FunctionEnd

Function un.RestoreRecovery
    # Restore only missing installer metadata if a later cleanup step fails.
    # Registration remains until every owned-file removal succeeds.
    ${IfNot} ${FileExists} "$INSTDIR\installed-files.json"
        CopyFiles /SILENT "$PLUGINSDIR\installed-files.json" "$INSTDIR\installed-files.json"
    ${EndIf}
    ${IfNot} ${FileExists} "$INSTDIR\install-state.ini"
        CopyFiles /SILENT "$PLUGINSDIR\install-state.ini" "$INSTDIR\install-state.ini"
    ${EndIf}
    ${IfNot} ${FileExists} "$INSTDIR\Uninstall.exe"
        CopyFiles /SILENT "$PLUGINSDIR\Uninstall.exe" "$INSTDIR\Uninstall.exe"
    ${EndIf}
FunctionEnd

Function CorionSetShortcutPaths
    !insertmacro SetShortcutPaths
FunctionEnd

# Appends one timestamped line. NSIS opens "a" files at offset 0, so seek to the
# end first; without it this overwrote the start of the log (COR-006).
Function CorionLogLine
    Push $0
    Push $1
    Push $2
    Push $3
    Push $4
    Push $5
    Push $6
    Push $7
    ${GetTime} "" "L" $0 $1 $2 $3 $4 $5 $6
    ClearErrors
    FileOpen $7 "$CorionLogPath" a
    ${IfNot} ${Errors}
        FileSeek $7 0 END
        FileWrite $7 "$2-$1-$0T$4:$5:$6 $CorionLogMessage$\r$\n"
        FileClose $7
    ${EndIf}
    Pop $7
    Pop $6
    Pop $5
    Pop $4
    Pop $3
    Pop $2
    Pop $1
    Pop $0
FunctionEnd

# Phase or file count for the animated setup window. ASCII only.
Function CorionWriteProgress
    ${If} $CorionProgressPath != ""
        Push $7
        ClearErrors
        FileOpen $7 "$CorionProgressPath" w
        ${IfNot} ${Errors}
            FileWrite $7 "$CorionLogMessage $CorionFilesWritten ${PAYLOAD_FILE_COUNT}$\r$\n"
            FileClose $7
        ${EndIf}
        Pop $7
    ${EndIf}
FunctionEnd

# The one-line reason a check script wrote (UTF-16LE, no BOM).
Function CorionReadReason
    StrCpy $CorionFailureReason ""
    Push $7
    ClearErrors
    FileOpen $7 "$CorionReasonPath" r
    ${IfNot} ${Errors}
        FileReadUTF16LE $7 $CorionFailureReason
        FileClose $7
    ${EndIf}
    Pop $7
FunctionEnd

Function CorionCaptureTargetState
    ${If} ${FileExists} "$INSTDIR\*.*"
        StrCpy $CorionTargetExisted 1
    ${Else}
        StrCpy $CorionTargetExisted 0
    ${EndIf}
FunctionEnd

# Only the shortcuts that will be written are passed, and so checked (COR-003).
Function CorionShortcutArguments
    StrCpy $CorionDesktopArg ""
    StrCpy $CorionStartMenuArg ""
    ${If} $CorionDesktopOption == 1
        StrCpy $CorionDesktopArg '-DesktopShortcutPath "$CorionDesktopShortcutPath"'
    ${EndIf}
    ${If} $CorionStartMenuOption == 1
        StrCpy $CorionStartMenuArg '-StartMenuShortcutPath "$CorionStartMenuShortcutPath"'
    ${EndIf}
FunctionEnd

# Removes the target only when it did not exist before setup and is empty
# (RMDir without /r never deletes contents). Rollback covers later phases.
Function CorionRemoveCreatedTarget
    ${If} $CorionTargetExisted == 0
    ${AndIf} $CorionTransactionActive == 0
    ${AndIf} ${FileExists} "$INSTDIR\*.*"
        SetOutPath "$PLUGINSDIR"
        RMDir "$INSTDIR"
        ${IfNot} ${FileExists} "$INSTDIR\*.*"
            StrCpy $CorionLogMessage "Removed the empty folder setup created: $INSTDIR"
            Call CorionLogLine
        ${EndIf}
    ${EndIf}
FunctionEnd

Function CorionRecoverPending
    nsExec::ExecToLog '"$PowerShellExe" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$PLUGINSDIR\install-transaction.ps1" -Action Rollback -InstallDirectory "$INSTDIR" -AppId "${APP_ID}" -AppName "${APP_NAME}" -TransactionDirectory "$CorionTransactionDirectory" -LogPath "$CorionLogPath"'
    Pop $0
    ${If} $0 != 0
        StrCpy $9 "An unfinished update needs recovery. Close Corion and run setup with the same installation folder. Recovery files have been kept."
        Call CorionFail
    ${EndIf}
FunctionEnd

Function CorionRollback
    ${If} $CorionTransactionActive == 1
        DetailPrint "Restoring the previous installation..."
        # NSIS's working directory otherwise keeps a fresh target open.
        SetOutPath "$PLUGINSDIR"
        nsExec::ExecToLog '"$PowerShellExe" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$PLUGINSDIR\install-transaction.ps1" -Action Rollback -InstallDirectory "$INSTDIR" -AppId "${APP_ID}" -AppName "${APP_NAME}" -TransactionDirectory "$CorionTransactionDirectory" -LogPath "$CorionLogPath"'
        Pop $0
        ${If} $0 == 0
            StrCpy $CorionTransactionActive 0
        ${Else}
            MessageBox MB_ICONSTOP "Setup could not finish restoring the previous installation. Close Corion and retry setup with this same folder. Recovery files have been kept.$\r$\n$\r$\nLog: $CorionLogPath" /SD IDOK
        ${EndIf}
    ${EndIf}
FunctionEnd

Function CorionFail
    Call CorionReadReason
    StrCpy $CorionLogMessage "$9"
    Call CorionLogLine
    DetailPrint "$9"
    ${If} $CorionFailureReason != ""
        # Its own line with the full path; the column is widened below (COR-002).
        DetailPrint "Reason: $CorionFailureReason"
        StrCpy $9 "$9$\r$\n$\r$\n$CorionFailureReason"
    ${EndIf}
    DetailPrint "Log: $CorionLogPath"
    ${If} $CorionInSection == 1
        # LVM_SETCOLUMNWIDTH, LVSCW_AUTOSIZE: long paths scroll instead of being cut off.
        SendMessage $mui.InstFilesPage.Log 0x101E 0 -1
    ${EndIf}
    Call CorionRollback
    Call CorionRemoveCreatedTarget
    StrCpy $CorionLogMessage "failed"
    Call CorionWriteProgress
    ${If} $CorionInSection == 1
    ${AndIf} $CorionTransactionActive == 0
        # Retry returns to the options page, so the user can change the folder or
        # shortcuts without restarting the wizard (COR-005).
        MessageBox MB_RETRYCANCEL|MB_ICONSTOP "$9$\r$\n$\r$\nLog: $CorionLogPath$\r$\n$\r$\nRetry goes back to the options. Ctrl+C copies this message." /SD IDCANCEL IDRETRY CorionFailRetry
    ${Else}
        MessageBox MB_ICONSTOP "$9$\r$\n$\r$\nLog: $CorionLogPath$\r$\n$\r$\nCtrl+C copies this message." /SD IDOK
    ${EndIf}
    SetErrorLevel 1
    Abort
    CorionFailRetry:
    StrCpy $CorionInSection 0
    System::Call 'user32::PostMessageW(p $HWNDPARENT, i 0x408, i -1, i 0)'
    SetErrorLevel 1
    Abort
FunctionEnd

Function CorionCheckCancellation
    ${If} $CorionCancelPath != ""
    ${AndIf} ${FileExists} "$CorionCancelPath"
        StrCpy $CorionCancelRequested 1
    ${EndIf}
    ${If} $CorionCancelRequested == 1
        DetailPrint "Installation canceled. Restoring the previous application..."
        Call CorionRollback
        Call CorionRemoveCreatedTarget
        StrCpy $CorionLogMessage "canceled"
        Call CorionWriteProgress
        SetErrorLevel 2
        Abort
    ${EndIf}
FunctionEnd

Function CorionUserAbort
    ${If} $CorionTransactionActive == 1
        StrCpy $CorionCancelRequested 1
        Abort
    ${EndIf}
FunctionEnd

Function .onInstFailed
    Call CorionRollback
FunctionEnd

Function .onGUIEnd
    Call CorionRollback
    !insertmacro ReleaseSetupMutex
FunctionEnd

Section "Corion browser (required)" BrowserSection
    SectionIn RO
    StrCpy $CorionInSection 1
    StrCpy $CorionFilesWritten 0
    StrCpy $CorionCancelRequested 0
    StrCpy $CorionLogMessage "checking"
    Call CorionWriteProgress
    Call CorionSetShortcutPaths
    Call CorionShortcutArguments
    Call CorionRecoverPending
    Call CorionCheckCancellation
    DetailPrint "Checking installation directory and running browser files..."
    nsExec::ExecToLog '"$PowerShellExe" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$PLUGINSDIR\install-checks.ps1" -InstallDirectory "$INSTDIR" -AppId "${APP_ID}" -LogPath "$CorionLogPath" -ReasonPath "$CorionReasonPath"'
    Pop $0
    ${If} $0 != 0
        StrCpy $9 "Setup cannot use this folder, or Corion is still open."
        Call CorionFail
    ${EndIf}
    StrCpy $CorionLogMessage "runtimes"
    Call CorionWriteProgress
    DetailPrint "Checking Microsoft runtime prerequisites..."
!ifndef TEST_BUILD
    nsExec::ExecToLog '"$PowerShellExe" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$PLUGINSDIR\install-prerequisites.ps1" -ManifestPath "$PLUGINSDIR\runtime-manifest.json" -LogPath "$CorionLogPath"'
    Pop $PrerequisiteExit
!else
    StrCpy $PrerequisiteExit 0
    DetailPrint "Sandbox test package: Microsoft prerequisites are not changed."
!endif
    ${If} $PrerequisiteExit == 3010
        SetRebootFlag true
    ${ElseIf} $PrerequisiteExit != 0
        StrCpy $9 "A required Microsoft runtime could not be installed. Check your internet connection and the setup log, then try again."
        Call CorionFail
    ${EndIf}
    Call CorionCheckCancellation
    nsExec::ExecToLog '"$PowerShellExe" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$PLUGINSDIR\install-transaction.ps1" -Action Begin -InstallDirectory "$INSTDIR" -AppId "${APP_ID}" -AppName "${APP_NAME}" -TransactionDirectory "$CorionTransactionDirectory" -PayloadManifestPath "$PLUGINSDIR\payload-files.json" $CorionDesktopArg $CorionStartMenuArg -LogPath "$CorionLogPath" -ReasonPath "$CorionReasonPath"'
    Pop $0
    ${If} $0 != 0
        StrCpy $9 "Setup stopped before changing any files."
        Call CorionFail
    ${EndIf}
    StrCpy $CorionTransactionActive 1
    StrCpy $CorionLogMessage "copying"
    Call CorionWriteProgress
    # Cancellation is handled between owned-file writes, then rolls back.
    EnableWindow $mui.Button.Cancel 1
    Call CorionCheckCancellation
    ClearErrors
    SetOutPath "$INSTDIR"
    WriteINIStr "$INSTDIR\install-state.ini" "Corion" "AppId" "${APP_ID}"
    WriteINIStr "$INSTDIR\install-state.ini" "Corion" "Version" "${APP_VERSION}"
    WriteINIStr "$INSTDIR\install-state.ini" "Corion" "DesktopShortcut" "$CorionDesktopOption"
    WriteINIStr "$INSTDIR\install-state.ini" "Corion" "StartMenuShortcut" "$CorionStartMenuOption"
    !insertmacro RequireSuccessfulWrite
    ClearErrors
    File /oname=installed-files.json "${GENERATED_DIR}\payload-files.json"
    !insertmacro RequireSuccessfulWrite
    ClearErrors
    WriteUninstaller "$INSTDIR\Uninstall.exe"
    !insertmacro RequireSuccessfulWrite
    !include "${GENERATED_DIR}\install-files.nsh"
    SetOutPath "$INSTDIR"
    ${If} $CorionStartMenuOption == 1
        ClearErrors
!ifndef TEST_BUILD
        CreateDirectory "$SMPROGRAMS\${APP_NAME}"
!endif
!ifdef TEST_BUILD
        CreateDirectory "$INSTDIR\.installer-smoke-shortcuts"
!endif
        CreateShortCut "$CorionStartMenuShortcutPath" "$INSTDIR\Corion.exe" "" "$INSTDIR\assets\brand\corion.ico" 0
        !insertmacro RequireSuccessfulWrite
        !insertmacro ConfigureTaskbarShortcut "$CorionStartMenuShortcutPath"
    ${Else}
        # Retain an existing user's shortcut when this update does not request one.
        DetailPrint "Start menu shortcut creation skipped."
    ${EndIf}
    ${If} $CorionDesktopOption == 1
        ClearErrors
!ifdef TEST_BUILD
        CreateDirectory "$INSTDIR\.installer-smoke-shortcuts"
!endif
        CreateShortCut "$CorionDesktopShortcutPath" "$INSTDIR\Corion.exe" "" "$INSTDIR\assets\brand\corion.ico" 0
        !insertmacro RequireSuccessfulWrite
        !insertmacro ConfigureTaskbarShortcut "$CorionDesktopShortcutPath"
    ${EndIf}
    ClearErrors
    WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APP_ID}" "DisplayName" "${APP_NAME}"
    WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APP_ID}" "DisplayVersion" "${APP_VERSION}"
    WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APP_ID}" "Publisher" "Coritex Network"
    WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APP_ID}" "InstallLocation" "$INSTDIR"
    WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APP_ID}" "DisplayIcon" "$INSTDIR\assets\brand\corion.ico"
    WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APP_ID}" "UninstallString" '$\"$INSTDIR\Uninstall.exe$\"'
    WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APP_ID}" "QuietUninstallString" '$\"$INSTDIR\Uninstall.exe$\" /S'
    WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APP_ID}" "EstimatedSize" ${ESTIMATED_SIZE}
    WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APP_ID}" "NoModify" 1
    WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APP_ID}" "NoRepair" 1
    !insertmacro RequireSuccessfulWrite
!ifdef TEST_BUILD
    ${If} $CorionCancelAfterRegistration == 1
        StrCpy $CorionCancelRequested 1
    ${EndIf}
!endif
    Call CorionCheckCancellation
    StrCpy $CorionLogMessage "finishing"
    Call CorionWriteProgress
    nsExec::ExecToLog '"$PowerShellExe" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$PLUGINSDIR\install-transaction.ps1" -Action Commit -InstallDirectory "$INSTDIR" -AppId "${APP_ID}" -AppName "${APP_NAME}" -TransactionDirectory "$CorionTransactionDirectory" -LogPath "$CorionLogPath"'
    Pop $0
    ${If} $0 != 0
        StrCpy $9 "Setup could not verify the completed installation. Restoring the previous application."
        Call CorionFail
    ${EndIf}
    StrCpy $CorionTransactionActive 0
!if "${APP_ID}" == "CorionEarly"
!if "${APP_NAME}" != "Corion Early"
    ; 5.0 Beta installs over Corion Early (same folder and profile): drop the old-name shortcuts.
    Delete "$DESKTOP\Corion Early.lnk"
    Delete "$SMPROGRAMS\Corion Early\Corion Early.lnk"
    RMDir "$SMPROGRAMS\Corion Early"
!endif
!endif
!if "${APP_ID}" == "Corion"
    ; 5.0 replaces the tester app (Corion Early/Beta/Alpha): its data comes over, the old app goes. Never fails setup.
    nsExec::ExecToLog '"$PowerShellExe" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$PLUGINSDIR\takeover-early.ps1" -InstallDirectory "$INSTDIR" -LogPath "$CorionLogPath"'
    Pop $0
!endif
    StrCpy $CorionInSection 0
    StrCpy $CorionLogMessage "done"
    Call CorionWriteProgress
    ${If} $PrerequisiteExit == 3010
        DetailPrint "Microsoft requested a Windows restart before Corion is opened."
        SetErrorLevel 3010
    ${EndIf}
SectionEnd

Section "Uninstall"
    nsExec::ExecToLog '"$PowerShellExe" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$PLUGINSDIR\install-checks.ps1" -InstallDirectory "$INSTDIR" -AppId "${APP_ID}" -Uninstall'
    Pop $0
    ${If} $0 != 0
        MessageBox MB_ICONSTOP "Uninstall cannot continue. Close Corion and check the Details log, then try again." /SD IDOK
        SetErrorLevel 1
        Abort
    ${EndIf}
    ClearErrors
    CopyFiles /SILENT "$INSTDIR\installed-files.json" "$PLUGINSDIR\installed-files.json"
    CopyFiles /SILENT "$INSTDIR\install-state.ini" "$PLUGINSDIR\install-state.ini"
    CopyFiles /SILENT "$INSTDIR\Uninstall.exe" "$PLUGINSDIR\Uninstall.exe"
    ${If} ${Errors}
        MessageBox MB_ICONSTOP "Uninstall could not prepare its recovery files. Check disk space/permissions and try again. No browser files were removed." /SD IDOK
        SetErrorLevel 1
        Abort
    ${EndIf}
    nsExec::ExecToLog '"$PowerShellExe" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$PLUGINSDIR\install-transaction.ps1" -Action RemoveShortcuts -InstallDirectory "$INSTDIR" -AppId "${APP_ID}" -AppName "${APP_NAME}" -DesktopShortcutPath "$CorionDesktopShortcutPath" -StartMenuShortcutPath "$CorionStartMenuShortcutPath"'
    Pop $0
    ${If} $0 != 0
        MessageBox MB_ICONSTOP "Uninstall could not safely remove this installation's shortcuts. Close applications using them and run uninstall again. Browser files were retained." /SD IDOK
        SetErrorLevel 1
        Abort
    ${EndIf}
    !include "${GENERATED_DIR}\uninstall-files.nsh"
!ifdef TEST_BUILD
    RMDir "$INSTDIR\.installer-smoke-shortcuts"
!endif
!ifndef TEST_BUILD
    RMDir "$SMPROGRAMS\${APP_NAME}"
!endif
    # The payload must be gone before removing the repair/uninstall entry.
    !insertmacro DeleteOwnedFile "$INSTDIR\installed-files.json"
    !insertmacro DeleteOwnedFile "$INSTDIR\install-state.ini"
    Delete "$INSTDIR\import-request.json"
    ClearErrors
    !insertmacro DeleteOwnedFile "$INSTDIR\Uninstall.exe"
    # QA COR-027: every copy shares the APP_ID key, so only remove it when it
    # points at this copy (or at nothing). A second copy must not unregister the main one.
    ClearErrors
    ReadRegStr $R8 HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APP_ID}" "InstallLocation"
    ClearErrors
    ${If} $R8 == ""
    ${OrIf} $R8 == "$INSTDIR"
    ${OrIf} $R8 == "$INSTDIR\"
        DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\${APP_ID}"
        ${If} ${Errors}
            Call un.RestoreRecovery
            MessageBox MB_ICONSTOP "The browser files were removed, but Windows registration could not be cleared. Run uninstall again to finish." /SD IDOK
            SetErrorLevel 1
            Abort
        ${EndIf}
    ${EndIf}
    # Non-recursive: user-created files and the separate browser profile survive.
    RMDir "$INSTDIR"
SectionEnd

# Native page callbacks share the transaction and shortcut options above.
!include "${__FILEDIR__}\Corion.UI.nsh"
