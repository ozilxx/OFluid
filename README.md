# OFluid for AutoCAD

OFluid is a 2D MEP add-in for AutoCAD. It covers HVAC ducts, plumbing, drainage and fire fighting.

- Draws double-line pipes and ducts with real catalogue fittings: elbows, tees, reducers, risers and valves.
- Edits runs smartly: stretch, join, split, and up/down risers across levels.
- Includes a docked palette and an **OFluid** ribbon tab.

## Supported AutoCAD versions

| AutoCAD | Release | .NET runtime | Build used |
|---|---|---|---|
| 2020 | R23.1 | .NET Framework 4.8 | `Contents/net48` |
| 2021 – 2024 | R24.0 – R24.3 | .NET Framework 4.8 | `Contents/net48` |
| 2025 – 2026 | R25.0 – R25.1 | .NET 8 | `Contents/net8` |
| 2027 | R26.0 | .NET 10 | `Contents/net8` |

AutoCAD LT is not supported, because it cannot run .NET add-ins. Verticals built on full AutoCAD (MEP, Architecture, Map 3D, etc.) of the same years are expected to work.

One autoload bundle (`OFluid.bundle`) holds both builds. AutoCAD picks the right one by itself.

## Install

1. Close every AutoCAD window.
2. Download this repository: **Code → Download ZIP**. Extract it.
3. Double-click **`install.bat`**.
   - It copies `dist\OFluid.bundle` to `%APPDATA%\Autodesk\ApplicationPlugins\`.
   - It unblocks the downloaded files.
   - If AutoCAD is still closing, it waits up to 2 minutes for `acad.exe` to exit instead of stopping.
   - It clears AutoCAD's registry records of an older OFluid build, so the new one registers cleanly.
   - It ends with a green **installed** line, or a red **NOT installed** line that says why.
   - To install for every user on the PC, run `install.ps1 -AllUsers` from an administrator PowerShell. That installs to `%ProgramData%\Autodesk\ApplicationPlugins\` instead.
4. Start AutoCAD. If AutoCAD asks about loading `OFluid.dll`, choose **Always Load**.
5. The **OFluid** ribbon tab and palette appear. Type `OFLUID` to open the palette.

Manual install also works: copy the `dist\OFluid.bundle` folder into `%APPDATA%\Autodesk\ApplicationPlugins\`.

### Uninstall

Close AutoCAD and double-click **`uninstall.bat`**.

## Commands

| Command | What it does |
|---|---|
| `OFLUID` | Show the OFluid palette |
| `OFDRAW` | Draw a pipe / duct run |
| `OFSET` | Settings |
| `OFSYSTEM`, `OFSIZE` | Change system / size of runs |
| `OFELBOWUP`, `OFELBOWDOWN`, `OFTEEUP`, `OFTEEDOWN`, `OFRISERTEE` | Risers between levels |
| `OFVALVE`, `OFVREMOVE` | Insert / remove valves |
| `OFSPLIT` | Split a run |
| `OFTAG` | Tag runs |
| `OFREGEN` | Rebuild all fittings |
| `OFCATALOG`, `OFINFO` | Catalogue report / run info |

## Catalogues

Catalogues are JSON files in `Contents\<build>\Catalogs`. They cover pipe and duct families, sizes, fittings and valves. Edit or add files there. Comments (`//`) and trailing commas are allowed. User settings are saved in `%APPDATA%\OFluid\settings.json`.

## Build from source

You need the .NET SDK 8 or newer. AutoCAD does not need to be installed: the AutoCAD API comes from Autodesk's `AutoCAD.NET` NuGet packages.

```powershell
powershell -ExecutionPolicy Bypass -File tools\build-bundle.ps1
```

This builds `net48` (AutoCAD 2020–2024) and `net8.0-windows` (AutoCAD 2025+). It then assembles `dist\OFluid.bundle`.

## Troubleshooting

- **Nothing loads:**
  - Check that the folder is `...\ApplicationPlugins\OFluid.bundle\PackageContents.xml`. A ZIP extract often adds an extra folder level.
  - Check that the files are unblocked. `install.bat` does this for you.
- **AutoCAD still loads an old OFluid after installing:** the installer did not finish, usually because `acad.exe` was still running. Run `install.bat` again and wait for the green line.
- **Security prompt every start:** choose **Always Load**. Alternatively, add the bundle folder to AutoCAD's *Trusted Locations* in Options → Files.
