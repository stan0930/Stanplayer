using System.IO;
using System.Windows;

namespace Play;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var window = new MainWindow();
        MainWindow = window;
        if (e.Args.FirstOrDefault(File.Exists) is string path)
        {
            window.Loaded += OpenStartupVideo;

            void OpenStartupVideo(object sender, RoutedEventArgs args)
            {
                window.Loaded -= OpenStartupVideo;
                window.OpenVideo(Path.GetFullPath(path));
            }
        }
        window.Show();
    }
}
