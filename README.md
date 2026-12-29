# Windows Icon Pack

About 3,100 icons for Windows 11 folders and shortcuts, plus two right-click entries to apply them:

- **Folder color**: recolor a folder in one click (12 colors).
- **Change icon...**: a searchable icon window with categories, recently used icons, and light and dark mode.

It does not change system files and does not need admin rights.

![Some of the 3D icons](docs/preview-3d.png)

## What is in the pack

| Set | Contents |
| --- | --- |
| Win11 Folders | The Windows 11 folder in 12 colors, plain or with one of 63 symbols |
| Colorful 3D | About 1,600 Fluent Emoji icons in 9 categories |
| Windows Native | The icons inside your own `imageres.dll` and `shell32.dll`, as separate files |

This repository holds only the source code. The folder art and the native icons belong to Microsoft and are not
included: the build script reads them from your own copy of Windows.

## Build

You need 64-bit Windows 11, [Git](https://git-scm.com) and [Python 3.11+](https://www.python.org) in `PATH`.
The C# compiler is part of Windows.

```powershell
git clone https://github.com/melementi/windows-icon-pack
cd windows-icon-pack
powershell -ExecutionPolicy Bypass -File .\build.ps1 -Output "$HOME\Documents\Icon Pack"
```

The finished pack takes about 280 MB. Choose its final place now: moving or renaming the folder later breaks the
menu and any icons you already applied.

Pass `-NoLibraries` to skip `Libraries\*.dll` and shrink the pack to about 165 MB if you only use the Change icon window.

## Add the right-click menu

```powershell
& "$HOME\Documents\Icon Pack\Folder color menu\FolderColor.exe" install
```

Right-click a folder or shortcut, then **Show more options** (or use **Shift + right-click** to open that menu directly). Folder color appears on folders only.

To remove both entries, run the same command with `uninstall`. Icons you applied stay in place.

## Good to know

- **Reset to default** and **Default icon** restore the icon a folder or shortcut had before the pack changed it.
  Folder originals are kept in `desktop.ini`; shortcut originals are kept in `Folder color menu\shortcut-originals.txt`.
- Menu entries are stored for the current user only, under `HKCU\Software\Classes`.
- Recently used icons are stored in `Folder color menu\recent.txt` inside the pack. The tool makes no network requests.

## Project layout

| Path | Purpose |
| --- | --- |
| `build.ps1` | Downloads the sources, generates the icons, compiles the tool |
| `src/build_icons.py` | Icon generator |
| `src/FolderColor.cs` | Menu entries, applying and resetting icons |
| `src/IconPicker.cs` | The Change icon window |

## License

The code is under the [MIT license](LICENSE). See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for the icons.
This project is not affiliated with or endorsed by Microsoft.
