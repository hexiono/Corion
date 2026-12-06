!ifndef CORION_INSTALLER_UI_INCLUDED
!define CORION_INSTALLER_UI_INCLUDED

# Native MUI2 pages, restyled without a second framework or external plugin.
# Reference: https://nsis.sourceforge.io/Docs/Modern%20UI%202/Readme.html
# Dialog units scale with the native font/DPI; do not replace them with pixels.
Var CorionHeroControl
Var CorionHeroIcon
Var CorionWordmarkFont
Var CorionDesktopCheckbox
Var CorionStartMenuCheckbox
Var CorionOptionsDialog
Var CorionDirectoryField
Var CorionBrowseButton
Var CorionWordmarkControl
Var CorionAccentControl
Var CorionAnimationFrame

# Convert geometry from dialog units using the page's actual font/DPI.
!macro CorionMove PAGE CONTROL X Y WIDTH HEIGHT
    Push $0
    Push $1
    Push $2
    Push $3
    Push $4
    System::Call '*(i ${X}, i ${Y}, i ${WIDTH}, i ${HEIGHT})p.r0'
    System::Call 'user32::MapDialogRect(p ${PAGE}, p r0)'
    System::Call '*$0(i.r1, i.r2, i.r3, i.r4)'
    System::Free $0
    System::Call 'user32::MoveWindow(p ${CONTROL}, i r1, i r2, i r3, i r4, i 1)'
    Pop $4
    Pop $3
    Pop $2
    Pop $1
    Pop $0
!macroend

!macro CorionLabel X Y WIDTH HEIGHT TEXT COLOR
    ${NSD_CreateLabel} ${X} ${Y} ${WIDTH} ${HEIGHT} "${TEXT}"
    Pop $0
    SetCtlColors $0 "${COLOR}" "171714"
!macroend

!macro CorionHero
    ${NSD_CreateIcon} 20u 16u 44u 44u ""
    Pop $CorionHeroControl
    SetCtlColors $CorionHeroControl "EDE8DB" "171714"
    # The existing multi-frame ICO is loaded from the setup/uninstall resource.
    # RESIZETOFIT selects/resizes for this control's DPI-aware size.
    LoadAndSetImage /EXERESOURCE /RESIZETOFIT $CorionHeroControl ${IMAGE_ICON} 0 103 $CorionHeroIcon
    !insertmacro CorionLabel 76u 17u 228u 26u "CORION" "EDE8DB"
    StrCpy $CorionWordmarkControl $0
    CreateFont $CorionWordmarkFont "Segoe UI" 20 700
    SendMessage $0 ${WM_SETFONT} $CorionWordmarkFont 0
    !insertmacro CorionLabel 76u 46u 228u 14u "${APP_DISPLAY_VERSION}  /  ${RELEASE_NAME}" "AAA998"
!macroend

!macro CorionThemeWindow PREFIX
Function ${PREFIX}CorionThemeWindow
    SetCtlColors $HWNDPARENT "EDE8DB" "171714"
    SetCtlColors $mui.Branding.Background "AAA998" "171714"
    SetCtlColors $mui.Branding.Text "AAA998" "171714"
    # Standard Windows caption/buttons retain keyboard and accessibility behavior.
    # Back sat flush against Install and looked cramped; move it left by 6 dialog units.
    GetDlgItem $0 $HWNDPARENT 3
    System::Call '*(i 0, i 0, i 0, i 0)p.r1'
    System::Call 'user32::GetWindowRect(p r0, p r1)'
    System::Call 'user32::MapWindowPoints(p 0, p $HWNDPARENT, p r1, i 2)'
    System::Call '*$1(i.r2, i.r3, i.r4, i.r5)'
    System::Call '*$1(i 0, i 0, i 6, i 0)'
    System::Call 'user32::MapDialogRect(p $HWNDPARENT, p r1)'
    System::Call '*$1(i, i, i.r6, i)'
    System::Free $1
    IntOp $2 $2 - $6
    IntOp $4 $4 - $6
    IntOp $4 $4 - $2
    IntOp $5 $5 - $3
    System::Call 'user32::MoveWindow(p r0, i r2, i r3, i r4, i r5, i 1)'
FunctionEnd
!macroend
!insertmacro CorionThemeWindow ""
!insertmacro CorionThemeWindow "un."

Function CorionWelcomeShow
    ShowWindow $mui.WelcomePage.Image ${SW_HIDE}
    !insertmacro CorionHero
    !insertmacro CorionMove $mui.WelcomePage $mui.WelcomePage.Title 20 83 284 22
    !insertmacro CorionMove $mui.WelcomePage $mui.WelcomePage.Text 20 110 284 60
    SetCtlColors $mui.WelcomePage.Text "AAA998" "171714"
    !insertmacro CorionLabel 76u 67u 228u 2u "" "EDE8DB"
    StrCpy $CorionAccentControl $0
    SetCtlColors $CorionAccentControl "EDE8DB" "D1B68A"
    StrCpy $CorionAnimationFrame 0
    # Windows disables client-area animation for reduced motion. The intro
    # never disables Next or delays installation and can be skipped at any time.
    System::Call 'user32::SystemParametersInfoW(i 0x1042, i 0, *i.r0, i 0)i.r1'
    ${If} $1 != 0
    ${AndIf} $0 != 0
        SetCtlColors $CorionWordmarkControl "5E6053" "171714"
        !insertmacro CorionMove $mui.WelcomePage $CorionAccentControl 76 67 1 2
        ${NSD_CreateTimer} CorionStartupTick 120
    ${EndIf}
FunctionEnd

Function CorionStartupTick
    IntOp $CorionAnimationFrame $CorionAnimationFrame + 1
    ${If} $CorionAnimationFrame == 1
        SetCtlColors $CorionWordmarkControl "7D7E6F" "171714"
    ${ElseIf} $CorionAnimationFrame == 2
        SetCtlColors $CorionWordmarkControl "9C9B89" "171714"
    ${ElseIf} $CorionAnimationFrame == 3
        SetCtlColors $CorionWordmarkControl "B9B6A3" "171714"
    ${ElseIf} $CorionAnimationFrame == 4
        SetCtlColors $CorionWordmarkControl "D5D0BF" "171714"
    ${Else}
        SetCtlColors $CorionWordmarkControl "EDE8DB" "171714"
        ${NSD_KillTimer} CorionStartupTick
    ${EndIf}
    IntOp $0 $CorionAnimationFrame * 45
    !insertmacro CorionMove $mui.WelcomePage $CorionAccentControl 76 67 $0 2
    System::Call 'user32::InvalidateRect(p $CorionWordmarkControl, p 0, i 1)'
FunctionEnd

Function CorionOptionsCreate
    !insertmacro MUI_HEADER_TEXT "Make yourself at home" "Choose where Corion lives and how you open it."
    nsDialogs::Create 1018
    Pop $CorionOptionsDialog
    ${If} $CorionOptionsDialog == error
        Abort
    ${EndIf}
    SetCtlColors $CorionOptionsDialog "EDE8DB" "171714"
    !insertmacro CorionLabel 0u 2u 300u 12u "Install &location" "EDE8DB"
    ${NSD_CreateDirRequest} 0u 20u 243u 14u "$INSTDIR"
    Pop $CorionDirectoryField
    SetCtlColors $CorionDirectoryField "EDE8DB" "22231E"
    ${NSD_CreateBrowseButton} 249u 20u 51u 14u "&Browse..."
    Pop $CorionBrowseButton
    ${NSD_OnClick} $CorionBrowseButton CorionBrowseDirectory
    !insertmacro CorionLabel 0u 42u 300u 24u "A dedicated folder for this Windows account. Existing Corion installations can be updated in place." "AAA998"
    ${NSD_CreateCheckbox} 0u 78u 300u 12u "Create a &desktop shortcut"
    Pop $CorionDesktopCheckbox
    ${NSD_CreateCheckbox} 0u 99u 300u 12u "Create a &Start menu shortcut"
    Pop $CorionStartMenuCheckbox
    System::Call 'uxtheme::SetWindowTheme(p $CorionDesktopCheckbox, w " ", w " ")'
    System::Call 'uxtheme::SetWindowTheme(p $CorionStartMenuCheckbox, w " ", w " ")'
    SetCtlColors $CorionDesktopCheckbox "EDE8DB" "171714"
    SetCtlColors $CorionStartMenuCheckbox "EDE8DB" "171714"
    ${If} $CorionDesktopOption == 1
        ${NSD_Check} $CorionDesktopCheckbox
    ${EndIf}
    ${If} $CorionStartMenuOption == 1
        ${NSD_Check} $CorionStartMenuCheckbox
    ${EndIf}
    !insertmacro CorionLabel 0u 121u 300u 20u "Your local profiles, extensions and settings stay with you." "AAA998"
    SendMessage $mui.Button.Next ${WM_SETTEXT} 0 "STR:&Install"
    nsDialogs::Show
FunctionEnd

Function CorionBrowseDirectory
    Pop $0
    ${NSD_GetText} $CorionDirectoryField $0
    nsDialogs::SelectFolderDialog "Choose a dedicated Corion folder" "$0"
    Pop $0
    ${If} $0 != error
        ${NSD_SetText} $CorionDirectoryField "$0"
    ${EndIf}
FunctionEnd

Function CorionOptionsLeave
    ${NSD_GetText} $CorionDirectoryField $INSTDIR
    ${NSD_GetState} $CorionDesktopCheckbox $CorionDesktopOption
    ${NSD_GetState} $CorionStartMenuCheckbox $CorionStartMenuOption
    Call CorionCaptureTargetState
    Call CorionSetShortcutPaths
    Call CorionShortcutArguments
    Call CorionRecoverPending
    # Every pre-copy check runs here, while the options can still be changed.
    nsExec::ExecToLog '"$PowerShellExe" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$PLUGINSDIR\install-transaction.ps1" -Action Validate -InstallDirectory "$INSTDIR" -AppId "${APP_ID}" -TransactionDirectory "$CorionTransactionDirectory" -PayloadManifestPath "$PLUGINSDIR\payload-files.json" $CorionDesktopArg $CorionStartMenuArg -LogPath "$CorionLogPath" -ReasonPath "$CorionReasonPath"'
    Pop $0
    ${If} $0 != 0
        Call CorionReadReason
        ${If} $CorionFailureReason == ""
            StrCpy $CorionFailureReason "Choose a dedicated writable app folder and close Corion before updating."
        ${EndIf}
        MessageBox MB_ICONEXCLAMATION "Setup can't use these options yet.$\r$\n$\r$\n$CorionFailureReason$\r$\n$\r$\nChange the folder or shortcut options, then press Install again.$\r$\nLog: $CorionLogPath$\r$\n$\r$\nCtrl+C copies this message." /SD IDOK
        Abort
    ${EndIf}
FunctionEnd

!macro CorionProgress PREFIX
Function ${PREFIX}CorionProgressShow
    SetCtlColors $mui.InstFilesPage "EDE8DB" "171714"
    SetCtlColors $mui.InstFilesPage.Text "AAA998" "171714"
    SetCtlColors $mui.InstFilesPage.Log "EDE8DB" "22231E"
    # Progress follows extraction; the startup timer has already been stopped.
FunctionEnd
!macroend
!insertmacro CorionProgress ""
!insertmacro CorionProgress "un."

Function CorionFinishShow
    ShowWindow $mui.FinishPage.Image ${SW_HIDE}
    !insertmacro CorionHero
    !insertmacro CorionMove $mui.FinishPage $mui.FinishPage.Title 20 77 284 22
    !insertmacro CorionMove $mui.FinishPage $mui.FinishPage.Text 20 103 284 40
    SetCtlColors $mui.FinishPage.Text "AAA998" "171714"
    ${If} ${RebootFlag}
        # MUI keeps launch suppressed and restart-later checked in this branch.
        !insertmacro CorionMove $mui.FinishPage $mui.FinishPage.RebootNow 20 151 284 12
        !insertmacro CorionMove $mui.FinishPage $mui.FinishPage.RebootLater 20 171 284 12
    ${Else}
        !insertmacro CorionLabel 20u 147u 284u 23u "Installed location:$\r$\n$INSTDIR" "AAA998"
        !insertmacro CorionMove $mui.FinishPage $mui.FinishPage.Run 20 176 284 12
    ${EndIf}
FunctionEnd

Function un.CorionConfirmShow
    SetCtlColors $mui.UnConfirmPage "EDE8DB" "171714"
    SetCtlColors $mui.UnConfirmPage.Text "AAA998" "171714"
    SetCtlColors $mui.UnConfirmPage.DirectoryText "AAA998" "171714"
    SetCtlColors $mui.UnConfirmPage.Directory "EDE8DB" "22231E"
FunctionEnd

Function un.CorionFinishShow
    ShowWindow $mui.FinishPage.Image ${SW_HIDE}
    !insertmacro CorionHero
    !insertmacro CorionMove $mui.FinishPage $mui.FinishPage.Title 20 77 284 22
    !insertmacro CorionMove $mui.FinishPage $mui.FinishPage.Text 20 103 284 60
    SetCtlColors $mui.FinishPage.Text "AAA998" "171714"
FunctionEnd

!macro CorionDestroyHero PREFIX
Function ${PREFIX}CorionHeroDestroy
    !if "${PREFIX}" == ""
        ${NSD_KillTimer} CorionStartupTick
    !endif
    ${NSD_ClearIcon} $CorionHeroControl
    ${NSD_FreeIcon} $CorionHeroIcon
    System::Call 'gdi32::DeleteObject(p $CorionWordmarkFont)'
    StrCpy $CorionHeroIcon 0
    StrCpy $CorionWordmarkFont 0
FunctionEnd
!macroend
!insertmacro CorionDestroyHero ""
!insertmacro CorionDestroyHero "un."

!endif
