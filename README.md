# Laptop Power Monitor

A standalone **Windows 11 Task Manager-style** desktop app that monitors your laptop's **total input power** (`Est. Wall AC`, `Charger DC-In`, `Total System DC`) along with **every individual CPU, GPU, and battery power sensor**—with **no HWiNFO64 required**.

Built with **.NET 10 (WPF)** and embedded **[LibreHardwareMonitorLib 0.9.6](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor)** (`PawnIO` driver) + **Windows Battery WMI**.

---

## Screenshots

### Total Input Power (Overview)
![Total Input Power Overview](assets/overview.jpg)

### All Individual Power Sensors
![All Individual Power Sensors](assets/sensors.jpg)

### Calibration Multiplier (`PSYS / TSP`)
![Calibration Multiplier](assets/calibration.jpg)

---

## Features

- **Task Manager-Style UI** — Clean left navigation rail with live sparklines and Fluent right detail panes.
- **Timestamped Power Graph** — Multi-series chart (`Wall AC`, `Charger DC-In`, `System DC`, `CPU + GPU`) with real `HH:mm:ss` timestamps, `60s / 5m / 15m` windows, dashed brick-limit line, and hover crosshair tooltip.
- **All Individual Power Sensors** — Searchable, category-filterable table showing every power & battery sensor (`Current`, `Min`, `Max`, `Average`). Click any row to plot its live timestamped graph.
- **Calibration Multiplier (`PSYS / TSP`)** — Some laptops expose Intel's `MSR 0x64D` (`PSYS` / `Total System Power`) scaled down in BIOS. Edit the multiplier live or run the built-in **10-second Auto-Calibrate on battery** wizard to match actual battery discharge automatically.
- **Universal Battery & EC Handling** — Adaptive per-cell voltage sag detection works on 2-, 3-, 4-, and 6-cell batteries, including detecting OEM Embedded Controller sign-flip quirks during hybrid battery assist.
- **NVIDIA Wake-Up Spike Filter** — Cross-checks `nvidia-smi` `power.draw.instant` against `enforced.power.limit` and falls back to `power.draw.average` to filter bogus driver spikes (such as `590.01 W` on P3 wake-up).
- **Theme Support** — `System` *(default, tracks Windows theme live)*, `Dark`, and `Light`, including matching Windows 11 title bar.
- **CSV Logging & Diagnostics** — One-click session CSV export and sensor dump generator.

---

## Requirements

- **Windows 10/11 (x64)**
- **[.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)** *(unless published with `--self-contained true`)*
- **[PawnIO](https://pawnio.eu)** signed kernel driver *(required once for reading Intel `MSR 0x64D` `PSYS/TSP` and `MSR 0x611` CPU Package Power; works with Windows 11 Memory Integrity)*.  
  *Without PawnIO, the app still runs using Windows Battery WMI + GPU telemetry + fallback estimate.*
- **Administrator privileges** *(requested automatically via `app.manifest` for MSR access)*.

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
3. Settings and your multiplier are automatically saved to `config.json`.

---

## Credits

- [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) (`LibreHardwareMonitorLib`, MPL-2.0)
- [PawnIO](https://pawnio.eu) signed Windows kernel driver
