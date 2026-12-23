using System.Diagnostics;
using System.Management;
using Microsoft.Win32;
using LibreHardwareMonitor.Hardware;
using LaptopPowerMonitor.Models;

namespace LaptopPowerMonitor.Services;

public sealed class SensorService : IDisposable
{
    private readonly Computer _computer;
    private readonly object _sync = new();
    private bool _disposed;
    private string _systemModel = "Unknown Laptop";
    private string _cpuName = "CPU";
    private string _gpuName = "GPU";
    private double _batteryFullWh;
    private DateTime _lastNvidiaSmiUtc = DateTime.MinValue;
    private double _cachedNvidiaSmiWatts;
    private double _cachedGpuPowerLimitW = 200.0;
    private readonly bool _hasNvidiaSmi;

    public bool PawnIoInstalled { get; private set; }
    public string OpenError { get; private set; } = "";

    public SensorService()
    {
        PawnIoInstalled = CheckPawnIoInstalled();
        _hasNvidiaSmi = CheckNvidiaSmiExists();
        ReadStaticSystemInfo();

        _computer = new Computer
        {
            IsCpuEnabled = true,
            IsGpuEnabled = true,
            IsBatteryEnabled = true,
            IsMotherboardEnabled = true,
            IsMemoryEnabled = true,
            IsControllerEnabled = true,
            IsStorageEnabled = false,
            IsNetworkEnabled = false
        };

        try
        {
            _computer.Open();
        }
        catch (Exception ex)
        {
            OpenError = ex.Message;
        }
    }

    public static bool CheckPawnIoInstalled()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO");
            if (key != null) return true;
        }
        catch { }

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO");
            if (key != null) return true;
        }
        catch { }

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\PawnIO");
            if (key != null) return true;
        }
        catch { }

        return false;
    }

    private static bool CheckNvidiaSmiExists()
    {
        try
        {
            var p = System.IO.Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe");
            return System.IO.File.Exists(p);
        }
        catch { return false; }
    }

    private void ReadStaticSystemInfo()
    {
        try
        {
            using var s = new ManagementObjectSearcher("SELECT Manufacturer, Model FROM Win32_ComputerSystem");
            foreach (ManagementObject o in s.Get())
            {
                _systemModel = $"{o["Manufacturer"]} {o["Model"]}".Trim();
                break;
            }
        }
        catch { }

        try
        {
            using var s = new ManagementObjectSearcher(@"root\WMI", "SELECT FullChargedCapacity FROM BatteryFullChargedCapacity");
            foreach (ManagementObject o in s.Get())
            {
                var mwh = Convert.ToDouble(o["FullChargedCapacity"]);
                if (mwh > 0) _batteryFullWh = mwh / 1000.0;
                break;
            }
        }
        catch { }
    }

    public RawHardwareReading Read()
    {
        lock (_sync)
        {
            PawnIoInstalled = CheckPawnIoInstalled();
            var now = DateTime.Now;

            bool hasPsys = false;
            string psysName = "";
            double rawPsys = 0;
            double cpuPkg = 0;
            double gpuLhm = 0;
            bool gpuLhmFound = false;
            string cpuName = _cpuName;
            string gpuName = _gpuName;

            var sensors = new List<(string Key, string Name, string Hardware, string Category, string Unit, double Value, bool IsPsys)>();

            try
            {
                foreach (var hw in _computer.Hardware)
                {
                    hw.Update();
                    foreach (var sub in hw.SubHardware) sub.Update();

                    if (hw.HardwareType == HardwareType.Cpu)
                    {
                        cpuName = hw.Name;
                        _cpuName = hw.Name;
                    }
                    else if (hw.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd)
                    {
                        gpuName = hw.Name;
                        _gpuName = hw.Name;
                    }

                    CollectHardwareSensors(hw, sensors, ref hasPsys, ref psysName, ref rawPsys, ref cpuPkg, ref gpuLhm, ref gpuLhmFound);
                    foreach (var sub in hw.SubHardware)
                    {
                        CollectHardwareSensors(sub, sensors, ref hasPsys, ref psysName, ref rawPsys, ref cpuPkg, ref gpuLhm, ref gpuLhmFound);
                    }
                }
            }
            catch (Exception ex)
            {
                OpenError = ex.Message;
            }

            // Battery via Windows WMI (works with zero kernel driver!)
            bool batAvail = false, powerOnline = false, charging = false, discharging = false;
            double chgW = 0, disW = 0, batV = 0, remWh = 0, pct = 0;
            try
            {
                using var s = new ManagementObjectSearcher(
                    @"root\WMI",
                    "SELECT PowerOnline, Charging, Discharging, ChargeRate, DischargeRate, Voltage, RemainingCapacity FROM BatteryStatus");
                foreach (ManagementObject o in s.Get())
                {
                    batAvail = true;
                    powerOnline = Convert.ToBoolean(o["PowerOnline"]);
                    charging = Convert.ToBoolean(o["Charging"]);
                    discharging = Convert.ToBoolean(o["Discharging"]);
                    var cr = Convert.ToDouble(o["ChargeRate"]);
                    var dr = Convert.ToDouble(o["DischargeRate"]);
                    var mv = Convert.ToDouble(o["Voltage"]);
                    var rem = Convert.ToDouble(o["RemainingCapacity"]);

                    // WMI uses uint32 max (0xFFFFFFFF) when unknown
                    if (cr >= 0 && cr < 1_000_000) chgW = cr / 1000.0;
                    if (dr >= 0 && dr < 1_000_000) disW = dr / 1000.0;
                    if (mv > 0 && mv < 100_000) batV = mv / 1000.0;
                    if (rem >= 0 && rem < 1_000_000) remWh = rem / 1000.0;
                    if (_batteryFullWh > 0) pct = Math.Clamp((remWh / _batteryFullWh) * 100.0, 0.0, 100.0);
                    break;
                }
            }
            catch { }

            // GPU power fallback via nvidia-smi if LHM returned 0 / missing (with spike filtering!)
            double gpuSanityCap = Math.Max(120.0, _cachedGpuPowerLimitW * 1.6);
            if (gpuLhm > gpuSanityCap || gpuLhm > 300.0)
            {
                // Ignore bogus NVAPI wake-up spike (e.g. 590.01 W on P3 transition)
                gpuLhm = 0;
                gpuLhmFound = false;
            }

            double finalGpuW = gpuLhm;
            string gpuSource = gpuLhmFound ? "LHM/NVAPI" : "";
            if ((!gpuLhmFound || gpuLhm <= 0.01) && _hasNvidiaSmi && (now - _lastNvidiaSmiUtc).TotalMilliseconds >= 900)
            {
                (_cachedNvidiaSmiWatts, var lim) = TryReadNvidiaSmiPower();
                if (lim > 10 && lim < 600) _cachedGpuPowerLimitW = lim;
                _lastNvidiaSmiUtc = now;
            }
            if ((!gpuLhmFound || gpuLhm <= 0.01) && _cachedNvidiaSmiWatts > 0.01)
            {
                finalGpuW = _cachedNvidiaSmiWatts;
                gpuSource = "nvidia-smi";
                sensors.Add(("nvsmi:gpu_power", "GPU Power (nvidia-smi)", _gpuName, "GPU", "W", finalGpuW, false));
            }

            if (batAvail)
            {
                double signedBat = discharging ? -disW : chgW;
                sensors.Add(("wmi:bat_rate", "Battery Net Rate", "Windows Battery WMI", "Battery", "W", signedBat, false));
                sensors.Add(("wmi:bat_chg", "Battery Charge Rate", "Windows Battery WMI", "Battery", "W", chgW, false));
                sensors.Add(("wmi:bat_dis", "Battery Discharge Rate", "Windows Battery WMI", "Battery", "W", disW, false));
                sensors.Add(("wmi:bat_v", "Battery Voltage", "Windows Battery WMI", "Battery", "V", batV, false));
                sensors.Add(("wmi:bat_pct", "Battery Charge Level", "Windows Battery WMI", "Battery", "%", pct, false));
                sensors.Add(("wmi:bat_rem", "Battery Remaining Capacity", "Windows Battery WMI", "Battery", "Wh", remWh, false));
            }

            return new RawHardwareReading
            {
                Timestamp = now,
                PawnIoInstalled = PawnIoInstalled,
                HasPsysSensor = hasPsys,
                PsysSensorName = psysName,
                RawPsysWatts = rawPsys,
                CpuPackageWatts = cpuPkg,
                GpuPowerWatts = finalGpuW,
                GpuSource = gpuSource,
                BatteryAvailable = batAvail,
                PowerOnline = powerOnline,
                BatteryCharging = charging,
                BatteryDischarging = discharging,
                ChargeRateWatts = chgW,
                DischargeRateWatts = disW,
                BatteryVoltageVolts = batV,
                BatteryRemainingWh = remWh,
                BatteryFullWh = _batteryFullWh,
                BatteryPercent = pct,
                SystemModel = _systemModel,
                CpuName = cpuName,
                GpuName = gpuName,
                Sensors = sensors
            };
        }
    }

    private static void CollectHardwareSensors(
        IHardware hw,
        List<(string Key, string Name, string Hardware, string Category, string Unit, double Value, bool IsPsys)> list,
        ref bool hasPsys,
        ref string psysName,
        ref double rawPsys,
        ref double cpuPkg,
        ref double gpuLhm,
        ref bool gpuLhmFound)
    {
        var category = hw.HardwareType switch
        {
            HardwareType.Cpu => "CPU",
            HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel => "GPU",
            HardwareType.Battery => "Battery",
            HardwareType.Memory => "Memory",
            HardwareType.Motherboard or HardwareType.SuperIO or HardwareType.EmbeddedController => "Board",
            _ => "Other"
        };

        foreach (var s in hw.Sensors)
        {
            if (s.SensorType != SensorType.Power) continue;
            if (!s.Value.HasValue) continue;
            double v = s.Value.Value;
            if (double.IsNaN(v) || double.IsInfinity(v)) continue;
            // Filter bogus driver wake-up spikes (e.g. 590.01 W on laptop NVIDIA dGPU P3 transition)
            if (hw.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel && v > 300.0)
                continue;

            var name = s.Name ?? "Power";
            bool isPsys = false;

            if (hw.HardwareType == HardwareType.Cpu)
            {
                // LibreHardwareMonitor IntelCpu.cs exposes "CPU Platform" / "Platform" (MSR 0x64D PSYS)
                if (name.Contains("Platform", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("PSYS", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("Total System", StringComparison.OrdinalIgnoreCase))
                {
                    isPsys = true;
                    // Prefer the primary Platform reading
                    if (!hasPsys || v > 0 || name.Contains("Platform", StringComparison.OrdinalIgnoreCase))
                    {
                        hasPsys = true;
                        psysName = name;
                        rawPsys = v;
                    }
                }
                else if (name.Equals("CPU Package", StringComparison.OrdinalIgnoreCase) ||
                         name.Contains("Package", StringComparison.OrdinalIgnoreCase))
                {
                    cpuPkg = v;
                }
            }
            else if (hw.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd)
            {
                if (name.Equals("GPU Package", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("GPU Power", StringComparison.OrdinalIgnoreCase) ||
                    (!gpuLhmFound && name.Contains("Package", StringComparison.OrdinalIgnoreCase)))
                {
                    gpuLhm = v;
                    gpuLhmFound = true;
                }
            }

            list.Add(($"lhm:{hw.Identifier}:{s.Identifier}", name, hw.Name, category, "W", v, isPsys));
        }
    }

    private static (double Watts, double LimitW) TryReadNvidiaSmiPower()
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = System.IO.Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe"),
                Arguments = "--query-gpu=power.draw.average,power.draw.instant,power.draw,enforced.power.limit,power.limit --format=csv,noheader,nounits",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p == null) return (0, 0);
            var output = p.StandardOutput.ReadToEnd().Trim();
            p.WaitForExit(1500);
            var first = output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (first == null) return (0, 0);

            var cols = first.Split(',').Select(c => c.Trim()).ToArray();
            double Parse(int idx)
            {
                if (idx >= cols.Length) return -1;
                return double.TryParse(cols[idx], System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var val) ? val : -1;
            }

            double avgW = Parse(0);
            double instW = Parse(1);
            double drawW = Parse(2);
            double enfLim = Parse(3);
            double defLim = Parse(4);
            double lim = enfLim > 10 ? enfLim : (defLim > 10 ? defLim : 0);

            // Laptop GPU sanity cap: max 1.6× enforced power limit (or 250 W when limit is N/A)
            double cap = lim > 10 ? Math.Max(100.0, lim * 1.6) : 250.0;

            bool Valid(double w) => w >= 0 && w <= cap;

            // Prefer instant/draw if valid; if NVIDIA driver throws a bogus spike (e.g. 590.01 W on P3 wake), fall back to average!
            if (Valid(instW) && instW > 0) return (instW, lim);
            if (Valid(drawW) && drawW > 0) return (drawW, lim);
            if (Valid(avgW)) return (avgW, lim);
            return (0, lim);
        }
        catch { }
        return (0, 0);
    }

    public List<string> DumpDiagnostics()
    {
        var lines = new List<string>
        {
            $"LaptopPowerMonitor Sensor Dump - {DateTime.Now:yyyy-MM-dd HH:mm:ss}",
            $"System: {_systemModel}",
            $"PawnIO Installed: {CheckPawnIoInstalled()}",
            $"Open Error: {(string.IsNullOrEmpty(OpenError) ? "None" : OpenError)}",
            ""
        };

        var reading = Read();
        lines.Add($"Detected PSYS/Platform: {reading.HasPsysSensor} ({reading.PsysSensorName}) = {reading.RawPsysWatts:F3} W");
        lines.Add($"CPU Package: {reading.CpuPackageWatts:F3} W");
        lines.Add($"GPU Power: {reading.GpuPowerWatts:F3} W ({reading.GpuSource})");
        lines.Add($"Battery: Online={reading.PowerOnline} Chg={reading.ChargeRateWatts:F2}W Dis={reading.DischargeRateWatts:F2}W V={reading.BatteryVoltageVolts:F3}V Pct={reading.BatteryPercent:F1}%");
        lines.Add("");
        lines.Add("=== ALL POWER & BATTERY SENSORS ===");
        foreach (var s in reading.Sensors)
        {
            lines.Add($"[{s.Category,-7}] {s.Hardware} | {s.Name,-35} = {s.Value,8:F3} {s.Unit} {(s.IsPsys ? "<-- PSYS/TSP" : "")}");
        }
        return lines;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _computer.Close(); } catch { }
    }
}
