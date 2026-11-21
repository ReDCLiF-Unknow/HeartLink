using System.Runtime.InteropServices;
using HeartLink.Hub.UI;

namespace HeartLink.Hub;

static class Program
{
    [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint ms);

    [STAThread]
    static void Main(string[] args)
    {
        using var mutex = new Mutex(true, @"Local\HeartLink.Hub", out bool first);
        if (!first)
        {
            MessageBox.Show("HeartLink is already running. Look for the heart in the system tray.", "HeartLink",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log.Write($"UI error: {e.Exception}");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write($"Fatal: {e.ExceptionObject}");

        timeBeginPeriod(1); // 1 ms timer resolution, so heartbeats land on time
        try
        {
            ApplicationConfiguration.Initialize();
            var config = AppConfig.Load();
            Log.Write($"HeartLink {Application.ProductVersion} starting");
            var engine = HubEngine.StartAsync(config).GetAwaiter().GetResult();
            bool minimized = config.StartMinimized || args.Contains("--minimized");
            using var form = new MainForm(engine, minimized);
            Application.Run(form);
            engine.DisposeAsync().AsTask().Wait(5000);
            Log.Write("HeartLink stopped");
        }
        finally
        {
            timeEndPeriod(1);
        }
    }
}
