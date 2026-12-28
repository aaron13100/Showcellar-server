; SlopTank modification notice: adapted for Showcellar on 2026-12-28.
; Based on jellyfin-server-windows/nsis/jellyfin.nsi at 6952a548230f0b9d4f75ee2335419a794817bba6.
; https://github.com/jellyfin/jellyfin-server-windows
; Copyright (c) 2019 Froghut. MIT license, included with the payload notices.

Unicode True
ManifestDPIAware true
ShowInstDetails show
ShowUninstDetails show
RequestExecutionLevel admin
CRCCheck force

!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "FileFunc.nsh"
!include "nsDialogs.nsh"
!include "x64.nsh"
!addplugindir /x86-unicode "${PLUGIN_DIR}"

!define PRODUCT "Showcellar Server"
!define SERVICE "ShowcellarServer"
!define SERVICE_KEY "SYSTEM\CurrentControlSet\Services\${SERVICE}"
!define PRODUCT_KEY "Software\Showcellar\Server"
!define UNINSTALL_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\${SERVICE}"
!define FIREWALL '"$WINDIR\Sysnative\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -NonInteractive -Command'

Name "${PRODUCT} ${VERSION}"
OutFile "${OUTPUT}"
BrandingText "Showcellar"
; An empty initial value lets .onInit recognize an NSIS folder override.
InstallDir ""

Var DataFolder
Var InstallMode
Var IsUpgrade
Var ServiceStart
Var ServiceWasRunning
Var ServiceRadio

!define MUI_ICON "${ICON}"
!define MUI_UNICON "${ICON}"
!define MUI_ABORTWARNING
!define MUI_WELCOMEPAGE_TEXT "Set up Showcellar to organize and watch your media."
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_LICENSE "${PAYLOAD}/LICENSE"
Page custom ChooseMode SaveMode
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"

!macro Fail message
    DetailPrint "${message}"
    MessageBox MB_OK|MB_ICONSTOP "${message}" /SD IDOK
    SetErrorLevel 1
    Abort
!macroend

!macro CheckErrors message
    ${If} ${Errors}
        !insertmacro Fail "${message}"
    ${EndIf}
!macroend

!macro Run command
    nsExec::ExecToLog `${command}`
    Pop $0
!macroend

!macro RunChecked command description
    !insertmacro Run `${command}`
    ${If} $0 != 0
        !insertmacro Fail "${description} (exit $0). See the setup details for more information."
    ${EndIf}
!macroend

!macro InitializePaths
    ${IfNot} ${RunningX64}
        !insertmacro Fail "This installer requires 64-bit Windows."
    ${EndIf}
    System::Call 'kernel32::CreateMutexW(p 0, i 0, w "Global\ShowcellarServerInstaller") p .r1 ?e'
    Pop $0
    ${If} $1 == 0
    ${OrIf} $0 == 183
        !insertmacro Fail "Close any other Showcellar installer or uninstaller and try again."
    ${EndIf}
    SetRegView 32
    SetShellVarContext all
    ${If} $PROGRAMFILES64 == ""
    ${OrIf} $APPDATA == ""
        !insertmacro Fail "Windows could not locate Program Files or ProgramData."
    ${EndIf}
    StrCpy $INSTDIR "$PROGRAMFILES64\Showcellar\Server"
    ; In the all-users shell context NSIS resolves APPDATA to Common AppData.
    StrCpy $DataFolder "$APPDATA\Showcellar\Server"
!macroend

Function .onInit
    ; NSIS removes /D= from $CMDLINE. Read the original command line to also reject empty /D=.
    System::Call 'kernel32::GetCommandLineW() w .r0'
    ${GetOptionsS} $0 "/D=" $1
    ${IfNot} ${Errors}
    ${OrIf} $INSTDIR != ""
        !insertmacro Fail "Showcellar uses a fixed install folder in Program Files. Remove /D= and try again."
    ${EndIf}
    !insertmacro InitializePaths

    ReadRegStr $InstallMode HKLM "${PRODUCT_KEY}" "Mode"
    ${If} $InstallMode == ""
        StrCpy $InstallMode "Basic"
    ${ElseIf} $InstallMode == "Basic"
    ${OrIf} $InstallMode == "Service"
        StrCpy $IsUpgrade "1"
    ${Else}
        !insertmacro Fail "The installed Showcellar mode is invalid."
    ${EndIf}

    ${GetParameters} $1
    ${GetOptions} $1 "/MODE=" $0
    ${IfNot} ${Errors}
        ${If} $0 == "Basic"
            StrCpy $0 "Basic"
        ${ElseIf} $0 == "Service"
            StrCpy $0 "Service"
        ${Else}
            !insertmacro Fail "Use /MODE=Basic or /MODE=Service."
        ${EndIf}
        ${If} $IsUpgrade == "1"
        ${AndIf} $0 != $InstallMode
            !insertmacro Fail "This installation uses $InstallMode mode. Upgrade it using the same mode."
        ${EndIf}
        StrCpy $InstallMode $0
    ${EndIf}

    ${If} $IsUpgrade == "1"
        MessageBox MB_OKCANCEL|MB_ICONINFORMATION \
            "Upgrade Showcellar in $InstallMode mode? Your library and settings will be kept." /SD IDOK IDOK +2
        Abort
    ${EndIf}
FunctionEnd

Function ChooseMode
    ${If} $IsUpgrade == "1"
        Abort
    ${EndIf}
    !insertmacro MUI_HEADER_TEXT "Choose how Showcellar runs" "Both choices use the same library and settings."
    nsDialogs::Create 1018
    Pop $0
    ${If} $0 == error
        !insertmacro Fail "Could not open the setup options."
    ${EndIf}
    ${NSD_CreateRadioButton} 0 2u 100% 14u "&Basic (recommended)"
    Pop $1
    ${NSD_CreateLabel} 12u 19u 91% 25u "Showcellar starts when you sign in to Windows."
    Pop $0
    ${NSD_CreateRadioButton} 0 52u 100% 14u "&Service"
    Pop $ServiceRadio
    ${NSD_CreateLabel} 12u 69u 91% 25u "Showcellar can run while nobody is signed in to Windows."
    Pop $0
    ${If} $InstallMode == "Service"
        ${NSD_Check} $ServiceRadio
    ${Else}
        ${NSD_Check} $1
    ${EndIf}
    nsDialogs::Show
FunctionEnd

Function SaveMode
    ${NSD_GetState} $ServiceRadio $0
    StrCpy $InstallMode "Basic"
    ${If} $0 == ${BST_CHECKED}
        StrCpy $InstallMode "Service"
    ${EndIf}
FunctionEnd

; Stage the installation helper before trusting the old program directory.
!macro StageHelper
    InitPluginsDir
    ClearErrors
    SetOutPath "$PLUGINSDIR"
    File "${PAYLOAD}/ShowcellarTray.exe"
    !insertmacro CheckErrors "Could not extract the Showcellar setup helper."
    !insertmacro RunChecked '"$PLUGINSDIR\ShowcellarTray.exe" --check-paths' "Could not verify the Showcellar folders and service"
!macroend

!macro StopInstalled
    !insertmacro Run '"$PLUGINSDIR\ShowcellarTray.exe" --stop-installed'
    ${If} $0 != 0
    ${AndIf} $0 != 10
        !insertmacro Fail "Could not stop Showcellar safely (exit $0). See the setup details for more information."
    ${EndIf}
!macroend

Function SaveServiceStart
    StrCpy $ServiceStart ""
    ClearErrors
    ReadRegDWORD $0 HKLM "${SERVICE_KEY}" "Start"
    ${If} ${Errors}
        Return
    ${EndIf}
    ${Switch} $0
        ${Case} 2
            StrCpy $ServiceStart "auto"
            ReadRegDWORD $0 HKLM "${SERVICE_KEY}" "DelayedAutostart"
            ${If} $0 == 1
                StrCpy $ServiceStart "delayed-auto"
            ${EndIf}
            ${Break}
        ${Case} 3
            StrCpy $ServiceStart "demand"
            ${Break}
        ${Case} 4
            StrCpy $ServiceStart "disabled"
            ${Break}
        ${Default}
            !insertmacro Fail "Showcellar has an unsupported service startup setting."
    ${EndSwitch}
FunctionEnd

!macro RemoveService
    ; Deletion can be deferred by Windows if a program still has a service handle open.
    ReadRegStr $0 HKLM "${SERVICE_KEY}" "ImagePath"
    ${If} $0 != ""
        !insertmacro RunChecked '"$SYSDIR\sc.exe" delete ${SERVICE}' "Could not remove the Showcellar service"
        ReadRegStr $0 HKLM "${SERVICE_KEY}" "ImagePath"
        ${If} $0 != ""
            !insertmacro Fail "Windows is still removing the Showcellar service. Close the Services window, if open, and run setup again."
        ${EndIf}
    ${EndIf}
!macroend

Function InstallService
    !insertmacro RunChecked '"$INSTDIR\nssm.exe" install ${SERVICE} "$INSTDIR\jellyfin.exe"' "Could not create the Showcellar service"
    !insertmacro RunChecked '"$INSTDIR\nssm.exe" set ${SERVICE} AppParameters --service --datadir \"$DataFolder\" --configdir \"$DataFolder\config\" --cachedir \"$DataFolder\cache\" --logdir \"$DataFolder\log\" --webdir \"$INSTDIR\jellyfin-web\" --ffmpeg \"$INSTDIR\ffmpeg\ffmpeg.exe\"' "Could not configure the Showcellar server command"
    !insertmacro RunChecked '"$INSTDIR\nssm.exe" set ${SERVICE} AppExit Default Exit' "Could not configure service shutdown"
    ; Give Ctrl+C time to finish and disallow TerminateProcess as a fallback.
    !insertmacro RunChecked '"$INSTDIR\nssm.exe" set ${SERVICE} AppStopMethodConsole 30000' "Could not configure the service shutdown wait"
    !insertmacro RunChecked '"$INSTDIR\nssm.exe" set ${SERVICE} AppStopMethodSkip 8' "Could not configure graceful service shutdown"
    StrCpy $1 $ServiceStart
    ${If} $1 == ""
        StrCpy $1 "demand"
    ${ElseIf} $1 == "disabled"
    ${AndIf} $ServiceWasRunning == 10
        ; SCM permits a running service to be disabled, but will not start it disabled.
        StrCpy $1 "demand"
    ${EndIf}
    !insertmacro RunChecked '"$SYSDIR\sc.exe" config ${SERVICE} start= $1 obj= "NT AUTHORITY\NetworkService" password= "" displayname= "${PRODUCT}"' "Could not configure the Showcellar service account and startup"
FunctionEnd

!macro RemoveFirewall
    !insertmacro RunChecked `${FIREWALL} "$$ErrorActionPreference = 'Stop'; Get-NetFirewallRule | Where-Object Name -eq '${SERVICE}' | Remove-NetFirewallRule"` "Could not remove the Showcellar Firewall rule"
!macroend

Function RegisterInstallation
    ClearErrors
    WriteUninstaller "$INSTDIR\Uninstall.exe"
    WriteRegStr HKLM "${PRODUCT_KEY}" "InstallFolder" "$INSTDIR"
    WriteRegStr HKLM "${PRODUCT_KEY}" "DataFolder" "$DataFolder"
    WriteRegStr HKLM "${PRODUCT_KEY}" "Mode" "$InstallMode"
    WriteRegStr HKLM "${UNINSTALL_KEY}" "DisplayName" "${PRODUCT}"
    WriteRegStr HKLM "${UNINSTALL_KEY}" "DisplayVersion" "${VERSION}"
    WriteRegStr HKLM "${UNINSTALL_KEY}" "DisplayIcon" '"$INSTDIR\ShowcellarTray.exe",0'
    WriteRegStr HKLM "${UNINSTALL_KEY}" "InstallLocation" "$INSTDIR"
    WriteRegStr HKLM "${UNINSTALL_KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
    WriteRegStr HKLM "${UNINSTALL_KEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
    WriteRegDWORD HKLM "${UNINSTALL_KEY}" "NoModify" 1
    WriteRegDWORD HKLM "${UNINSTALL_KEY}" "NoRepair" 1
    !insertmacro CheckErrors "Could not register Showcellar in Installed apps."

    StrCpy $1 ""
    ${If} $InstallMode == "Service"
        StrCpy $1 "--service"
    ${EndIf}
    ClearErrors
    CreateShortcut "$SMPROGRAMS\Showcellar.lnk" "$INSTDIR\ShowcellarTray.exe" "$1" "$INSTDIR\Showcellar.ico" 0
    !insertmacro CheckErrors "Could not create the Showcellar Start menu shortcut."
FunctionEnd

Section "Showcellar Server"
    SectionIn RO
    !insertmacro StageHelper
    Call SaveServiceStart
    !insertmacro StopInstalled
    StrCpy $ServiceWasRunning $0
    ${If} $IsUpgrade != "1"
    ${OrIf} $InstallMode == "Service"
        !insertmacro Run '"$PLUGINSDIR\ShowcellarTray.exe" --prepare-data $InstallMode'
        ${If} $0 == 11
            !insertmacro Fail "Sign in to Windows with the account that will run Showcellar, then run setup again."
        ${ElseIf} $0 != 0
            !insertmacro Fail "Could not prepare the Showcellar data folder (exit $0). See the setup details for more information."
        ${EndIf}
    ${EndIf}

    !insertmacro RemoveService
    ${If} ${FileExists} "$INSTDIR\*.*"
        ClearErrors
        RMDir /r "$INSTDIR"
        !insertmacro CheckErrors "Could not remove the old Showcellar files. Close any programs using that folder and run setup again."
    ${EndIf}
    ClearErrors
    SetOutPath "$INSTDIR"
    File /r "${PAYLOAD}/*"
    File "/oname=Showcellar.ico" "${ICON}"
    !insertmacro CheckErrors "Could not copy the Showcellar program files."

    ${If} $InstallMode == "Service"
        Call InstallService
    ${EndIf}

    ; A fixed internal name makes replacing/removing this rule safe and idempotent.
    !insertmacro RemoveFirewall
    System::Call 'kernel32::SetEnvironmentVariableW(w "SHOWCELLAR_INSTALL_FOLDER", w "$INSTDIR") i .r0'
    ${If} $0 == 0
        !insertmacro Fail "Could not pass the Showcellar path to Windows Firewall."
    ${EndIf}
    !insertmacro RunChecked `${FIREWALL} "$$ErrorActionPreference = 'Stop'; New-NetFirewallRule -Name '${SERVICE}' -DisplayName '${PRODUCT}' -Direction Inbound -Action Allow -Profile Domain,Private -Protocol TCP -Program (Join-Path $$env:SHOWCELLAR_INSTALL_FOLDER 'jellyfin.exe') | Out-Null"` "Could not allow Showcellar through Windows Firewall"
    Call RegisterInstallation

    ${If} $ServiceWasRunning == 10
    ${AndIf} $InstallMode == "Service"
        !insertmacro RunChecked '"$INSTDIR\nssm.exe" start ${SERVICE}' "Could not restart the Showcellar service"
        ${If} $ServiceStart == "disabled"
            !insertmacro RunChecked '"$SYSDIR\sc.exe" config ${SERVICE} start= disabled' "Could not restore the disabled service startup setting"
        ${EndIf}
    ${EndIf}
SectionEnd

Function .onInstSuccess
    ${If} $InstallMode == "Basic"
        StrCpy $1 ""
        ${If} $IsUpgrade != "1"
            StrCpy $1 "--enable-startup"
        ${EndIf}
        ShellExecAsUser::ShellExecAsUser "open" "$INSTDIR\ShowcellarTray.exe" "$1" SW_SHOWNORMAL
    ${ElseIf} $IsUpgrade != "1"
        ExecShell "open" "$INSTDIR\ShowcellarTray.exe" "--service"
    ${EndIf}
FunctionEnd

Function un.onInit
    !insertmacro InitializePaths
FunctionEnd

Section "Uninstall"
    !insertmacro StageHelper
    !insertmacro StopInstalled
    !insertmacro RemoveService
    !insertmacro RunChecked '"$PLUGINSDIR\ShowcellarTray.exe" --remove-startup' "Could not remove the Showcellar startup entry"
    !insertmacro RemoveFirewall

    MessageBox MB_YESNO|MB_DEFBUTTON2|MB_ICONEXCLAMATION \
        "Delete the Showcellar data folder, including its settings, accounts and library database?$\r$\n$\r$\n$DataFolder$\r$\n$\r$\nChoose No to keep this data for a future installation." \
        /SD IDNO IDNO KeepData
    !insertmacro Run '"$PLUGINSDIR\ShowcellarTray.exe" --check-delete-data'
    ${If} $0 == 0
        ClearErrors
        RMDir /r "$DataFolder"
        !insertmacro CheckErrors "Could not remove the Showcellar data folder."
    ${Else}
        MessageBox MB_OK|MB_ICONINFORMATION "Setup could not verify that all files in the data folder can be safely removed. The data folder will be kept." /SD IDOK
    ${EndIf}

    KeepData:
    ClearErrors
    Delete "$SMPROGRAMS\Showcellar.lnk"
    RMDir /r "$INSTDIR"
    !insertmacro CheckErrors "Could not remove the Showcellar program files. Close any programs using that folder and try again."
    DeleteRegKey HKLM "${UNINSTALL_KEY}"
    DeleteRegKey HKLM "${PRODUCT_KEY}"
SectionEnd
