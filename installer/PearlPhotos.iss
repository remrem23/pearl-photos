; Pearl Photos installer (T111). Inno Setup 7 (https://jrsoftware.org/), 64-bit installer, built by
; scripts\package-installer.ps1 from the same package folder as the zip (scripts\package-release.ps1).
; - For the current user, no administrator rights: %LOCALAPPDATA%\Programs\Pearl Photos.
; - Russian or English, by the language of Windows.
; - The uninstall removes only what Setup installed: nothing in {app} is deleted on uninstall by name. Pearl's settings are never in the
;   program folder; a library may be (T117, after Pearl's warning) and survives an update and an uninstall.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\artifacts\PearlPhotos-" + AppVersion + "-win-x64"
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts"
#endif

#define AppExe "{app}\Desktop\PearlPhotos.Desktop.exe"
; T116: the TestNoRegister build is a program of its own (its own id, name and Start menu entry), so checking it on a
; computer where the real Pearl is installed never takes over that copy's uninstall entry or shortcuts.
#ifdef TestNoRegister
  #define AppTitle "Pearl Photos (test)"
#else
  #define AppTitle "Pearl Photos"
#endif

[Setup]
#ifdef TestNoRegister
AppId={{6E1B7C55-0F3A-4E8B-9C2D-5A7F31B4D0E9}
#else
AppId={{32D08A01-57C6-4995-A8D3-69B16180AE07}
#endif
AppName={#AppTitle}
AppVersion={#AppVersion}
AppVerName=Pearl Photos {#AppVersion}
AppPublisher=Pearl Photos
VersionInfoVersion=0.9.0.0
VersionInfoTextVersion={#AppVersion}
SetupArchitecture=x64
PrivilegesRequired=lowest
DefaultDirName={autopf}\Pearl Photos
DefaultGroupName={#AppTitle}
DisableProgramGroupPage=yes
; T117: the folder page always shows; the library goes on the same drive by default (its words below).
DisableDirPage=no
UsePreviousAppDir=yes
LanguageDetectionMethod=uilanguage
ShowLanguageDialog=no
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
OutputDir={#OutputDir}
OutputBaseFilename=PearlPhotos-{#AppVersion}-setup
UninstallDisplayName={#AppTitle}
UninstallDisplayIcon={#AppExe}
; Pearl's icon on the setup file and its window (T115), made by tools\icons\make-app-icon.ps1.
SetupIconFile=..\src\PearlPhotos.Desktop\Assets\Brand\PearlPhotos.ico
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"

[Messages]
en.SelectDirLabel3=Setup will install [name] into the following folder.%n%nPearl's library will be on this same drive by default, so choose a drive with plenty of space.
ru.SelectDirLabel3=Программа установит [name] в следующую папку.%n%nМедиатека Pearl по умолчанию будет на этом же диске — выберите диск, где много места.
en.ConfirmUninstall=Remove %1 from this computer?%n%nYour library, your photos and Pearl's settings are not touched: they stay where they are.
ru.ConfirmUninstall=Удалить %1 с этого компьютера?%n%nВаша медиатека, ваши фото и настройки Pearl не затрагиваются: они остаются на месте.
en.UninstalledAll=%1 was removed from this computer. Your library, your photos and Pearl's settings are kept.
ru.UninstalledAll=Программа %1 удалена с этого компьютера. Медиатека, фото и настройки Pearl сохранены.

[CustomMessages]
en.OpenPhotos=Open photos with Pearl Photos (Windows asks you to confirm)
ru.OpenPhotos=Открывать фото в Pearl Photos (Windows попросит подтвердить)

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[InstallDelete]
; An update replaces the program whole, so no file of an older version stays behind.
Type: filesandordirs; Name: "{app}\Desktop"
Type: filesandordirs; Name: "{app}\Cli"
Type: filesandordirs; Name: "{app}\Docs"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppTitle}"; Filename: "{#AppExe}"; WorkingDir: "{app}\Desktop"
Name: "{autodesktop}\{#AppTitle}"; Filename: "{#AppExe}"; WorkingDir: "{app}\Desktop"; Tasks: desktopicon

[Run]
; The last page: "Open photos with Pearl Photos" (on) does what Yes to Pearl's first-run question does, and Pearl
; does not ask again; then "Launch Pearl Photos". Neither runs in a silent install. The TestNoRegister build (for
; checking the wizard on a developer's computer) runs nothing behind the same two ticks.
#ifdef TestNoRegister
Filename: "{cmd}"; Parameters: "/c exit 0"; Description: "{cm:OpenPhotos}"; Flags: postinstall waituntilterminated skipifsilent runhidden
Filename: "{cmd}"; Parameters: "/c exit 0"; Description: "{cm:LaunchProgram,Pearl Photos}"; Flags: postinstall nowait skipifsilent runhidden
#else
Filename: "{#AppExe}"; Parameters: "--open-photos-with-pearl"; Description: "{cm:OpenPhotos}"; Flags: postinstall waituntilterminated skipifsilent
Filename: "{#AppExe}"; Description: "{cm:LaunchProgram,Pearl Photos}"; Flags: postinstall nowait skipifsilent
#endif
[UninstallRun]
; Takes away the registration for photos when it is this copy's (never another copy's). The test build registers
; nothing, so it runs nothing.
#ifdef TestNoRegister
Filename: "{cmd}"; Parameters: "/c exit 0"; Flags: runhidden waituntilterminated; RunOnceId: "RemoveOpenWith"
#else
Filename: "{#AppExe}"; Parameters: "--remove-open-with"; Flags: runhidden waituntilterminated; RunOnceId: "RemoveOpenWith"
#endif