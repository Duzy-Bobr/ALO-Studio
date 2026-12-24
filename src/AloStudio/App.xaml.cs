using System.Windows;
using System.Windows.Threading;

namespace AloStudio;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;
        if (e.Args.Length >= 3 && e.Args[0] == "--snap") SnapLog = e.Args[2] + ".log";
        MainWindow win;
        try { win = new MainWindow(); }
        catch (Exception ex)
        {
            if (SnapLog != null) { System.IO.File.AppendAllText(SnapLog, ex.ToString()); Shutdown(4); return; }
            MessageBox.Show(ex.ToString(), "EaW ALO Studio failed to start", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(4);
            return;
        }
        // --snap <model.alo> <out.png> [script]   renders the window to a PNG and exits (used for testing)
        if (SnapLog != null)
        {
            void Trace(string s) => System.IO.File.AppendAllText(SnapLog!, $"{DateTime.Now:HH:mm:ss.fff} {s}{Environment.NewLine}");
            Trace("show");
            win.Show();
            Trace("open");
            win.OpenFile(e.Args[1]);
            Trace("script");
            if (e.Args.Length >= 4) win.RunTestScript(e.Args[3]);
            Trace("queued");
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                Trace("render");
                win.UpdateLayout();
                var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)win.ActualWidth, (int)win.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                bmp.Render(win);
                var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                using (var fs = System.IO.File.Create(e.Args[2])) enc.Save(fs);
                Trace("done");
                win.ForceClose();
            };
            timer.Start();
            return;
        }
        win.Show();
        if (e.Args.Length > 0) win.OpenFile(e.Args[0]);
    }

    public static string? SnapLog;

    void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        if (SnapLog != null)
        {
            System.IO.File.AppendAllText(SnapLog, e.Exception + Environment.NewLine);
            e.Handled = true;
            Shutdown(3);
            return;
        }
        MessageBox.Show(MainWindow, e.Exception.Message + "\n\n" + e.Exception.GetType().Name, "EaW ALO Studio", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
