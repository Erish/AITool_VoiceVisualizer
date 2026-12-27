using Microsoft.UI.Xaml;

namespace AITool.VoiceVisualizer;

public static class StartupLog
{
    public static void Write(string step)
    {
        try
        {
            var logPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AITool.VoiceVisualizer", "crash.log");
            Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
            File.AppendAllText(logPath, $"{DateTimeOffset.Now:u} step: {step}\n");
        }
        catch { }
    }
}

public sealed partial class App : Application
{
    public App()
    {
        StartupLog.Write("App ctor start");
        InitializeComponent();
        StartupLog.Write("InitializeComponent done");

        UnhandledException += (_, e) =>
        {
            try
            {
                var logPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "AITool.VoiceVisualizer", "crash.log");
                Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
                File.AppendAllText(logPath,
                    $"{DateTimeOffset.Now:u} {e.Exception}\n\n");
            }
            catch
            {
                // Logging must never crash the app itself.
            }
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        StartupLog.Write("OnLaunched");
        var window = new MainWindow();
        StartupLog.Write("MainWindow created");
        window.Activate();
        StartupLog.Write("Window activated");
    }
}
