using System.IO;
using System.Windows;
using LaptopPowerMonitor.Models;
using LaptopPowerMonitor.Services;

namespace LaptopPowerMonitor;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Any(a => a.Equals("--dump-sensors", StringComparison.OrdinalIgnoreCase)))
        {
            RunSensorDump();
            Shutdown(0);
            return;
        }

        var config = AppConfig.Load();
        ThemeManager.Apply(config.ThemeMode);
        ThemeManager.StartListening(() => config.ThemeMode);

        var mainWindow = new MainWindow(config);
        MainWindow = mainWindow;
        mainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        ThemeManager.StopListening();
        base.OnExit(e);
    }

    private static void RunSensorDump()
    {
        try
        {
            using var svc = new SensorService();
            var lines = svc.DumpDiagnostics();
            var outPath = Path.Combine(AppContext.BaseDirectory, "sensor_dump.txt");
            File.WriteAllLines(outPath, lines);
        }
        catch (Exception ex)
        {
            var outPath = Path.Combine(Path.GetTempPath(), "lpm_sensor_dump_error.txt");
            File.WriteAllText(outPath, ex.ToString());
        }
    }
}
