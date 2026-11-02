Unicode true
!include "MUI2.nsh"
!include "LogicLib.nsh"
Name "旅行规划"
OutFile "${OUTPUT_FILE}"
InstallDir "$LOCALAPPDATA\Programs\TripPlanner"
InstallDirRegKey HKCU "Software\TripPlanner" "InstallDir"
RequestExecutionLevel user
SetCompressor zlib
SetDateSave on
ShowInstDetails show
ShowUninstDetails show
BrandingText "旅行规划 1.0.0"
VIProductVersion "1.0.0.0"
VIAddVersionKey /LANG=2052 "ProductName" "旅行规划"
VIAddVersionKey /LANG=2052 "FileDescription" "旅行规划安装程序"
VIAddVersionKey /LANG=2052 "FileVersion" "1.0.0"
VIAddVersionKey /LANG=2052 "LegalCopyright" "Trip Planner"
!define MUI_ICON "icon.ico"
!define MUI_UNICON "icon.ico"
!define MUI_ABORTWARNING
!define MUI_WELCOMEPAGE_TEXT "本程序安装旅行规划 1.0.0。新版仅支持新格式 .trip 项目。$\r$\n$\r$\n项目存储在用户目录，卸载不会删除旅行项目。"
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\TripPlanner.exe"
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "SimpChinese"
Section "旅行规划" Main
  SetShellVarContext current
  SetOutPath "$INSTDIR"
  File /r "${APP_DIR}\*"
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  CreateDirectory "$SMPROGRAMS\旅行规划"
  CreateShortCut "$SMPROGRAMS\旅行规划\旅行规划.lnk" "$INSTDIR\TripPlanner.exe"
  CreateShortCut "$SMPROGRAMS\旅行规划\卸载旅行规划.lnk" "$INSTDIR\Uninstall.exe"
  CreateShortCut "$DESKTOP\旅行规划.lnk" "$INSTDIR\TripPlanner.exe"
  ReadRegStr $0 HKCU "Software\Classes\.trip" ""
  ${If} $0 != "TripPlanner.Project"
    WriteRegStr HKCU "Software\TripPlanner" "PreviousTripAssociation" "$0"
  ${EndIf}
  WriteRegStr HKCU "Software\TripPlanner" "InstallDir" "$INSTDIR"
  WriteRegStr HKCU "Software\Classes\.trip" "" "TripPlanner.Project"
  WriteRegStr HKCU "Software\Classes\TripPlanner.Project" "" "旅行规划项目"
  WriteRegStr HKCU "Software\Classes\TripPlanner.Project\DefaultIcon" "" '"$INSTDIR\resources\project.ico",0'
  WriteRegStr HKCU "Software\Classes\TripPlanner.Project\shell\open\command" "" '"$INSTDIR\TripPlanner.exe" "%1"'
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\TripPlanner" "DisplayName" "旅行规划"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\TripPlanner" "DisplayVersion" "1.0.0"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\TripPlanner" "Publisher" "Trip Planner"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\TripPlanner" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\TripPlanner" "DisplayIcon" "$INSTDIR\TripPlanner.exe"
  WriteRegStr HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\TripPlanner" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\TripPlanner" "NoModify" 1
  WriteRegDWORD HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\TripPlanner" "NoRepair" 1
  System::Call 'shell32::SHChangeNotify(i 0x08000000, i 0, p 0, p 0)'
SectionEnd
Section "Uninstall"
  SetShellVarContext current
  ReadRegStr $0 HKCU "Software\Classes\.trip" ""
  ${If} $0 == "TripPlanner.Project"
    ReadRegStr $1 HKCU "Software\TripPlanner" "PreviousTripAssociation"
    ${If} $1 != ""
      WriteRegStr HKCU "Software\Classes\.trip" "" "$1"
    ${Else}
      DeleteRegValue HKCU "Software\Classes\.trip" ""
    ${EndIf}
  ${EndIf}
  DeleteRegKey HKCU "Software\Classes\TripPlanner.Project"
  DeleteRegKey HKCU "Software\Microsoft\Windows\CurrentVersion\Uninstall\TripPlanner"
  DeleteRegKey HKCU "Software\TripPlanner"
  Delete "$DESKTOP\旅行规划.lnk"
  Delete "$SMPROGRAMS\旅行规划\旅行规划.lnk"
  Delete "$SMPROGRAMS\旅行规划\卸载旅行规划.lnk"
  RMDir "$SMPROGRAMS\旅行规划"
  !include "${UNINSTALL_FILES}"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
  System::Call 'shell32::SHChangeNotify(i 0x08000000, i 0, p 0, p 0)'
SectionEnd
