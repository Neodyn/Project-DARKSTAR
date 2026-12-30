using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace Darkstar.Gui;

/// <summary>
/// The editor's last line of defence: an exception nothing else caught.
///
/// Without it such an exception closes the editor on the spot - no message, no log, unsaved
/// settings gone - which is exactly how "Back up to file closes the editor" looked from outside.
/// With it, the exception is written to <c>%LOCALAPPDATA%\Darkstar\editor-errors.log</c> (where it
/// survives even when the config folder is the problem) and to the editor's log, and on the UI
/// thread the editor stays open and says so: the click that failed is lost, the settings on
/// screen are not.
/// </summary>
public static class EditorCrashLog
{
    public static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Darkstar", "editor-errors.log");

    private static readonly object Lock = new();

    /// <summary>Hooks the three places an unhandled exception can surface in a WPF + Blazor app.</summary>
    public static void Install(Application app)
    {
        app.DispatcherUnhandledException += OnDispatcherException;

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Write("background thread (the editor closes)", e.ExceptionObject as Exception);

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Write("unobserved task", e.Exception);
            e.SetObserved();
        };
    }

    private static int _shown;

    private static void OnDispatcherException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Write("UI thread", e.Exception);
        e.Handled = true;

        // One message box, not one per repeat: a broken render loop can throw on every frame.
        if (Interlocked.Exchange(ref _shown, 1) == 1) return;
        try
        {
            MessageBox.Show(
                $"Something went wrong in the editor and that action was stopped:\n\n{e.Exception.Message}\n\n" +
                $"The editor stays open. Save your settings if anything is unsaved, and if it keeps happening, " +
                $"send this file along:\n{FilePath}",
                "D.A.R.K.S.T.A.R. config editor", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch
        {
            // Nothing more to be done; it is in the log.
        }
        finally
        {
            Interlocked.Exchange(ref _shown, 0);
        }
    }

    /// <summary>Appends one exception with its whole chain. Never throws.</summary>
    public static void Write(string where, Exception? exception)
    {
        try
        {
            var text = new StringBuilder()
                .Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append("  ").Append(where)
                .Append("  build ").AppendLine(VersionInfo.Display)
                .AppendLine(exception?.ToString() ?? "(no exception object)")
                .AppendLine()
                .ToString();

            lock (Lock)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.AppendAllText(FilePath, text);
            }

            Logger.Log($"[Editor] Unhandled exception ({where}): {exception?.GetType().Name}: {exception?.Message} - details in {FilePath}");
        }
        catch
        {
            // A crash handler that crashes helps nobody.
        }
    }
}
