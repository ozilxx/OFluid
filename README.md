# OFluid 2.2 by Ozil

Built to be invisible.

OFluid is a 2D MEP add-in for AutoCAD covering **Water Supply**, **Drainage**, **Firefighting**, and **HVAC**.

- Draws double-line pipes and ducts with live preview (`DrawJig`), justification (`Center`, `Left`, `Right` + wall clearance offset), and real catalogue fittings.
- Supports drawing units (`Auto`, `mm`, `cm`, `m`) without modifying `INSUNITS`, plus plot-scale driven tag sizing.
- Tracks elevation (`BOD`/`COD`/`TOD` for ducts, `BOP`/`COP`/`TOP`/`IL` for pipes with real catalogue `wallMm`), slope (`%`), insulation envelope, vertical-envelope 2D crossing breaks (`HIDDEN`), mitered duct elbows with turning vanes, drainage 45° wye + elbow assemblies, 4-way pipe crosses, and end caps.
- Includes connection-graph QA checking (`OFCHECK`), clean run joining (`OFJOIN`), and reversible grey architecture background prep (`OFGREY`).
- Exports Bill of Quantities (`m`, `m²`, duct weight `kg` by gauge, true fitting sizes, valves) to a 6-sheet Excel workbook (`.xlsx`), AutoCAD Table, and UTF-8 CSV without silently overwriting existing files.
- Docked Ozil palette (`#0A0A0A` ground, `#151515` controls with Cream rim, single `#801A22` primary action, official Horizon O mark) and **OFluid** ribbon tab.

## Supported AutoCAD versions

| AutoCAD | Release | .NET runtime | Build used |
|---|---|---|---|
| 2020 | R23.1 | .NET Framework 4.8 | `Contents/net48` |
| 2021 – 2024 | R24.0 – R24.3 | .NET Framework 4.8 | `Contents/net48` |
| 2025 – 2026 | R25.0 – R25.1 | .NET 8 (and .NET 10 updates) | `Contents/net8` |
| 2027 and later | R26.0+ | .NET 10 | `Contents/net10` |

AutoCAD LT is not supported. One autoload bundle (`OFluid.bundle`) holds all three builds (`net48`, `net8`, and `net10`).

## Install

1. Close every AutoCAD window.
2. Download or extract the release ZIP or repository.
3. Double-click **`install.bat`** (verifies `net48`, `net8`, and `net10` DLLs, copies `dist\OFluid.bundle` to `%APPDATA%\Autodesk\ApplicationPlugins\`, unblocks files, waits up to 120 s for `acad.exe`, and clears stale registry entries).
   - For all users, run `install.ps1 -AllUsers` from an administrator PowerShell.
4. Start AutoCAD and choose **Always Load** when prompted.
5. Type `OFLUID` to toggle the docked palette.

To remove, close AutoCAD and double-click **`uninstall.bat`**.

## Commands

| Command | Action |
|---|---|
| `OFLUID` | Open the docked Ozil palette |
| `OFDRAW` | Draw pipe/duct with live double-line preview, Justification, Offset, Elevation, Rise/Drop, Cap |
| `OFCONVERT` | Convert selected `Line` / `Polyline` entities into smart OFluid runs |
| `OFJOIN` | Join two open run ends via elbow or bridge without merging metadata |
| `OFMULTI` | Draw N parallel runs (pipe/duct rack) with fixed centre-to-centre spacing |
| `OFFLEX` | Draw corrugated flexible duct |
| `OFMATCH` | Match discipline, system, material, size, elevation, slope, and insulation from a run |
| `OFOFFSET` | Insert `Plan45`, `Plan90`, `JumpUp`, or `JumpDown` offset between two points |
| `OFBREAK` | 2D crossing breaks (`Manual` upper/lower, `Auto` using vertical envelopes including insulation/wall thickness, or `Clear`) |
| `OFFLIP` | Flip valve flow, actuator side, duct elbow type, branch shoe/wye direction, or reducer alignment |
| `OFCAP` | Toggle end cap or blind flange at a free run end |
| `OFELBOWUP`, `OFELBOWDOWN` | Elbow up / down at a run end |
| `OFTEEUP`, `OFTEEDOWN` | Tee up / down along a run |
| `OFRISERTEE` | Vertical riser tee (up and down) |
| `OFVALVE`, `OFVREMOVE` | Insert valves/dampers (straight-span validated) or remove nearest event |
| `OFELEV` | Set elevation (`BOD`/`COD`/`TOD`/`BOP`/`COP`/`TOP`/`IL`), slope (`%`), and insulation (`mm`) |
| `OFSIZE`, `OFSYSTEM`, `OFSPLIT` | Resize, change system, or split a run in two |
| `OFTAG` | Tag on/off, suffix, `MText`, or `MLeader` |
| `OFCHECK` | Read-only QA checker over the connection graph (conflicts, near-misses, duct-wall stops, same/cross-system overlaps, open ends) with view-twist-safe zoom |
| `OFGREY` | Grey architecture background layers to ACI 8 (`Apply`/`Restore`/`Status`), preserving `VISRETAIN` and colour-book names while flagging hard-coded non-ByLayer entities |
| `OFBOQ` | Calculate lengths (`m`), duct sheet area/weight (`m²`, `kg`), true-size fittings, valves -> 6-sheet Excel `.xlsx`, AutoCAD Table, or UTF-8 CSV (drawing-named non-overwriting defaults + overwrite prompt) |
| `OFUNITS` | Configure per-drawing units (`Auto`/`mm`/`cm`/`m`) and plot scale without changing `INSUNITS` |
| `OFSET`, `OFREGEN`, `OFCATALOG`, `OFINFO` | Settings, rebuild all runs, reload catalogues & refresh blocks, inspect run info |

## Catalogues & Technical Colours

Shipped catalogues live in `Contents\<build>\Catalogs` (JSON with `//` comments and trailing commas allowed). Pipe catalogues include engineering-standard `wallMm` values so inner invert level (`IL`) differs accurately from bottom of pipe (`BOP`):
- `ppr_banninger.json` (20–160 mm, PN20 SDR6 `wallMm`, 160 mm butt fusion)
- `pvcu_smarthome.json` (32–200 mm, EN 1329 `wallMm`, concentric in plan)
- `steel_shield.json` (1/2"–12", ASTM A53 Sch40 `wallMm`, threaded ≤2", grooved ≥2.5")
- `copper_acr.json` (1/4"–2 1/8", ACR / Type L `wallMm`)
- `hdpe_drain.json` (40–315 mm, EN 1519 `wallMm`, electrofusion)
- `duct_rect.json` & `duct_round.json` (SMACNA rules, `elbowRadiusFactor` honored)
- `duct_gauges.json` (editable project sheet-metal gauge, thickness, density, and waste factor schedule)
- `Valves/valves.json` (23 valve/damper types including `PRV`, `CLEANOUT`, and `FSD`)
- `layers.json` (configurable layer naming pattern and per-system colour overrides)

### User override folder (upgrade-safe)

Place custom or edited JSON catalogues, `layers.json`, `duct_gauges.json`, or `Valves/valves.json` in:

```text
%APPDATA%\OFluid\Catalogs
```

Files in this folder override or extend the shipped catalogues and are preserved across OFluid upgrades. Run `OFCATALOG` inside AutoCAD to reload catalogues and refresh fitting blocks. Syntax errors in JSON files are reported explicitly via `Catalog.LoadReport` while keeping defaults intact.

System colours follow the 16 agreed Ozil technical colours (`Screen` dark or `Paper` white TrueColor RGB, solid body lines).

## Build & Test from source

Requires **.NET SDK 10** (plus .NET 8 runtime/SDK to run the dual-target test suite; no AutoCAD install required):

```bash
# Linux / macOS
bash tools/build-bundle.sh
dotnet test tests/OFluid.Tests/OFluid.Tests.csproj -c Release
```

```powershell
# Windows
powershell -ExecutionPolicy Bypass -File tools\build-bundle.ps1
dotnet test tests/OFluid.Tests/OFluid.Tests.csproj -c Release
```

## Background Photo Prompts (Nano Banana)

Per Ozil brand guidance, until a photo is added the palette uses solid `#0A0A0A`. Prompts for optional web/cover assets:

- **9:16:**
  > A real night photograph of a dark industrial mechanical plant room with parallel steel chilled water pipes, flanged valves, and overhead galvanized sheet metal ductwork seen in low perspective, shot for a quiet, cinematic engineering brand. Mostly near black and white, almost monochrome, with lots of empty dark space. One single strong light source: a small deep wine red light (#801A22) pilot indicator on a riser manifold that is the only colour in the frame. Thin haze or low fog, subjects as dark silhouettes with crisp edges and fine sharp detail, such as flanges, bolts, textures and structural lines. Natural light falloff, slight film grain, subtle and realistic. Not glossy, not CGI, not illustrated, no lens flare, no blue or teal grading, no people facing the camera, no text, no logos. Vertical 9:16 for phone, with the light and the subject in the lower third and calm empty space above.

- **16:9:**
  > A real night photograph of a dark industrial mechanical plant room with parallel steel chilled water pipes, flanged valves, and overhead galvanized sheet metal ductwork seen in low perspective, shot for a quiet, cinematic engineering brand. Mostly near black and white, almost monochrome, with lots of empty dark space. One single strong light source: a small deep wine red light (#801A22) pilot indicator on a riser manifold that is the only colour in the frame. Thin haze or low fog, subjects as dark silhouettes with crisp edges and fine sharp detail, such as flanges, bolts, textures and structural lines. Natural light falloff, slight film grain, subtle and realistic. Not glossy, not CGI, not illustrated, no lens flare, no blue or teal grading, no people facing the camera, no text, no logos. Wide 16:9 for desktop, with the light and the subject in the lower third and calm empty space above.
