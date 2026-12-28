namespace AnleOrchardWallpaper;

internal static class Program
{
    private const string MutexName = @"Local\AnleOrchardWallpaper.Host.v1";

    [STAThread]
    private static void Main()
    {
        using var mutex = new Mutex(true, MutexName, out bool createdNew);
        if (!createdNew)
        {
            MessageBox.Show(
                "安乐果园桌面壁纸已经在运行中，请在右下角系统托盘查看。",
                "安乐果园桌面壁纸",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        ApplicationConfiguration.Initialize();
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.Run(new TrayApplicationContext());
    }
}
