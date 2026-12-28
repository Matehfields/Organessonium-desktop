!include nsDialogs.nsh
!include LogicLib.nsh

!ifndef BUILD_UNINSTALLER
Var desktopCheckbox
Var startMenuCheckbox
Var desktopChoice
Var startMenuChoice

!macro customInit
  ${IfNot} ${AtLeastWin10}
    MessageBox MB_OK|MB_ICONSTOP "O Organessônium requer Windows 10 ou posterior." /SD IDOK
    SetErrorLevel 1
    Quit
  ${EndIf}
!macroend

!macro customPageAfterChangeDir
  Page custom ShortcutOptions ShortcutOptionsLeave
  !define MUI_FINISHPAGE_RUN_NOTCHECKED

Function ShortcutOptions
  ${If} ${isUpdated}
    Abort
  ${EndIf}
  ${If} $desktopChoice == ""
    StrCpy $desktopChoice ${BST_CHECKED}
    StrCpy $startMenuChoice ${BST_CHECKED}
    ReadRegStr $0 SHELL_CONTEXT "${INSTALL_REGISTRY_KEY}" InstallLocation
    ${If} $0 != ""
      !insertmacro setLinkVars
      ${IfNot} ${FileExists} "$oldDesktopLink"
        StrCpy $desktopChoice ${BST_UNCHECKED}
      ${EndIf}
      ${IfNot} ${FileExists} "$oldStartMenuLink"
        StrCpy $startMenuChoice ${BST_UNCHECKED}
      ${EndIf}
    ${EndIf}
  ${EndIf}

  !insertmacro MUI_HEADER_TEXT "Atalhos" "Escolha onde criar atalhos para o Organessônium."
  nsDialogs::Create 1018
  Pop $0
  ${If} $0 == error
    Abort
  ${EndIf}
  ${NSD_CreateCheckbox} 0 8u 100% 14u "Criar atalho na área de trabalho"
  Pop $desktopCheckbox
  ${NSD_SetState} $desktopCheckbox $desktopChoice
  ${NSD_CreateCheckbox} 0 30u 100% 14u "Criar atalho no menu Iniciar"
  Pop $startMenuCheckbox
  ${NSD_SetState} $startMenuCheckbox $startMenuChoice
  nsDialogs::Show
FunctionEnd

Function ShortcutOptionsLeave
  ${NSD_GetState} $desktopCheckbox $desktopChoice
  ${NSD_GetState} $startMenuCheckbox $startMenuChoice
FunctionEnd
!macroend

!macro customInstall
  ${If} $desktopChoice != ""
  ${OrIf} $keepShortcuts != "true"
    ${If} $desktopChoice != ${BST_UNCHECKED}
    ${AndIfNot} ${isNoDesktopShortcut}
      CreateShortCut "$newDesktopLink" "$appExe"
      WinShell::SetLnkAUMI "$newDesktopLink" "${APP_ID}"
    ${ElseIf} $keepShortcuts == "true"
      Delete "$oldDesktopLink"
    ${EndIf}
    ${If} $startMenuChoice != ${BST_UNCHECKED}
      CreateShortCut "$newStartMenuLink" "$appExe"
      WinShell::SetLnkAUMI "$newStartMenuLink" "${APP_ID}"
    ${ElseIf} $keepShortcuts == "true"
      Delete "$oldStartMenuLink"
    ${EndIf}
  ${EndIf}
  StrCpy $launchLink "$appExe"
!macroend
!else
  # Use the standard cleanup for the optional shortcuts created above.
  !undef DO_NOT_CREATE_DESKTOP_SHORTCUT
  !undef DO_NOT_CREATE_START_MENU_SHORTCUT
!endif
