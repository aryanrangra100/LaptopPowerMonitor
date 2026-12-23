using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LaptopPowerMonitor.Models;
using LaptopPowerMonitor.Services;

namespace LaptopPowerMonitor;

public partial class MainWindow : Window
{
    private readonly AppConfig _config;
    private readonly SensorService _sensors;
    private readonly PowerCalculator _calc = new();
    private readonly CsvLogger _csv = new();
    private readonly DispatcherTimer _timer = new();
    private readonly Dictionary<string, PowerSensorRow> _sensorMap = new();
    private readonly ObservableCollection<PowerSensorRow> _sensorRows = new();
    private readonly ICollectionView _sensorView;
    private PowerSnapshot? _lastSnapshot;
    private RawHardwareReading? _lastRaw;
    private bool _initializing = true;
    private bool _pollBusy;

    public MainWindow(AppConfig config)
    {
        _config = config;
        InitializeComponent();

        _sensors = new SensorService();
        _sensorView = CollectionViewSource.GetDefaultView(_sensorRows);
        _sensorView.Filter = FilterSensorRow;
        SensorsGrid.ItemsSource = _sensorView;

        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
        ThemeManager.ThemeChanged += OnThemeChanged;

        // Restore saved preferences into UI
        ApplyConfigToControls();

        _timer.Interval = TimeSpan.FromMilliseconds(_config.PollIntervalMs);
        _timer.Tick += async (_, _) => await PollOnceAsync();
        _initializing = false;
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        ThemeManager.ApplyTitleBarTheme(this, ThemeManager.IsCurrentlyDark);
        DiagConfigPath.Text = $"Config: {AppConfig.GetConfigPath()}";
        _ = PollOnceAsync();
        _timer.Start();
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        _timer.Stop();
        ThemeManager.ThemeChanged -= OnThemeChanged;
        _csv.Dispose();
        _sensors.Dispose();
    }

    private void OnThemeChanged()
    {
        Dispatcher.BeginInvoke(() =>
        {
            ThemeManager.ApplyTitleBarTheme(this, ThemeManager.IsCurrentlyDark);
            NavThemeSubtext.Text = $"Theme: {_config.ThemeMode}";
            RedrawGraphs();
            if (_lastSnapshot != null) ApplyModeBadge(_lastSnapshot.Mode);
        });
    }

    private void ApplyConfigToControls()
    {
        Topmost = _config.AlwaysOnTop;
        BtnPinTop.IsChecked = _config.AlwaysOnTop;
        SetAlwaysOnTop.IsChecked = _config.AlwaysOnTop;

        QuickMultBox.Text = _config.CalibrationMultiplier.ToString("F2", CultureInfo.InvariantCulture);
        CalMultInput.Text = _config.CalibrationMultiplier.ToString("F2", CultureInfo.InvariantCulture);
        NavMultBadge.Text = $"{_config.CalibrationMultiplier:F2}×";
        SetChargerW.Text = _config.ChargerRatingWatts.ToString("F0", CultureInfo.InvariantCulture);
        SetBrickEff.Text = _config.BrickEfficiency.ToString("F2", CultureInfo.InvariantCulture);
        SetPollMs.Text = _config.PollIntervalMs.ToString(CultureInfo.InvariantCulture);
        SetAutoVoltage.IsChecked = _config.AutoVoltageThresholds;
        SetAssistV.Text = _config.AssistVoltageThreshold.ToString("F1", CultureInfo.InvariantCulture);
        SetChargeV.Text = _config.ChargingVoltageThreshold.ToString("F1", CultureInfo.InvariantCulture);

        TglWall.IsChecked = _config.ShowWallSeries;
        TglCharger.IsChecked = _config.ShowChargerSeries;
        TglSystem.IsChecked = _config.ShowSystemSeries;
        TglCpuGpu.IsChecked = _config.ShowCpuGpuSeries;

        Win60.IsChecked = _config.GraphWindowSeconds == 60;
        Win300.IsChecked = _config.GraphWindowSeconds == 300;
        Win900.IsChecked = _config.GraphWindowSeconds == 900;

        foreach (ComboBoxItem item in ThemeCombo.Items)
        {
            if (item.Tag?.ToString() == _config.ThemeMode)
            {
                ThemeCombo.SelectedItem = item;
                break;
            }
        }
        NavThemeSubtext.Text = $"Theme: {_config.ThemeMode}";
    }

    private async Task PollOnceAsync()
    {
        if (_pollBusy) return;
        _pollBusy = true;
        try
        {
            var raw = await Task.Run(() => _sensors.Read());
            _lastRaw = raw;
            var (snap, newMult) = _calc.Process(raw, _config);
            _lastSnapshot = snap;

            if (newMult.HasValue)
            {
                _config.CalibrationMultiplier = newMult.Value;
                _config.Save();
                QuickMultBox.Text = newMult.Value.ToString("F2", CultureInfo.InvariantCulture);
                CalMultInput.Text = newMult.Value.ToString("F2", CultureInfo.InvariantCulture);
                CalFeedback.Text = $"Auto-calibrated and saved: {newMult.Value:F2}×";
            }

            if (_csv.IsLogging)
                _csv.WriteRow(snap, _config.CalibrationMultiplier);

            UpdateSensorTable(raw, snap);
            UpdateUi(raw, snap);
        }
        catch (Exception ex)
        {
            OverviewSubtitle.Text = $"Sensor read error: {ex.Message}";
        }
        finally
        {
            _pollBusy = false;
        }
    }

    private void UpdateSensorTable(RawHardwareReading raw, PowerSnapshot snap)
    {
        // Derived headline rows first
        UpsertSensor("drv:wall_ac", "Est. Wall AC Input", "Derived (Charger ÷ Brick Eff.)", "Derived", "W", snap.WallAcWatts, false, snap.Timestamp);
        UpsertSensor("drv:charger_dc", "Charger DC-In", "Derived (System + Real Charge)", "Derived", "W", snap.ChargerDcInWatts, false, snap.Timestamp);
        UpsertSensor("drv:system_dc", "Total System DC (Calibrated)", $"Derived (PSYS × {_config.CalibrationMultiplier:F2})", "Derived", "W", snap.SystemDcWatts, false, snap.Timestamp);
        UpsertSensor("drv:overhead", "Overhead (RAM/Screen/Fans/SSD/VRM)", "Derived (System − CPU − GPU)", "Derived", "W", snap.OverheadWatts, false, snap.Timestamp);
        UpsertSensor("drv:cpu_gpu", "CPU + GPU Combined", "Derived", "Derived", "W", snap.CpuPlusGpuWatts, false, snap.Timestamp);

        foreach (var s in raw.Sensors)
        {
            UpsertSensor(s.Key, s.Name, s.Hardware, s.Category, s.Unit, s.Value, s.IsPsys, raw.Timestamp);
        }

        SensorCountLabel.Text = $"{_sensorView.Cast<object>().Count()} / {_sensorRows.Count} sensors";
        NavSensorsValue.Text = $"{_sensorRows.Count} sensors";
    }

    private void UpsertSensor(string key, string name, string hw, string cat, string unit, double val, bool isPsys, DateTime ts)
    {
        if (!_sensorMap.TryGetValue(key, out var row))
        {
            row = new PowerSensorRow
            {
                Key = key,
                Name = name,
                Hardware = hw,
                Category = cat,
                Unit = unit,
                IsDerived = cat == "Derived",
                IsPsys = isPsys
            };
            _sensorMap[key] = row;
            _sensorRows.Add(row);
        }
        else if (cat == "Derived")
        {
            row.Hardware = hw;
        }
        row.PushValue(ts, val);
    }

    private void UpdateUi(RawHardwareReading raw, PowerSnapshot snap)
    {
        SidebarModelText.Text = raw.SystemModel;
        OverviewSubtitle.Text = $"{raw.SystemModel}  ·  {raw.CpuName}  ·  {raw.GpuName}";

        // Sidebar
        NavWallValue.Text = snap.Mode == PowerModeState.OnBattery
            ? $"Bat {Math.Abs(snap.BatteryNetWatts):F1} W"
            : $"{snap.WallAcWatts:F1} W Wall";
        NavModeText.Text = snap.ModeLabel;
        NavCpuGpuText.Text = $"CPU {snap.CpuPackageWatts:F0}W · GPU {snap.GpuPowerWatts:F0}W";
        NavMultBadge.Text = $"{_config.CalibrationMultiplier:F2}×";
        NavPsysText.Text = snap.IsFallbackEstimate ? "PSYS: missing" : $"Raw: {snap.RawPsysWatts:F2} W";

        PawnIoBanner.Visibility = raw.PawnIoInstalled ? Visibility.Collapsed : Visibility.Visible;
        FallbackBadge.Visibility = snap.IsFallbackEstimate ? Visibility.Visible : Visibility.Collapsed;

        // Overview KPIs
        KpiWall.Text = snap.Mode == PowerModeState.OnBattery ? "0.0 W" : $"{snap.WallAcWatts:F1} W";
        KpiWallSub.Text = snap.Mode == PowerModeState.OnBattery
            ? "Unplugged (battery mode)"
            : $"÷ {_config.BrickEfficiency:F2} brick eff.";

        KpiCharger.Text = $"{snap.ChargerDcInWatts:F1} W";
        KpiChargerSub.Text = _config.ChargerRatingWatts > 10
            ? (snap.Mode == PowerModeState.BatteryAssist
                ? $"Capped at {_config.ChargerRatingWatts:F0} W brick"
                : $"{_config.ChargerRatingWatts:F0} W adapter limit")
            : "No brick limit set";

        KpiSystem.Text = $"{snap.SystemDcWatts:F1} W";
        KpiSystemSub.Text = snap.IsFallbackEstimate
            ? "Fallback: CPU + GPU + overhead"
            : $"Raw {snap.RawPsysWatts:F2} W × {_config.CalibrationMultiplier:F2}";

        ModeBadgeText.Text = snap.ModeLabel;
        ApplyModeBadge(snap.Mode);

        // Stats grid (dynamic GPU name for any laptop!)
        StatCpu.Text = $"{snap.CpuPackageWatts:F1} W";
        StatGpuLabel.Text = string.IsNullOrWhiteSpace(raw.GpuName) || raw.GpuName == "GPU"
            ? "Dedicated GPU"
            : raw.GpuName.Replace("NVIDIA GeForce ", "").Replace("AMD Radeon ", "Radeon ");
        StatGpu.Text = $"{snap.GpuPowerWatts:F1} W";
        StatOverhead.Text = $"{snap.OverheadWatts:F1} W";
        var batSign = snap.BatteryNetWatts > 0.05 ? "+" : "";
        StatBattery.Text = raw.BatteryAvailable
            ? $"{batSign}{snap.BatteryNetWatts:F1} W · {snap.BatteryVoltageVolts:F2} V ({snap.BatteryPercent:F0}%)"
            : "No battery";

        StatPeakWall.Text = $"{snap.PeakWallWatts:F1} W";
        StatAvgMin.Text = $"{snap.AvgWallWatts:F1} / {snap.MinWallWatts:F1} W";
        StatPeakDc.Text = $"{snap.PeakDcInWatts:F1} W";
        StatEnergy.Text = $"{snap.SessionWallWh:F3} Wh";

        // Inline calibration preview
        QuickMultPreview.Text = snap.IsFallbackEstimate
            ? "No PSYS/TSP sensor yet (fallback active)"
            : $"Raw {snap.RawPsysWatts:F2} W × {_config.CalibrationMultiplier:F2} = {snap.SystemDcWatts:F1} W";

        // Calibration tab
        CalRawPsys.Text = raw.HasPsysSensor ? $"{raw.RawPsysWatts:F3} W" : "Missing";
        CalPsysName.Text = raw.HasPsysSensor ? $"Sensor: {raw.PsysSensorName}" : "Install PawnIO for MSR 0x64D";
        CalCurrentMult.Text = $"{_config.CalibrationMultiplier:F2}×";
        CalResultSys.Text = $"{snap.SystemDcWatts:F1} W";
        CalCompareBat.Text = raw.BatteryAvailable && !raw.PowerOnline
            ? $"Actual battery draw: {raw.DischargeRateWatts:F1} W"
            : (raw.BatteryAvailable ? $"Battery: {snap.BatteryVoltageVolts:F2} V ({snap.BatteryPercent:F0}%)" : "No battery");

        AutoCalibProgress.Value = _calc.AutoCalibCollected;
        AutoCalibStatus.Text = _calc.AutoCalibMessage;
        BtnStartAutoCalib.IsEnabled = !_calc.IsAutoCalibrating;
        BtnCancelAutoCalib.IsEnabled = _calc.IsAutoCalibrating;

        // Diagnostics tab
        DiagPawnIoStatus.Text = raw.PawnIoInstalled
            ? "PawnIO Driver: Installed ✓"
            : "PawnIO Driver: Not detected (install from pawnio.eu for exact MSR 0x64D PSYS)";
        DiagPsysStatus.Text = raw.HasPsysSensor
            ? $"PSYS / TSP Sensor: {raw.PsysSensorName} ({raw.RawPsysWatts:F3} W raw)"
            : "PSYS / TSP Sensor: Not available right now";

        // Sparklines & graphs
        var wallCol = Application.Current.Resources["SeriesWallColor"] is Color wc ? wc : Color.FromRgb(76, 194, 255);
        var cgCol = Application.Current.Resources["SeriesCpuGpuColor"] is Color cc ? cc : Color.FromRgb(255, 183, 77);
        var recent = _calc.History.TakeLast(40).ToList();
        SparkWall.Update(recent.Select(s => s.WallAcWatts).ToList(), wallCol, 30);
        SparkCpuGpu.Update(recent.Select(s => s.CpuPlusGpuWatts).ToList(), cgCol, 20);

        RedrawGraphs();
    }

    private void RedrawGraphs()
    {
        MainGraph.UpdateMulti(
            _calc.History,
            _config.GraphWindowSeconds,
            _config.ChargerRatingWatts,
            _config.ShowWallSeries,
            _config.ShowChargerSeries,
            _config.ShowSystemSeries,
            _config.ShowCpuGpuSeries);

        if (SensorsGrid.SelectedItem is PowerSensorRow sel)
        {
            SelectedSensorTitle.Text = $"{sel.Name}  —  {sel.Hardware}  (Current: {sel.CurrentText} · Min: {sel.MinText} · Max: {sel.MaxText})";
            SensorDetailGraph.UpdateSingle(sel.History, _config.GraphWindowSeconds, sel.Name, sel.Unit);
        }
    }

    private void ApplyModeBadge(PowerModeState mode)
    {
        var (bgKey, fgKey) = mode switch
        {
            PowerModeState.Charging => ("StatusOkBg", "StatusOkFg"),
            PowerModeState.BatteryAssist => ("StatusDangerBg", "StatusDangerFg"),
            PowerModeState.OnBattery => ("StatusWarnBg", "StatusWarnFg"),
            _ => ("StatusInfoBg", "StatusInfoFg")
        };
        if (Application.Current.Resources[bgKey] is Brush bg) ModeBadge.Background = bg;
        if (Application.Current.Resources[fgKey] is Brush fg) ModeBadgeText.Foreground = fg;
    }

    // ---- Navigation ----
    private void Nav_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing || PageOverview == null) return;
        PageOverview.Visibility = NavOverview.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageSensors.Visibility = NavSensors.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageCalibration.Visibility = NavCalibration.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageSettings.Visibility = NavSettings.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        RedrawGraphs();
    }

    private void GoToCalibration_Click(object sender, RoutedEventArgs e) => NavCalibration.IsChecked = true;

    // ---- Graph controls ----
    private void GraphFilter_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _config.ShowWallSeries = TglWall.IsChecked == true;
        _config.ShowChargerSeries = TglCharger.IsChecked == true;
        _config.ShowSystemSeries = TglSystem.IsChecked == true;
        _config.ShowCpuGpuSeries = TglCpuGpu.IsChecked == true;
        _config.Save();
        RedrawGraphs();
    }

    private void WindowRange_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _config.GraphWindowSeconds = Win900.IsChecked == true ? 900 : (Win300.IsChecked == true ? 300 : 60);
        _config.Save();
        RedrawGraphs();
    }

    // ---- Sensor filtering ----
    private bool FilterSensorRow(object obj)
    {
        if (obj is not PowerSensorRow r) return false;
        var q = SensorSearchBox?.Text?.Trim() ?? "";
        var catItem = SensorCategoryFilter?.SelectedItem as ComboBoxItem;
        var cat = catItem?.Content?.ToString() ?? "All Categories";

        if (cat != "All Categories" && !r.Category.Equals(cat, StringComparison.OrdinalIgnoreCase))
            return false;
        if (!string.IsNullOrEmpty(q) &&
            !r.Name.Contains(q, StringComparison.OrdinalIgnoreCase) &&
            !r.Hardware.Contains(q, StringComparison.OrdinalIgnoreCase) &&
            !r.Category.Contains(q, StringComparison.OrdinalIgnoreCase))
            return false;
        return true;
    }

    private void SensorFilter_Changed(object sender, EventArgs e)
    {
        if (_initializing || _sensorView == null) return;
        _sensorView.Refresh();
        SensorCountLabel.Text = $"{_sensorView.Cast<object>().Count()} / {_sensorRows.Count} sensors";
    }

    private void SensorsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) => RedrawGraphs();

    // ---- Calibration ----
    private void ApplyMultiplier(string rawText, TextBlock? feedback = null)
    {
        if (double.TryParse(rawText, NumberStyles.Float, CultureInfo.InvariantCulture, out var m) && m >= 0.1 && m <= 50)
        {
            _config.CalibrationMultiplier = Math.Round(m, 3);
            _config.Save();
            QuickMultBox.Text = _config.CalibrationMultiplier.ToString("F2", CultureInfo.InvariantCulture);
            CalMultInput.Text = _config.CalibrationMultiplier.ToString("F2", CultureInfo.InvariantCulture);
            NavMultBadge.Text = $"{_config.CalibrationMultiplier:F2}×";
            if (feedback != null) feedback.Text = $"Saved multiplier {_config.CalibrationMultiplier:F2}×";
            if (_lastRaw != null) _ = PollOnceAsync();
        }
        else if (feedback != null)
        {
            feedback.Text = "Enter a valid number between 0.1 and 50.";
        }
    }

    private void ApplyQuickMult_Click(object sender, RoutedEventArgs e) => ApplyMultiplier(QuickMultBox.Text, CalFeedback);
    private void QuickMultBox_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) ApplyMultiplier(QuickMultBox.Text, CalFeedback); }
    private void ApplyCalMult_Click(object sender, RoutedEventArgs e) => ApplyMultiplier(CalMultInput.Text, CalFeedback);
    private void ResetMult533_Click(object sender, RoutedEventArgs e) => ApplyMultiplier("5.33", CalFeedback);
    private void ResetMult100_Click(object sender, RoutedEventArgs e) => ApplyMultiplier("1.00", CalFeedback);

    private void StartAutoCalib_Click(object sender, RoutedEventArgs e)
    {
        _calc.StartAutoCalibration();
        BtnStartAutoCalib.IsEnabled = false;
        BtnCancelAutoCalib.IsEnabled = true;
        AutoCalibStatus.Text = _calc.AutoCalibMessage;
    }

    private void CancelAutoCalib_Click(object sender, RoutedEventArgs e)
    {
        _calc.CancelAutoCalibration();
        BtnStartAutoCalib.IsEnabled = true;
        BtnCancelAutoCalib.IsEnabled = false;
        AutoCalibStatus.Text = _calc.AutoCalibMessage;
    }

    // ---- Overview quick actions ----
    private void ToggleCsvLog_Click(object sender, RoutedEventArgs e)
    {
        if (_csv.IsLogging)
        {
            _csv.Stop();
            BtnLogCsv.Content = "Log CSV";
        }
        else
        {
            var path = _csv.Start(_config.LastLogDirectory);
            BtnLogCsv.Content = "Stop CSV ●";
            OverviewSubtitle.Text = $"Logging to: {path}";
        }
    }

    private void ResetStats_Click(object sender, RoutedEventArgs e)
    {
        _calc.ResetStats();
        foreach (var r in _sensorRows) r.ResetStats();
        RedrawGraphs();
    }

    private void TogglePinTop_Click(object sender, RoutedEventArgs e)
    {
        _config.AlwaysOnTop = BtnPinTop.IsChecked == true;
        Topmost = _config.AlwaysOnTop;
        SetAlwaysOnTop.IsChecked = _config.AlwaysOnTop;
        _config.Save();
    }

    // ---- Settings ----
    private void ThemeCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        if (ThemeCombo.SelectedItem is ComboBoxItem item && item.Tag is string mode)
        {
            _config.ThemeMode = mode;
            _config.Save();
            ThemeManager.Apply(mode);
            NavThemeSubtext.Text = $"Theme: {mode}";
        }
    }

    private void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        if (double.TryParse(SetChargerW.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var cw))
            _config.ChargerRatingWatts = cw;
        if (double.TryParse(SetBrickEff.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var eff))
            _config.BrickEfficiency = eff;
        if (int.TryParse(SetPollMs.Text, out var ms))
            _config.PollIntervalMs = ms;
        if (double.TryParse(SetAssistV.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var av))
            _config.AssistVoltageThreshold = av;
        if (double.TryParse(SetChargeV.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var cv))
            _config.ChargingVoltageThreshold = cv;

        _config.AutoVoltageThresholds = SetAutoVoltage.IsChecked == true;
        _config.AlwaysOnTop = SetAlwaysOnTop.IsChecked == true;
        _config.Save();

        ApplyConfigToControls();
        _timer.Interval = TimeSpan.FromMilliseconds(_config.PollIntervalMs);
        SettingsFeedback.Text = "Settings saved ✓";
    }

    private void OpenPawnIoSite_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("https://pawnio.eu") { UseShellExecute = true }); } catch { }
    }

    private void OpenLogFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_config.LastLogDirectory);
            Process.Start(new ProcessStartInfo(_config.LastLogDirectory) { UseShellExecute = true });
        }
        catch { }
    }

    private void SaveSensorDump_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_config.LastLogDirectory);
            var outPath = Path.Combine(_config.LastLogDirectory, $"sensor_dump_{DateTime.Now:yyyyMMdd_HHmmss}.txt");
            File.WriteAllLines(outPath, _sensors.DumpDiagnostics());
            SettingsFeedback.Text = $"Saved dump to log folder ✓";
            Process.Start(new ProcessStartInfo(outPath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            SettingsFeedback.Text = $"Dump failed: {ex.Message}";
        }
    }
}
