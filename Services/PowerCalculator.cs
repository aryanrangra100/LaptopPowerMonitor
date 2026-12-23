using LaptopPowerMonitor.Models;

namespace LaptopPowerMonitor.Services;

public sealed class PowerCalculator
{
    private DateTime? _lastTs;
    private double _sumWall;
    private long _countWall;
    private double _minWall = double.PositiveInfinity;
    private double _maxWall = double.NegativeInfinity;
    private double _maxDcIn = double.NegativeInfinity;
    private double _maxSysDc = double.NegativeInfinity;
    private double _sessionWallWh;
    private double _sessionDcWh;
    private double _acRestVoltage; // Learned automatically on any 2/3/4/6-cell laptop

    // Auto-calibration state
    public bool IsAutoCalibrating { get; private set; }
    public int AutoCalibTargetSamples { get; } = 10;
    public int AutoCalibCollected { get; private set; }
    private double _autoSumDis;
    private double _autoSumPsys;
    public string AutoCalibMessage { get; private set; } = "Unplug the charger for 10 seconds and click Auto-Calibrate to match Raw PSYS/TSP against actual battery discharge.";

    public List<HistorySample> History { get; } = new(960);

    public void ResetStats()
    {
        _lastTs = null;
        _sumWall = 0;
        _countWall = 0;
        _minWall = double.PositiveInfinity;
        _maxWall = double.NegativeInfinity;
        _maxDcIn = double.NegativeInfinity;
        _maxSysDc = double.NegativeInfinity;
        _sessionWallWh = 0;
        _sessionDcWh = 0;
        _acRestVoltage = 0;
        History.Clear();
    }

    public void StartAutoCalibration()
    {
        IsAutoCalibrating = true;
        AutoCalibCollected = 0;
        _autoSumDis = 0;
        _autoSumPsys = 0;
        AutoCalibMessage = "Auto-calibrating... waiting for unplugged battery discharge + Raw PSYS/TSP > 0.5 W.";
    }

    public void CancelAutoCalibration()
    {
        IsAutoCalibrating = false;
        AutoCalibMessage = "Auto-calibration cancelled.";
    }

    public (PowerSnapshot Snapshot, double? NewMultiplier) Process(RawHardwareReading raw, AppConfig cfg)
    {
        bool useFallback = !(raw.HasPsysSensor && raw.RawPsysWatts > 0.05);
        double systemDc = useFallback
            ? (raw.CpuPackageWatts + raw.GpuPowerWatts + cfg.FallbackOverheadWatts)
            : (raw.RawPsysWatts * cfg.CalibrationMultiplier);

        double cpuPlusGpu = raw.CpuPackageWatts + raw.GpuPowerWatts;
        double overhead = Math.Max(0, systemDc - cpuPlusGpu);

        double chargerDcIn;
        double wallAc;
        double batNet; // +charging, -discharging
        bool ecSignFlip = false;
        PowerModeState mode;
        string modeLabel;
        string modeDetail;

        if (raw.BatteryAvailable && !raw.PowerOnline)
        {
            mode = PowerModeState.OnBattery;
            modeLabel = "On Battery";
            modeDetail = raw.DischargeRateWatts > 0
                ? $"Battery supplying {raw.DischargeRateWatts:F1} W"
                : "Running on battery";
            chargerDcIn = 0;
            wallAc = 0;
            batNet = raw.DischargeRateWatts > 0 ? -raw.DischargeRateWatts : -systemDc;
            // On battery, if fallback was used and actual discharge rate is known, prefer exact discharge
            if (useFallback && raw.DischargeRateWatts > 1)
                systemDc = raw.DischargeRateWatts;
        }
        else if (raw.BatteryAvailable)
        {
            // Adaptively learn AC resting battery voltage so sag/sign-flip detection works on ANY 2/3/4/6-cell laptop!
            bool hasChargerCap = cfg.ChargerRatingWatts > 10;
            bool overCharger = hasChargerCap && systemDc > (cfg.ChargerRatingWatts + 1.0);

            if (raw.PowerOnline && raw.BatteryVoltageVolts > 3.0 && !raw.BatteryDischarging && !overCharger)
            {
                if (_acRestVoltage <= 0.1 || raw.BatteryVoltageVolts > _acRestVoltage)
                    _acRestVoltage = raw.BatteryVoltageVolts;
                else if (raw.ChargeRateWatts <= 0.5 && raw.BatteryVoltageVolts > _acRestVoltage - 0.25)
                    _acRestVoltage = _acRestVoltage * 0.96 + raw.BatteryVoltageVolts * 0.04;
            }

            // Compute cell-aware voltage sag threshold (~0.11 V/cell drop below learned AC rest voltage)
            bool sagOnAc;
            bool voltageOkForCharge;
            if (cfg.AutoVoltageThresholds || cfg.AssistVoltageThreshold <= 0)
            {
                int estCells = _acRestVoltage > 0 ? Math.Max(2, (int)Math.Round(_acRestVoltage / 4.2)) : 4;
                double sagDrop = Math.Max(0.35, estCells * 0.11);
                sagOnAc = _acRestVoltage > 3.0 && raw.BatteryVoltageVolts > 0 && raw.BatteryVoltageVolts < (_acRestVoltage - sagDrop);
                voltageOkForCharge = !sagOnAc;
            }
            else
            {
                sagOnAc = raw.BatteryVoltageVolts > 0 && raw.BatteryVoltageVolts < cfg.AssistVoltageThreshold;
                voltageOkForCharge = cfg.ChargingVoltageThreshold <= 0 || raw.BatteryVoltageVolts >= cfg.ChargingVoltageThreshold;
            }

            bool looksLikeSignFlip =
                (raw.ChargeRateWatts > 0.5 && sagOnAc) ||
                (raw.ChargeRateWatts > 0.5 && raw.BatteryPercent >= 99.5);

            if (looksLikeSignFlip || overCharger || sagOnAc)
            {
                ecSignFlip = looksLikeSignFlip;
                mode = PowerModeState.BatteryAssist;
                modeLabel = "Battery Assist";
                var estAssist = hasChargerCap ? Math.Max(0, systemDc - cfg.ChargerRatingWatts) : 0;
                modeDetail = ecSignFlip
                    ? $"EC sign-flip detected (V={raw.BatteryVoltageVolts:F2} V, raw Chg=+{raw.ChargeRateWatts:F1} W)"
                    : (hasChargerCap
                        ? $"System exceeds {cfg.ChargerRatingWatts:F0} W brick (+{estAssist:F1} W from battery)"
                        : $"Battery voltage sag on AC ({raw.BatteryVoltageVolts:F2} V vs {_acRestVoltage:F2} V rest)");
                chargerDcIn = hasChargerCap ? Math.Min(systemDc, cfg.ChargerRatingWatts) : systemDc;
                batNet = ecSignFlip && raw.ChargeRateWatts > 0 ? -raw.ChargeRateWatts : -estAssist;
                wallAc = chargerDcIn / cfg.BrickEfficiency;
            }
            else if (raw.ChargeRateWatts > 0.2 && voltageOkForCharge && raw.BatteryPercent < 99.9)
            {
                mode = PowerModeState.Charging;
                modeLabel = "Charging";
                modeDetail = $"Charging +{raw.ChargeRateWatts:F1} W at {raw.BatteryVoltageVolts:F2} V";
                chargerDcIn = systemDc + raw.ChargeRateWatts;
                batNet = raw.ChargeRateWatts;
                wallAc = chargerDcIn / cfg.BrickEfficiency;
            }
            else
            {
                mode = PowerModeState.AcNormal;
                modeLabel = "AC Normal";
                modeDetail = hasChargerCap ? $"Powered by {cfg.ChargerRatingWatts:F0} W adapter" : "Powered by AC adapter";
                chargerDcIn = systemDc;
                batNet = 0;
                wallAc = chargerDcIn / cfg.BrickEfficiency;
            }
        }
        else
        {
            mode = PowerModeState.Unknown;
            modeLabel = "AC / No Battery";
            modeDetail = "Battery WMI not detected";
            chargerDcIn = systemDc;
            batNet = 0;
            wallAc = chargerDcIn / cfg.BrickEfficiency;
        }

        // Auto-calibration sampling
        double? newMultiplier = null;
        if (IsAutoCalibrating)
        {
            if (raw.BatteryAvailable && !raw.PowerOnline && raw.DischargeRateWatts > 5.0 && raw.HasPsysSensor && raw.RawPsysWatts > 0.5)
            {
                _autoSumDis += raw.DischargeRateWatts;
                _autoSumPsys += raw.RawPsysWatts;
                AutoCalibCollected++;
                var liveEst = _autoSumDis / _autoSumPsys;
                AutoCalibMessage = $"Sampling {AutoCalibCollected}/{AutoCalibTargetSamples}... live estimate: {liveEst:F3}× (Bat {raw.DischargeRateWatts:F1} W / PSYS {raw.RawPsysWatts:F2} W)";
                if (AutoCalibCollected >= AutoCalibTargetSamples)
                {
                    newMultiplier = Math.Round(liveEst, 2);
                    IsAutoCalibrating = false;
                    AutoCalibMessage = $"Calibrated! New multiplier = {newMultiplier:F2}× (from {AutoCalibTargetSamples} battery samples). Saved.";
                }
            }
            else if (!raw.HasPsysSensor || raw.RawPsysWatts <= 0.5)
            {
                AutoCalibMessage = "Waiting for Raw PSYS/TSP > 0.5 W (is PawnIO driver installed?)";
            }
            else if (raw.PowerOnline)
            {
                AutoCalibMessage = $"Please unplug charger ({AutoCalibCollected}/{AutoCalibTargetSamples} collected)";
            }
            else
            {
                AutoCalibMessage = $"Waiting for battery discharge > 5 W (currently {raw.DischargeRateWatts:F1} W)";
            }
        }

        // Accumulate session stats
        if (_lastTs.HasValue)
        {
            var dtSec = (raw.Timestamp - _lastTs.Value).TotalSeconds;
            if (dtSec > 0 && dtSec < 15)
            {
                _sessionWallWh += wallAc * (dtSec / 3600.0);
                _sessionDcWh += systemDc * (dtSec / 3600.0);
            }
        }
        _lastTs = raw.Timestamp;

        _sumWall += wallAc;
        _countWall++;
        if (wallAc < _minWall) _minWall = wallAc;
        if (wallAc > _maxWall) _maxWall = wallAc;
        if (chargerDcIn > _maxDcIn) _maxDcIn = chargerDcIn;
        if (systemDc > _maxSysDc) _maxSysDc = systemDc;

        History.Add(new HistorySample
        {
            Timestamp = raw.Timestamp,
            WallAcWatts = wallAc,
            ChargerDcInWatts = chargerDcIn,
            SystemDcWatts = systemDc,
            CpuPlusGpuWatts = cpuPlusGpu,
            RawPsysWatts = raw.RawPsysWatts,
            BatteryRateWatts = batNet
        });
        if (History.Count > 920) History.RemoveAt(0);

        var snap = new PowerSnapshot
        {
            Timestamp = raw.Timestamp,
            Mode = mode,
            ModeLabel = modeLabel,
            ModeDetail = modeDetail,
            WallAcWatts = wallAc,
            ChargerDcInWatts = chargerDcIn,
            SystemDcWatts = systemDc,
            RawPsysWatts = raw.RawPsysWatts,
            PsysSensorName = raw.PsysSensorName,
            IsFallbackEstimate = useFallback,
            CpuPackageWatts = raw.CpuPackageWatts,
            GpuPowerWatts = raw.GpuPowerWatts,
            CpuPlusGpuWatts = cpuPlusGpu,
            OverheadWatts = overhead,
            BatteryNetWatts = batNet,
            BatteryVoltageVolts = raw.BatteryVoltageVolts,
            BatteryPercent = raw.BatteryPercent,
            BatteryRemainingWh = raw.BatteryRemainingWh,
            PowerOnline = raw.PowerOnline,
            PawnIoInstalled = raw.PawnIoInstalled,
            EcSignFlipDetected = ecSignFlip,
            PeakWallWatts = _maxWall == double.NegativeInfinity ? 0 : _maxWall,
            AvgWallWatts = _countWall == 0 ? 0 : _sumWall / _countWall,
            MinWallWatts = _minWall == double.PositiveInfinity ? 0 : _minWall,
            PeakDcInWatts = _maxDcIn == double.NegativeInfinity ? 0 : _maxDcIn,
            PeakSystemDcWatts = _maxSysDc == double.NegativeInfinity ? 0 : _maxSysDc,
            SessionWallWh = _sessionWallWh,
            SessionDcWh = _sessionDcWh
        };

        return (snap, newMultiplier);
    }
}
