# Pearl Photos installer

The beta ships as two files built from the same package folder (`scripts\package-release.ps1`):

- `PearlPhotos-<version>-setup.exe` — the installer (T111, owner decision D32), the way testers are told to start;
- `PearlPhotos-<version>-win-x64.zip` — the portable copy (unzip anywhere, run `Desktop\PearlPhotos.Desktop.exe`).

## Tool

- **Inno Setup 7.1.1**, 64-bit edition (`innosetup-7.1.1-x64.exe`), from https://jrsoftware.org/isdl.php (the file
  itself is on jrsoftware's GitHub, `github.com/jrsoftware/issrc/releases`).
- Its digital signature: valid, publisher **Pyrsys B.V.** (the official page says: "The installer is digitally signed
  with Pyrsys B.V. as the publisher name"); file version info: jrsoftware.org, Copyright © 1997-2026 Jordan Russell.
  SHA-256 of the file checked on 2026-11-05: `8A5A6711C3766A6E5FB74F280BA0E3551E719CE94538D901FDBD1F8F9920B3F0`.
- Installed for the current user only, without administrator rights:
  `innosetup-7.1.1-x64.exe /CURRENTUSER /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-` →
  `%LOCALAPPDATA%\Programs\Inno Setup 7\ISCC.exe`.
- **License:** Inno Setup's own license (zlib-style): free to use for any purpose, including commercial applications,
  keeping its copyright notices. jrsoftware asks commercial users to buy a commercial license
  (https://jrsoftware.org/isorder.php) — not a condition of the license text; the owner decides when Pearl is sold.

## Building

```powershell
scripts\package-release.ps1      # the package folder and the zip
scripts\package-installer.ps1    # artifacts\PearlPhotos-<version>-setup.exe and its .sha256
```

`scripts\package-installer.ps1 -TestNoRegister` builds `PearlPhotos-<version>-setup-test.exe`, whose last-page ticks
run nothing: for checking the wizard on a developer's computer without registering Pearl for photos.

## What the installer does (`installer\PearlPhotos.iss`)

- 64-bit setup (`SetupArchitecture=x64`), **no administrator rights** (`PrivilegesRequired=lowest`), for the current
  user, into `%LOCALAPPDATA%\Programs\Pearl Photos`.
- Wizard in Russian or English, by the language of Windows.
- Installs exactly the files of the package folder (the same as the zip, checked with `checksums.sha256`).
- Start menu shortcut; desktop shortcut as an option (ticked).
- Last page: "Open photos with Pearl Photos" (ticked) runs Pearl with `--open-photos-with-pearl`: Pearl registers
  itself for photos (not videos) for this user and opens Windows' Default apps page at Pearl, where the person presses
  "Set default"; Pearl then never asks the first-run question. "Launch Pearl Photos" (ticked). Neither runs in a
  silent install.
- **Update:** running a newer setup replaces the program folder whole (`[InstallDelete]` of `Desktop`, `Cli`, `Docs`);
  the library and the settings are never in it, so they stay.
- **Uninstall** (Settings → Apps): removes the program, its shortcuts and, through `--remove-open-with`, this copy's
  registration for photos (a registration of another copy is left alone). The confirmation says that the library,
  the photos and Pearl's settings are not touched; nothing of them is removed.
- **Not signed.** Windows SmartScreen may say "Windows protected your PC" until the setup is signed and has a
  reputation: "More info" → "Run anyway".

## Checked (T111)

Silent install into a test folder (`/DIR`, desktop shortcut off), the files compared with `checksums.sha256`
(`scripts\verify-release.ps1 -ReleaseRoot <folder>`), the usual scenario run from the installed copy, an update over
it (library and settings unchanged), silent uninstall (program, Start menu shortcut and Apps entry gone, library and
settings kept), and the wizard's pages in Russian and English from the test build.
