using System.Globalization;
using System.IO;
using System.Text;
using LaptopPowerMonitor.Models;

namespace LaptopPowerMonitor.Services;

public sealed class CsvLogger : IDisposable
{
    private StreamWriter? _writer;
    public bool IsLogging => _writer != null;
    public string CurrentFilePath { get; private set; } = "";

    public string Start(string directory)
    {
        Stop();
        Directory.CreateDirectory(directory);
        CurrentFilePath = Path.Combine(directory, $"power_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
        _writer = new StreamWriter(CurrentFilePath, false, Encoding.UTF8) { AutoFlush = true };
        _writer.WriteLine("Timestamp,Mode,EstWallAC_W,ChargerDCIn_W,SystemDC_W,RawPSYS_W,Multiplier,CPU_W,GPU_W,Overhead_W,BatteryNet_W,Battery_V,Battery_Pct,Battery_Wh,IsFallback,ECSignFlip");
        return CurrentFilePath;
    }

    public void WriteRow(PowerSnapshot s, double multiplier)
    {
        if (_writer == null) return;
        var inv = CultureInfo.InvariantCulture;
        _writer.WriteLine(string.Join(",",
            s.Timestamp.ToString("yyyy-MM-dd HH:mm:ss.fff", inv),
            s.ModeLabel,
            s.WallAcWatts.ToString("F2", inv),
            s.ChargerDcInWatts.ToString("F2", inv),
            s.SystemDcWatts.ToString("F2", inv),
            s.RawPsysWatts.ToString("F3", inv),
            multiplier.ToString("F3", inv),
            s.CpuPackageWatts.ToString("F2", inv),
            s.GpuPowerWatts.ToString("F2", inv),
            s.OverheadWatts.ToString("F2", inv),
            s.BatteryNetWatts.ToString("F2", inv),
            s.BatteryVoltageVolts.ToString("F3", inv),
            s.BatteryPercent.ToString("F1", inv),
            s.BatteryRemainingWh.ToString("F3", inv),
            s.IsFallbackEstimate ? "Yes" : "No",
            s.EcSignFlipDetected ? "Yes" : "No"));
    }

    public void Stop()
    {
        try { _writer?.Dispose(); } catch { }
        _writer = null;
    }

    public void Dispose() => Stop();
}
