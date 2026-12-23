using System.IO;
using System.Windows;

namespace SignalTV;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
#if DINBOX_STANDALONE
        // Setup waits for this hidden process. Bound even a hung native library or UI thread.
        if (e.Args is ["--check-bundle"])
            _ = Task.Delay(TimeSpan.FromSeconds(125)).ContinueWith(_ => Environment.Exit(16), TaskScheduler.Default);
#endif
        if (e.Args is not ["--check-bundle"])
        {
            try { ProtectedSettings.Migrate(Path.GetDirectoryName(ViewingPreferences.LocalFile)!); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                MessageBox.Show("Dinbox TV couldn't open or protect your settings. Close other copies, check that you're using the original Windows account and try again. Your device ID has not been reset.",
                    "Dinbox TV", MessageBoxButton.OK, MessageBoxImage.Warning);
                Shutdown(1);
                return;
            }
        }
        new MainWindow().Show();
    }
}
