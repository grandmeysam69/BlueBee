; BlueBee Windows Installer (UTF-8 / Unicode NSIS)
Unicode true

!include "MUI2.nsh"

!define APP_NAME "BlueBee"
!define APP_VERSION "1.0.0"
!define APP_EXE "BlueBee.exe"
!define UNINSTALL_REG_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\BlueBee"
!define STARTUP_REG_KEY "Software\Microsoft\Windows\CurrentVersion\Run"

Name "${APP_NAME} ${APP_VERSION}"
OutFile "BlueBee_Setup.exe"
InstallDir "$LOCALAPPDATA\Programs\BlueBee"
InstallDirRegKey HKCU "${UNINSTALL_REG_KEY}" "InstallLocation"
RequestExecutionLevel user
SetCompressor /SOLID lzma

!define MUI_ABORTWARNING
!define MUI_ICON "..\Source\Resources\app.ico"
!define MUI_UNICON "..\Source\Resources\app.ico"
!define MUI_WELCOMEPAGE_TITLE "Welcome to BlueBee Setup"
!define MUI_WELCOMEPAGE_TEXT "BlueBee makes Bluetooth file transfers effortless — send and receive files between your phone and PC with a clean, modern interface.$\r$\n$\r$\nClick Next to continue."
!define MUI_FINISHPAGE_RUN "$INSTDIR\${APP_EXE}"
!define MUI_FINISHPAGE_RUN_TEXT "Launch BlueBee now"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "English"

Section "BlueBee (Required)" SecMain
    SectionIn RO
    SetOutPath "$INSTDIR"

    ; Close running instance if updating
    nsExec::Exec 'taskkill /F /IM ${APP_EXE}'
    Sleep 300

    File "..\SelfContained\${APP_EXE}"
    WriteUninstaller "$INSTDIR\Uninstall.exe"

    ; Start Menu shortcuts
    CreateDirectory "$SMPROGRAMS\${APP_NAME}"
    CreateShortcut "$SMPROGRAMS\${APP_NAME}\${APP_NAME}.lnk" "$INSTDIR\${APP_EXE}" "" "$INSTDIR\${APP_EXE}" 0
    CreateShortcut "$SMPROGRAMS\${APP_NAME}\Uninstall ${APP_NAME}.lnk" "$INSTDIR\Uninstall.exe" "" "$INSTDIR\Uninstall.exe" 0

    ; Add/Remove Programs registration
    WriteRegStr HKCU "${UNINSTALL_REG_KEY}" "DisplayName" "${APP_NAME}"
    WriteRegStr HKCU "${UNINSTALL_REG_KEY}" "DisplayVersion" "${APP_VERSION}"
    WriteRegStr HKCU "${UNINSTALL_REG_KEY}" "Publisher" "BlueBee"
    WriteRegStr HKCU "${UNINSTALL_REG_KEY}" "InstallLocation" "$INSTDIR"
    WriteRegStr HKCU "${UNINSTALL_REG_KEY}" "DisplayIcon" "$INSTDIR\${APP_EXE}"
    WriteRegStr HKCU "${UNINSTALL_REG_KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
    WriteRegDWORD HKCU "${UNINSTALL_REG_KEY}" "NoModify" 1
    WriteRegDWORD HKCU "${UNINSTALL_REG_KEY}" "NoRepair" 1
    WriteRegDWORD HKCU "${UNINSTALL_REG_KEY}" "EstimatedSize" 70000
SectionEnd

Section "Desktop Shortcut" SecDesktop
    CreateShortcut "$DESKTOP\${APP_NAME}.lnk" "$INSTDIR\${APP_EXE}" "" "$INSTDIR\${APP_EXE}" 0
SectionEnd

Section "Start with Windows" SecStartup
    WriteRegStr HKCU "${STARTUP_REG_KEY}" "${APP_NAME}" '"$INSTDIR\${APP_EXE}"'
SectionEnd

!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
    !insertmacro MUI_DESCRIPTION_TEXT ${SecMain} "Install the standalone BlueBee Bluetooth file transfer application."
    !insertmacro MUI_DESCRIPTION_TEXT ${SecDesktop} "Create a BlueBee shortcut on your Desktop."
    !insertmacro MUI_DESCRIPTION_TEXT ${SecStartup} "Automatically launch BlueBee when you sign in to Windows."
!insertmacro MUI_FUNCTION_DESCRIPTION_END

Section "Uninstall"
    nsExec::Exec 'taskkill /F /IM ${APP_EXE}'
    Sleep 300

    Delete "$INSTDIR\${APP_EXE}"
    Delete "$INSTDIR\Uninstall.exe"
    RMDir "$INSTDIR"

    Delete "$DESKTOP\${APP_NAME}.lnk"
    Delete "$SMPROGRAMS\${APP_NAME}\${APP_NAME}.lnk"
    Delete "$SMPROGRAMS\${APP_NAME}\Uninstall ${APP_NAME}.lnk"
    RMDir "$SMPROGRAMS\${APP_NAME}"

    DeleteRegValue HKCU "${STARTUP_REG_KEY}" "${APP_NAME}"
    DeleteRegKey HKCU "${UNINSTALL_REG_KEY}"
SectionEnd
