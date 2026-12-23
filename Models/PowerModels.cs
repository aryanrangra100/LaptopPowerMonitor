using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace LaptopPowerMonitor.Models;

public enum PowerModeState
{
    AcNormal,
    Charging,
    BatteryAssist,
    OnBattery,
    Unknown
}

public sealed class HistorySample
{
    public DateTime Timestamp { get; init; }
    public double WallAcWatts { get; init; }
    public double ChargerDcInWatts { get; init; }
    public double SystemDcWatts { get; init; }
    public double CpuPlusGpuWatts { get; init; }
    public double RawPsysWatts { get; init; }
    public double BatteryRateWatts { get; init; } // +charging, -discharging
}

public sealed class SensorSamplePoint
{
    public DateTime Timestamp { get; init; }
    public double Value { get; init; }
}

public sealed class PowerSensorRow : INotifyPropertyChanged
{
    public string Key { get; init; } = "";
    public string Name { get; set; } = "";
    public string Hardware { get; set; } = "";
    public string Category { get; set; } = "";
    public string Unit { get; set; } = "W";
    public bool IsDerived { get; set; }
    public bool IsPsys { get; set; }

    private double _current;
    public double Current
    {
        get => _current;
        private set { _current = value; OnPropertyChanged(); OnPropertyChanged(nameof(CurrentText)); }
    }

    private double _min = double.PositiveInfinity;
    public double Min
    {
        get => _min == double.PositiveInfinity ? 0 : _min;
        private set { _min = value; OnPropertyChanged(); OnPropertyChanged(nameof(MinText)); }
    }

    private double _max = double.NegativeInfinity;
    public double Max
    {
        get => _max == double.NegativeInfinity ? 0 : _max;
        private set { _max = value; OnPropertyChanged(); OnPropertyChanged(nameof(MaxText)); }
    }

    private double _sum;
    private long _count;
    public double Avg => _count == 0 ? 0 : _sum / _count;

    public string CurrentText => FormatValue(_current);
    public string MinText => _count == 0 ? "—" : FormatValue(Min);
    public string MaxText => _count == 0 ? "—" : FormatValue(Max);
    public string AvgText => _count == 0 ? "—" : FormatValue(Avg);

    public List<SensorSamplePoint> History { get; } = new(920);

    public void PushValue(DateTime ts, double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) return;
        Current = value;
        if (value < _min) Min = value;
        if (value > _max) Max = value;
        _sum += value;
        _count++;
        OnPropertyChanged(nameof(Avg));
        OnPropertyChanged(nameof(AvgText));

        History.Add(new SensorSamplePoint { Timestamp = ts, Value = value });
        if (History.Count > 900) History.RemoveAt(0);
    }

    public void ResetStats()
    {
        _min = double.PositiveInfinity;
        _max = double.NegativeInfinity;
        _sum = 0;
        _count = 0;
        History.Clear();
        OnPropertyChanged(nameof(Min));
        OnPropertyChanged(nameof(Max));
        OnPropertyChanged(nameof(Avg));
        OnPropertyChanged(nameof(MinText));
        OnPropertyChanged(nameof(MaxText));
        OnPropertyChanged(nameof(AvgText));
    }

    private string FormatValue(double v) => Unit switch
    {
        "V" => $"{v:F3} V",
        "%" => $"{v:F1} %",
        "Wh" => $"{v:F2} Wh",
        _ => $"{v:F2} {Unit}"
    };

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? prop = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
}

public sealed class RawHardwareReading
{
    public DateTime Timestamp { get; init; }
    public bool PawnIoInstalled { get; init; }
    public bool HasPsysSensor { get; init; }
    public string PsysSensorName { get; init; } = "";
    public double RawPsysWatts { get; init; }
    public double CpuPackageWatts { get; init; }
    public double GpuPowerWatts { get; init; }
    public string GpuSource { get; init; } = "";
    public bool BatteryAvailable { get; init; }
    public bool PowerOnline { get; init; }
    public bool BatteryCharging { get; init; }
    public bool BatteryDischarging { get; init; }
    public double ChargeRateWatts { get; init; }
    public double DischargeRateWatts { get; init; }
    public double BatteryVoltageVolts { get; init; }
    public double BatteryRemainingWh { get; init; }
    public double BatteryFullWh { get; init; }
    public double BatteryPercent { get; init; }
    public string SystemModel { get; init; } = "";
    public string CpuName { get; init; } = "";
    public string GpuName { get; init; } = "";
    public List<(string Key, string Name, string Hardware, string Category, string Unit, double Value, bool IsPsys)> Sensors { get; init; } = new();
}

public sealed class PowerSnapshot
{
    public DateTime Timestamp { get; init; }
    public PowerModeState Mode { get; init; }
    public string ModeLabel { get; init; } = "";
    public string ModeDetail { get; init; } = "";
    public double WallAcWatts { get; init; }
    public double ChargerDcInWatts { get; init; }
    public double SystemDcWatts { get; init; }
    public double RawPsysWatts { get; init; }
    public string PsysSensorName { get; init; } = "";
    public bool IsFallbackEstimate { get; init; }
    public double CpuPackageWatts { get; init; }
    public double GpuPowerWatts { get; init; }
    public double CpuPlusGpuWatts { get; init; }
    public double OverheadWatts { get; init; }
    public double BatteryNetWatts { get; init; } // +charging, -discharging/assist
    public double BatteryVoltageVolts { get; init; }
    public double BatteryPercent { get; init; }
    public double BatteryRemainingWh { get; init; }
    public bool PowerOnline { get; init; }
    public bool PawnIoInstalled { get; init; }
    public bool EcSignFlipDetected { get; init; }
    public double PeakWallWatts { get; init; }
    public double AvgWallWatts { get; init; }
    public double MinWallWatts { get; init; }
    public double PeakDcInWatts { get; init; }
    public double PeakSystemDcWatts { get; init; }
    public double SessionWallWh { get; init; }
    public double SessionDcWh { get; init; }
}
