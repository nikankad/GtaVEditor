using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using SaveEditor.GtaV;

namespace SaveEditor.App;

public partial class App : Application
{
    /// <summary>GTA V on this PC: its save folders and the imported decryption key.</summary>
    public static GtaVGame Game { get; } = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        // A damaged or deliberately malformed save can still trip an error the pages don't expect. Report it and keep
        // the window open instead of letting the process die (and take any unsaved edits with it). Nothing is written
        // to disk here: the save on disk only changes when the user chooses Save.
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += (_, args) => args.SetObserved();
        base.OnStartup(e);
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // Out of memory and similar failures leave the process in an unknown state; let those end it.
        if (e.Exception is OutOfMemoryException or StackOverflowException or AccessViolationException) return;
        e.Handled = true;
        var owner = Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Current?.MainWindow;
        const string text = "Something went wrong, and that last action may not have finished.\n\n" +
                            "The editor only writes your save file when you choose Save. If anything looks wrong, close " +
                            "the save without saving and open it again.";
        var details = "\n\nDetails: " + e.Exception.GetType().Name + ": " + e.Exception.Message;
        if (owner is { IsLoaded: true })
            MessageBox.Show(owner, text + details, "GTA V Save Editor", MessageBoxButton.OK, MessageBoxImage.Warning);
        else
            MessageBox.Show(text + details, "GTA V Save Editor", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
