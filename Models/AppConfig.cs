using System.IO;
using System.Text.Json;

namespace LaptopPowerMonitor.Models;

public sealed class AppConfig
{
    public double CalibrationMultiplier { get; set; } = 1.00;
    public double ChargerRatingWatts { get; set; } = 0.0; // 0 = auto / no brick limit line
    public double BrickEfficiency { get; set; } = 0.87;
    public int PollIntervalMs { get; set; } = 1000;
    public bool AutoVoltageThresholds { get; set; } = true; // works on 2/3/4/6-cell batteries
    public double AssistVoltageThreshold { get; set; } = 0.0; // manual override if AutoVoltageThresholds = false
    public double ChargingVoltageThreshold { get; set; } = 0.0;
    public double FallbackOverheadWatts { get; set; } = 18.0;
    public string ThemeMode { get; set; } = "System"; // System | Dark | Light
    public bool AlwaysOnTop { get; set; } = false;
    public int GraphWindowSeconds { get; set; } = 60; // 60 | 300 | 900
    public bool ShowWallSeries { get; set; } = true;
    public bool ShowChargerSeries { get; set; } = true;
    public bool ShowSystemSeries { get; set; } = true;
    public bool ShowCpuGpuSeries { get; set; } = false;
    public string LastLogDirectory { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        "LaptopPowerMonitorLogs");

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true
    };

    public static string GetConfigPath()
    {
        var besideExe = Path.Combine(AppContext.BaseDirectory, "config.json");
        try
        {
            if (File.Exists(besideExe)) return besideExe;
            using var fs = File.Open(besideExe, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
            fs.Close();
            File.Delete(besideExe);
            return besideExe;
        }
        catch
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LaptopPowerMonitor");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "config.json");
        }
    }

    public static AppConfig Load()
    {
        try
        {
            var path = GetConfigPath();
            if (File.Exists(path))
            {
                var json = File.ReadAllText(path);
                var cfg = JsonSerializer.Deserialize<AppConfig>(json);
                if (cfg != null)
                {
                    cfg.Sanitize();
                    return cfg;
                }
            }
        }
        catch
        {
            // Fall back to defaults on unreadable config
        }
        return new AppConfig();
    }

    public void Save()
    {
        Sanitize();
        try
        {
            var path = GetConfigPath();
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOpts));
        }
        catch
        {
            // Ignore save failures in locked environments
        }
    }

    public void Sanitize()
    {
        if (double.IsNaN(CalibrationMultiplier) || CalibrationMultiplier < 0.1 || CalibrationMultiplier > 50)
            CalibrationMultiplier = 1.00;
        if (double.IsNaN(ChargerRatingWatts) || ChargerRatingWatts < 0 || ChargerRatingWatts > 600)
            ChargerRatingWatts = 0.0;
        if (double.IsNaN(BrickEfficiency) || BrickEfficiency < 0.4 || BrickEfficiency > 1.0)
            BrickEfficiency = 0.87;
        if (PollIntervalMs < 250 || PollIntervalMs > 10000)
            PollIntervalMs = 1000;
        if (double.IsNaN(AssistVoltageThreshold) || AssistVoltageThreshold < 0 || AssistVoltageThreshold > 40)
            AssistVoltageThreshold = 0.0;
        if (double.IsNaN(ChargingVoltageThreshold) || ChargingVoltageThreshold < 0 || ChargingVoltageThreshold > 40)
            ChargingVoltageThreshold = 0.0;
        if (double.IsNaN(FallbackOverheadWatts) || FallbackOverheadWatts < 0 || FallbackOverheadWatts > 100)
            FallbackOverheadWatts = 18.0;
        if (ThemeMode is not ("System" or "Dark" or "Light"))
            ThemeMode = "System";
        if (GraphWindowSeconds is not (60 or 300 or 900))
            GraphWindowSeconds = 60;
    }
}
