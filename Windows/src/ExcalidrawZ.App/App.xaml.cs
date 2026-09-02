using Microsoft.UI.Xaml;

namespace ExcalidrawZ.App;

public partial class App : Application
{
    private Window? mainWindow;

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        string? startupDocumentPath = Environment.GetCommandLineArgs()
            .Skip(1)
            .FirstOrDefault(File.Exists);

        mainWindow = new MainWindow(startupDocumentPath);
        mainWindow.Activate();
    }
}
