using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using LaptopPowerMonitor.Models;
using LaptopPowerMonitor.Services;

namespace LaptopPowerMonitor;

public partial class OsdWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_LAYERED = 0x80000;
    private const int WS_EX_TRANSPARENT = 0x20;
    private const int WS_EX_TOOLWINDOW = 0x80;

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int newStyle);

    private readonly AppConfig _config;
    private PowerSnapshot? _lastSnap;
    private FpsSnapshot _lastFps;

    public OsdWindow(AppConfig config)
    {
        _config = config;
        InitializeComponent();
        Left = _config.OsdLeft;
        Top = _config.OsdTop;
        SourceInitialized += (_, _) => ApplyWindowStyles();
        ApplyAppearance();
    }

    public void ApplyWindowStyles()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
        exStyle |= WS_EX_LAYERED | WS_EX_TOOLWINDOW; // hide from Alt-Tab
        if (_config.OsdClickThrough)
            exStyle |= WS_EX_TRANSPARENT;
        else
            exStyle &= ~WS_EX_TRANSPARENT;
        SetWindowLong(hwnd, GWL_EXSTYLE, exStyle);
    }

    public void ApplyAppearance()
    {
        var bg = ParseColor(_config.OsdBgColor, Color.FromRgb(20, 20, 20));
        bg.A = (byte)Math.Round(Math.Clamp(_config.OsdBgOpacity, 0, 1) * 255);
        OsdBorder.Background = new SolidColorBrush(bg);

        OsdPanel.Orientation = _config.OsdHorizontal ? Orientation.Horizontal : Orientation.Vertical;
        OsdBorder.Padding = _config.OsdHorizontal ? new Thickness(12, 6, 12, 6) : new Thickness(12, 8, 12, 8);
        ApplyWindowStyles();
        RenderMetrics();
    }

    public void UpdateData(PowerSnapshot snap, FpsSnapshot fps)
    {
        _lastSnap = snap;
        _lastFps = fps;
        RenderMetrics();
    }

    public void ResetPosition()
    {
        Left = 24;
        Top = 24;
        _config.OsdLeft = 24;
        _config.OsdTop = 24;
        _config.Save();
    }

    public static Color ParseColor(string hex, Color fallback)
    {
        try
        {
            if (ColorConverter.ConvertFromString(hex) is Color c)
                return c;
        }
        catch { }
        return fallback;
    }

    private void RenderMetrics()
    {
        OsdPanel.Children.Clear();
        var textCol = ParseColor(_config.OsdTextColor, Colors.White);
        textCol.A = (byte)Math.Round(Math.Clamp(_config.OsdTextOpacity, 0.2, 1) * 255);
        var textBrush = new SolidColorBrush(textCol);

        var items = new List<string>();
        if (_config.OsdShowFps)
        {
            if (_lastFps.IsAvailable && _lastFps.Fps > 0.1)
                items.Add(_config.OsdShowOnePctLow
                    ? $"FPS {_lastFps.Fps:F0} (1% {_lastFps.OnePctLowFps:F0})"
                    : $"FPS {_lastFps.Fps:F0}");
            else
                items.Add(_lastFps.IsAvailable ? "FPS —" : "FPS N/A");
        }

        if (_lastSnap != null)
        {
            if (_config.OsdShowSystemDc) items.Add($"SYS {_lastSnap.SystemDcWatts:F1} W");
            if (_config.OsdShowChargerDc) items.Add($"DC-IN {_lastSnap.ChargerDcInWatts:F1} W");
            if (_config.OsdShowWallAc) items.Add($"WALL {_lastSnap.WallAcWatts:F1} W");
            if (_config.OsdShowCpu) items.Add($"CPU {_lastSnap.CpuPackageWatts:F1} W");
            if (_config.OsdShowGpu) items.Add($"GPU {_lastSnap.GpuPowerWatts:F1} W");
            if (_config.OsdShowBattery)
            {
                var sign = _lastSnap.BatteryNetWatts > 0.05 ? "+" : "";
                items.Add($"BAT {sign}{_lastSnap.BatteryNetWatts:F1} W ({_lastSnap.BatteryPercent:F0}%)");
            }
        }

        if (items.Count == 0) items.Add("OSD (no metrics selected)");

        var mono = new FontFamily("Cascadia Mono, Consolas, Courier New");
        for (int i = 0; i < items.Count; i++)
        {
            var tb = new TextBlock
            {
                Text = items[i],
                FontFamily = mono,
                FontSize = _config.OsdFontSize,
                FontWeight = FontWeights.SemiBold,
                Foreground = textBrush,
                Margin = _config.OsdHorizontal
                    ? new Thickness(0, 0, i < items.Count - 1 ? 14 : 0, 0)
                    : new Thickness(0, 0, 0, i < items.Count - 1 ? 3 : 0)
            };
            OsdPanel.Children.Add(tb);
        }
    }

    private void Osd_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_config.OsdClickThrough) return;
        try { DragMove(); } catch { }
    }

    private void Osd_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _config.OsdLeft = Left;
        _config.OsdTop = Top;
        _config.Save();
    }
}
