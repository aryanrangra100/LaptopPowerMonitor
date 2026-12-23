using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace LaptopPowerMonitor.Services;

public static class ThemeManager
{
    private const int DWMWA_USE_IMMUTABLE_DARK_MODE = 20;
    private static Func<string>? _modeGetter;
    private static bool _listening;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public static bool IsCurrentlyDark { get; private set; } = true;
    public static event Action? ThemeChanged;

    public static bool IsSystemDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var val = key?.GetValue("AppsUseLightTheme");
            if (val is int i) return i == 0;
        }
        catch { }
        return true;
    }

    public static void Apply(string mode)
    {
        var dark = mode switch
        {
            "Light" => false,
            "Dark" => true,
            _ => IsSystemDark()
        };

        IsCurrentlyDark = dark;
        var uri = new Uri(dark ? "Themes/DarkTheme.xaml" : "Themes/LightTheme.xaml", UriKind.Relative);
        var dict = new ResourceDictionary { Source = uri };

        var merged = Application.Current.Resources.MergedDictionaries;
        if (merged.Count > 0) merged[0] = dict;
        else merged.Add(dict);

        foreach (Window win in Application.Current.Windows)
        {
            ApplyTitleBarTheme(win, dark);
        }

        ThemeChanged?.Invoke();
    }

    public static void ApplyTitleBarTheme(Window window, bool dark)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            int val = dark ? 1 : 0;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMUTABLE_DARK_MODE, ref val, sizeof(int));
        }
        catch { }
    }

    public static void StartListening(Func<string> modeGetter)
    {
        _modeGetter = modeGetter;
        if (_listening) return;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        _listening = true;
    }

    public static void StopListening()
    {
        if (!_listening) return;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        _listening = false;
    }

    private static void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category == UserPreferenceCategory.General && _modeGetter != null)
        {
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                if (_modeGetter() == "System")
                    Apply("System");
            });
        }
    }
}
