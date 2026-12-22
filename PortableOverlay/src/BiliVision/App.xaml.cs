using Microsoft.UI.Xaml;

namespace BiliVision;

public partial class App : Application
{
    public static MainWindow? MainWin { get; private set; }
    public static string[] StartupArgs { get; private set; } = [];
    internal static void SetStartupArgs(string[] args) => StartupArgs = args;

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            AppLog.Error("App.UnhandledException", e.Message, e.Exception);
            // Keep the player alive on non-fatal UI exceptions instead of terminating the process
            e.Handled = true;
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        AppLog.Info("App", $"HDR Analyzer launch pid={Environment.ProcessId} OS={Environment.OSVersion.Version} args={StartupArgs.Length}");
        if (StartupArgs is ["--mf-selftest"])
        {
            // Offline packaged XAML and native MF attribute smoke test. No source is attached.
            int rc = 1;
            try
            {
                var settings = new Views.SettingsPage();
                var page = new Views.PlayerPage();
                var element = (Microsoft.UI.Xaml.Controls.MediaPlayerElement)page.FindName("MfVideoElement");
                var surface = (Controls.VideoView)page.FindName("VideoSurface");
                if (element == null || surface == null || surface.Engine != null) throw new InvalidOperationException("Expected cold video surface");
                using (var mf = new Player.WindowsMfPlayer(page.DispatcherQueue, element))
                {
                    mf.TraceSession("offline self-test only, no playback");
                    foreach (var value in new[] { "dvhe.05", "dvhe.08" })
                    {
                        var props = Player.MfAttributes.Video(1920, 1080, 24000, 1001, value);
                        var d = new Windows.Media.Core.VideoStreamDescriptor(props);
                        var result = Player.MfAttributes.ReadBack(d.EncodingProperties);
                        if (result != $"profile={value} NAL=62 order=1") throw new InvalidDataException(result);
                    }
                }
                var signal = new Player.MfSignalMonitor(new Player.MfTraceLog());
                bool ready = signal.StartAsync().GetAwaiter().GetResult();
                signal.StopAsync().GetAwaiter().GetResult();
                AppLog.Info("SelfTest", $"probe ready={ready} {signal.Summary}");
                if (!ready) throw new InvalidOperationException("ETW probe not ready");
                var testFrame=Player.HdrWindowCapture.GrabAsync(0, true).GetAwaiter().GetResult();
                if(Math.Abs(testFrame.Mean-150)>0.001 || Math.Abs(testFrame.Peak-320)>0.001 || testFrame.Percentile(.5)<79.9)
                    throw new InvalidDataException(testFrame.Summary);
                AppLog.Info("SelfTest", "PASS FP16 WARP " + testFrame.Summary);
                page.DetachForWindowClose()?.Dispose();
                if (settings.FindName("MfInspect") == null) throw new InvalidOperationException("Missing MF settings");
                AppLog.Info("SelfTest", "PASS XAML, isolated player, IMFMediaType 5/8, no playback");
                rc = 0;
            }
            catch (Exception ex) { AppLog.Error("SelfTest", "FAIL", ex); }
            AppLog.Flush(1000);
            Environment.Exit(rc);
            return;
        }
        MainWin = new MainWindow();
        MainWin.Activate();
        _ = InitializeStartupAsync();
    }

    private static async Task InitializeStartupAsync()
    {
        await AppServices.RefreshUserAsync();

        if (StartupArgs.Length == 0 || MainWin is null) return;

        for (int i = 0; i < StartupArgs.Length; i++)
        {
            string arg = StartupArgs[i];
            if (string.Equals(arg, "--page", StringComparison.OrdinalIgnoreCase) && i + 1 < StartupArgs.Length)
            {
                string page = StartupArgs[i + 1].ToLowerInvariant();
                MainWin.DispatcherQueue.TryEnqueue(() =>
                {
                    MainWin.NavigateToNavTag(page);
                });
                return;
            }
            if (arg.StartsWith("BV", StringComparison.OrdinalIgnoreCase) && arg.Length >= 10)
            {
                MainWin.DispatcherQueue.TryEnqueue(() =>
                {
                    MainWin.NavigateToPlayer(new PlayerNavigationArgs { Bvid = arg, Title = arg });
                });
                return;
            }
        }
    }
}

public static class Program
{
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBoxW(nint owner, string text, string caption, uint flags);

    [STAThread]
    public static void Main(string[] args)
    {
        try { Core.PortableStorage.EnsureWritable(); }
        catch (Exception)
        {
            if (args is not ["--mf-selftest"])
                MessageBoxW(0, "无法写入程序目录下的 Data 文件夹。请将整个绿色版解压到有写入权限的目录后重试。", "BiliVision HDR Analyzer 绿色版", 0x10);
            Environment.ExitCode = 3;
            return;
        }

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            AppLog.Error("AppDomain", "Fatal unhandled exception", e.ExceptionObject as Exception);
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            AppLog.Error("TaskScheduler", "Unobserved task exception", e.Exception);
        };

        App.SetStartupArgs(args);

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(_ =>
        {
            var context = new Microsoft.UI.Dispatching.DispatcherQueueSynchronizationContext(
                Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            new App();
        });
        App.MainWin?.WaitForShutdownCleanup(1500);
        AppLog.Flush(200);
        Environment.Exit(0);
    }
}
