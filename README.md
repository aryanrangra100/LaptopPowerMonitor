# Laptop Power Monitor

A standalone **Windows 11 Task Manager-style** desktop app that monitors your laptop's **total input power** (`Est. Wall AC`, `Charger DC-In`, `Total System DC`), **real-time FPS**, and **every individual CPU, GPU, and battery power sensor**—with a customizable always-on-top **OSD overlay** and **no HWiNFO64 or RTSS required**.

Built with **.NET 10 (WPF)**, embedded **[LibreHardwareMonitorLib 0.9.6](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor)** (`PawnIO` driver), **[TraceEvent](https://github.com/microsoft/perfview)** (ETW FPS counter), and **Windows Battery WMI**.

---

## Screenshots

### Total Input Power (Overview)
![Total Input Power Overview](assets/overview.jpg)

### OSD & FPS Counter
![OSD & FPS Counter](assets/osd-fps.jpg)

### All Individual Power Sensors
![All Individual Power Sensors](assets/sensors.jpg)

### Calibration Multiplier (`PSYS / TSP`)
![Calibration Multiplier](assets/calibration.jpg)

---

## Features

- **Task Manager-Style UI** — Clean left navigation rail with live sparklines (`Total Input` showing `System DC`, `All Sensors`, `Calibration`, `OSD & FPS`, and `Settings`).
- **Low-Latency ETW FPS Counter** — Tracks `DXGI` (`ID 42`), `DXGI MPO` (`ID 55`), `D3D9` (`ID 1`), and `DxgKrnl` (`ID 184`) using true kernel timestamps with `250 ms` refresh and on-demand ETW flushing (`~0.25–0.5 s` delay, comparable to NVIDIA Overlay). Reports **FPS**, **1% Low FPS**, and **Frame Time (`ms`)**, plus a **Target App** dropdown (`Auto` or pinned process).
- **Customizable Always-On-Top OSD Overlay** — Drag anywhere on screen (auto-saved) or lock with **click-through mode** for games. Customize **font size** (`10–36 px`), **background opacity** (`0–100%`), **text opacity** (`30–100%`), **text/background colors** (swatches + custom hex), **horizontal/vertical layout**, and which metrics to show, with a live preview.
- **Timestamped Power Graph** — Multi-series chart (`Wall AC`, `Charger DC-In`, `System DC`, `CPU + GPU`) with real `HH:mm:ss` timestamps, `60s / 5m / 15m` windows, dashed brick-limit line, and hover crosshair tooltip.
- **All Individual Power Sensors** — Searchable, category-filterable table showing every power, battery, derived, and FPS sensor (`Current`, `Min`, `Max`, `Average`). Click any row to plot its live timestamped graph.
- **Calibration Multiplier (`PSYS / TSP`)** — Some laptops expose Intel's `MSR 0x64D` (`PSYS` / `Total System Power`) scaled down in BIOS. Edit the multiplier live or run the built-in **10-second Auto-Calibrate on battery** wizard to match actual battery discharge automatically.
- **Universal Battery & EC Handling** — Adaptive per-cell voltage sag detection works on 2-, 3-, 4-, and 6-cell batteries, including detecting OEM Embedded Controller sign-flip quirks during hybrid battery assist.
- **NVIDIA Wake-Up Spike Filter** — Cross-checks `nvidia-smi` `power.draw.instant` against `enforced.power.limit` and falls back to `power.draw.average` to filter bogus driver spikes (such as `590.01 W` on P3 wake-up).
- **Theme Support** — `System` *(default, tracks Windows theme live)*, `Dark`, and `Light`, including matching Windows 11 title bar.
- **CSV Logging & Diagnostics** — One-click session CSV export and sensor + ETW FPS dump generator.

---

## Requirements

- **Windows 10/11 (x64)**
- **[.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)** *(unless published with `--self-contained true`)*
- **[PawnIO](https://pawnio.eu)** signed kernel driver *(required once for reading Intel `MSR 0x64D` `PSYS/TSP` and `MSR 0x611` CPU Package Power; works with Windows 11 Memory Integrity)*.  
  *Without PawnIO, the app still runs using Windows Battery WMI + GPU telemetry + FPS counter + fallback power estimate.*
- **Administrator privileges** *(requested automatically via `app.manifest` for MSR and ETW access)*.

> **Anti-cheat note:** If you play games with strict kernel anti-cheat, verify compatibility with `PawnIO` before running MSR-reading tools alongside the game.

---

## Build From Source

Requires the **.NET 10 SDK**:

```powershell
# Small single-file exe (requires .NET 10 Desktop Runtime on target PC)
dotnet publish -c Release -r win-x64 -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true --self-contained false -o publish

# Portable single-file exe (bundles runtime; works on any Windows x64 PC)
dotnet publish -c Release -r win-x64 -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true --self-contained true -o publish-portable
```

Output: `publish/LaptopPowerMonitor.exe`

---

## Calibrating `PSYS / TSP` (Optional)

1. Launch `LaptopPowerMonitor.exe` as Administrator.
2. Open the **Calibration** tab.
   - If your laptop's `PSYS` sensor already reads real watts, leave the multiplier at **`1.00×`**.
   - If BIOS scales it down (for example, `~5.33×` on an Acer Nitro ANV15-51), unplug your charger for 10 seconds under a steady light/medium load and click **Start 10s Auto-Calibrate**.
3. Settings, OSD appearance/position, and your multiplier are automatically saved to `config.json`.

---

## Credits

- [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) (`LibreHardwareMonitorLib`, MPL-2.0)
- [PawnIO](https://pawnio.eu) signed Windows kernel driver
- [Microsoft.Diagnostics.Tracing.TraceEvent](https://github.com/microsoft/perfview) (ETW FPS tracking)
