Unicode true
!include "MUI2.nsh"
!include "nsDialogs.nsh"
!include "LogicLib.nsh"
!include "x64.nsh"
!include "FileFunc.nsh"
Name "RDS Shadow"
OutFile "..\dist\RdsShadow-1.2.1-setup.exe"
InstallDir "$PROGRAMFILES64\RdsShadow"
RequestExecutionLevel admin
SetCompressor /SOLID lzma
ShowInstDetails show
ShowUninstDetails show
Var Portable
Var PortableCheck
Var Dialog
Var Updating
Var RestartApp
!define MUI_ICON "..\assets\RdsShadow.ico"
!define MUI_UNICON "..\assets\RdsShadow.ico"
!insertmacro MUI_PAGE_WELCOME
Page custom ModePage ModeLeave
!define MUI_PAGE_CUSTOMFUNCTION_PRE DirectoryPre
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "Russian"

Function .onInit
  ${IfNot} ${RunningX64}
    MessageBox MB_ICONSTOP "Требуется 64-разрядная Windows." /SD IDOK
    SetErrorLevel 1
    Abort
  ${EndIf}
  SetRegView 64
  ReadRegDWORD $0 HKLM "SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full" "Release"
  ${If} $0 < 461808
    MessageBox MB_ICONSTOP "Установите .NET Framework 4.7.2 или новее." /SD IDOK
    SetErrorLevel 1
    Abort
  ${EndIf}
  StrCpy $Portable 0
  ${GetParameters} $R0
  StrCpy $RestartApp 0
  StrCpy $Updating 0
  ClearErrors
  ${GetOptions} $R0 "/UPDATE" $R1
  ${IfNot} ${Errors}
    StrCpy $Updating 1
    ClearErrors
    ${GetOptions} $R0 "/RESTART" $R1
    ${IfNot} ${Errors}
      StrCpy $RestartApp 1
    ${EndIf}
    ClearErrors
    ${GetOptions} $R0 "/WAITPID=" $R1
    ${IfNot} ${Errors}
      System::Call 'kernel32::OpenProcess(i 0x100000, i 0, i R1) p.r2'
      ${If} $2 P<> 0
        System::Call 'kernel32::WaitForSingleObject(p r2, i 30000) i.r3'
        System::Call 'kernel32::CloseHandle(p r2)'
        ${If} $3 != 0
          MessageBox MB_ICONSTOP "Программа ещё работает. Закройте её и повторите обновление." /SD IDOK
          SetErrorLevel 1
          Abort
        ${EndIf}
      ${EndIf}
    ${EndIf}
  ${EndIf}
  ClearErrors
  ${GetOptions} $R0 "/PORTABLE" $R1
  ${IfNot} ${Errors}
    StrCpy $Portable 1
    ${If} $Updating == 0
      StrCpy $INSTDIR "$EXEDIR\RdsShadow-portable"
    ${EndIf}
  ${EndIf}
FunctionEnd
Function .onInstSuccess
  ${If} $RestartApp == 1
    Exec '"$INSTDIR\RdsShadow.exe"'
  ${EndIf}
FunctionEnd
Function ModePage
  ${If} $Updating == 1
    Abort
  ${EndIf}
  !insertmacro MUI_HEADER_TEXT "Режим установки" "Помощник системного администратора для поддержки пользователей терминального сервера"
  nsDialogs::Create 1018
  Pop $Dialog
  ${NSD_CreateLabel} 0 0 100% 48u "Обычная установка: программа в Program Files, общая база имён и настроек для администраторов этого сервера в ProgramData."
  Pop $0
  ${NSD_CreateCheckbox} 0 60u 100% 18u "Портативная версия (настройки рядом с программой)"
  Pop $PortableCheck
  ${NSD_SetState} $PortableCheck $Portable
  ${NSD_CreateLabel} 0 90u 100% 42u "Установка не включает теневой доступ. Режим сервера можно изменить отдельно в настройках программы. Перед обновлением закройте RDS Shadow во всех сеансах."
  Pop $0
  nsDialogs::Show
FunctionEnd
Function ModeLeave
  ${NSD_GetState} $PortableCheck $Portable
  ${If} $Portable == ${BST_CHECKED}
    StrCpy $INSTDIR "$EXEDIR\RdsShadow-portable"
  ${Else}
    StrCpy $INSTDIR "$PROGRAMFILES64\RdsShadow"
  ${EndIf}
FunctionEnd
Function DirectoryPre
  ${If} $Updating == 1
    Abort
  ${EndIf}
  ${If} $Portable != ${BST_CHECKED}
    Abort
  ${EndIf}
FunctionEnd
Section "RDS Shadow"
  SetShellVarContext all
  ; Never change the storage mode of an existing installation silently.
  ${If} $Portable == ${BST_CHECKED}
    IfFileExists "$INSTDIR\installed.mode" WrongMode 0
  ${Else}
    IfFileExists "$INSTDIR\portable.mode" WrongMode 0
  ${EndIf}
  IfFileExists "$INSTDIR\RdsShadow.exe" 0 NewFolder
  IfFileExists "$INSTDIR\installed.mode" KnownApp 0
  IfFileExists "$INSTDIR\portable.mode" KnownApp NotEmpty
KnownApp:
  ; An installed executable is locked by Windows while running; refuse an update.
  ClearErrors
  FileOpen $0 "$INSTDIR\RdsShadow.exe" a
  IfErrors InUse 0
  FileClose $0
  Goto Ready
NewFolder:
  ; Require a fresh target or a known RDS Shadow installation.
  IfFileExists "$INSTDIR\*.*" NotEmpty 0
Ready:
  CreateDirectory "$INSTDIR"
  nsExec::ExecToStack '"$SYSDIR\icacls.exe" "$INSTDIR" /inheritance:r /grant:r "*S-1-5-32-544:(OI)(CI)F" "*S-1-5-18:(OI)(CI)F" "*S-1-5-32-545:(OI)(CI)RX"'
  Pop $0
  Pop $1
  ${If} $0 != 0
    MessageBox MB_ICONSTOP "Не удалось защитить каталог программы. Установка остановлена." /SD IDOK
    SetErrorLevel 1
    Abort
  ${EndIf}
  SetOutPath "$INSTDIR"
  SetOverwrite on
  ClearErrors
  File "..\src\bin\Release\net472\RdsShadow.exe"
  File "..\src\bin\Release\net472\RdsShadow.exe.config"
  File "..\assets\RdsShadow.ico"
  File "..\README.md"
  File "..\LICENSE"
  File "..\SECURITY.md"
  File "..\CHANGELOG.md"
  IfErrors InstallFailed 0
  ${If} $Portable == ${BST_CHECKED}
    FileOpen $0 "$INSTDIR\portable.mode" w
    FileWrite $0 "RDS Shadow portable"
    FileClose $0
  ${Else}
    FileOpen $0 "$INSTDIR\installed.mode" w
    FileWrite $0 "RDS Shadow installed"
    FileClose $0
    nsExec::ExecToStack '"$INSTDIR\RdsShadow.exe" --prepare-storage'
    Pop $0
    Pop $1
    ${If} $0 != 0
      MessageBox MB_ICONSTOP "Не удалось подготовить общую базу. Установка не завершена." /SD IDOK
      SetErrorLevel 1
    Abort
    ${EndIf}
    WriteUninstaller "$INSTDIR\Uninstall.exe"
    CreateDirectory "$SMPROGRAMS\RDS Shadow"
    CreateShortcut "$SMPROGRAMS\RDS Shadow\RDS Shadow.lnk" "$INSTDIR\RdsShadow.exe" "" "$INSTDIR\RdsShadow.ico" 0
    WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\RdsShadow" "DisplayName" "RDS Shadow"
    WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\RdsShadow" "DisplayVersion" "1.2.1"
    WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\RdsShadow" "UninstallString" '$\"$INSTDIR\Uninstall.exe$\"'
    WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\RdsShadow" "InstallLocation" "$INSTDIR"
    WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\RdsShadow" "DisplayIcon" "$INSTDIR\RdsShadow.ico,0"
    WriteRegDWORD HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\RdsShadow" "NoModify" 1
    WriteRegDWORD HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\RdsShadow" "NoRepair" 1
  ${EndIf}
  Goto Done
WrongMode:
  MessageBox MB_ICONSTOP "В этой папке другой режим установки. Выберите отдельную папку." /SD IDOK
  SetErrorLevel 1
  Abort
NotEmpty:
  MessageBox MB_ICONSTOP "Выберите новую пустую папку для программы." /SD IDOK
  SetErrorLevel 1
  Abort
InUse:
  MessageBox MB_ICONSTOP "Закройте RDS Shadow во всех сеансах и повторите установку." /SD IDOK
  SetErrorLevel 1
  Abort
InstallFailed:
  MessageBox MB_ICONSTOP "Не удалось записать файлы. Закройте программу во всех сеансах и повторите установку." /SD IDOK
  SetErrorLevel 1
  Abort
Done:
  System::Call 'shell32::SHChangeNotify(i 0x08000000, i 0, p 0, p 0)'
SectionEnd
Section "Uninstall"
  SetShellVarContext all
  SetRegView 64
  ClearErrors
  Delete "$INSTDIR\RdsShadow.exe"
  IfErrors UninstallBusy 0
  Delete "$INSTDIR\RdsShadow.exe.config"
  Delete "$INSTDIR\RdsShadow.ico"
  Delete "$INSTDIR\installed.mode"
  Delete "$INSTDIR\README.md"
  Delete "$INSTDIR\LICENSE"
  Delete "$INSTDIR\SECURITY.md"
  Delete "$INSTDIR\CHANGELOG.md"
  Delete "$INSTDIR\Uninstall.exe"
  Delete "$SMPROGRAMS\RDS Shadow\RDS Shadow.lnk"
  RMDir "$SMPROGRAMS\RDS Shadow"
  DeleteRegKey HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\RdsShadow"
  RMDir "$INSTDIR"
  MessageBox MB_OK "Программа удалена. Общая база в ProgramData\RdsShadow и параметры теневого доступа сохранены." /SD IDOK
  Goto UninstallDone
UninstallBusy:
  MessageBox MB_ICONSTOP "Закройте RDS Shadow во всех сеансах и повторите удаление." /SD IDOK
  SetErrorLevel 1
  Abort
UninstallDone:
SectionEnd
