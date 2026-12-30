using System.IO;
using System.Windows;
using System.Windows.Threading;
using Darkstar;
using Microsoft.Win32;

namespace Darkstar.Gui;

/// <summary>
/// The real folder and file pickers, through WPF's own dialogs.
///
/// <see cref="OpenFolderDialog"/> is new in .NET 8's WPF - before it, picking a folder meant
/// either the Windows Forms <c>FolderBrowserDialog</c> (a second UI framework referenced for one
/// dialog) or the old shell API. Since this project already targets .NET 8 and WPF, neither is
/// needed.
///
/// Two things this class is careful about:
///
/// A dialog has to be opened on the UI thread, and not inside the WebView2 callback a click arrives
/// in: Blazor runs the handler right there, and a modal dialog's message loop inside a WebView2
/// event handler is reentrancy WebView2 does not support - the editor closed without a word when
/// "Back up to file" opened its save dialog that way. So every dialog is queued on the UI thread's
/// dispatcher and opens once the click has been handed back; the panel awaits the answer.
///
/// And nothing here may throw. A failure to show a picker is a small inconvenience - the text box
/// beside it still works - whereas an exception out of a Blazor event handler takes the editor's
/// whole render loop with it, which would turn "the browse button is broken" into "the editor is
/// broken".
/// </summary>
public sealed class WindowsPathPicker : IPathPicker
{
    public Task<string?> PickFolderAsync(string title, string? startAt) => ShowAsync(() =>
    {
        // Only Title, InitialDirectory and FolderName are used: those are the three the WPF
        // documentation shows, and single selection is already the default, so there is nothing
        // to gain from setting Multiselect and something to lose if it is named differently.
        var dialog = new OpenFolderDialog { Title = title };

        var start = ExistingFolder(startAt);
        if (start != null) dialog.InitialDirectory = start;

        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    });

    public Task<string?> PickFileAsync(string title, string? startAt, string filter) => ShowAsync(() =>
    {
        var dialog = new OpenFileDialog
        {
            Title = title,
            Filter = filter,
            CheckFileExists = true,
            Multiselect = false,
        };

        // A configured path is usually a file; its folder is the useful starting point, and
        // preselecting the file itself makes "I only want to correct this" one click.
        if (!string.IsNullOrWhiteSpace(startAt))
        {
            var folder = ExistingFolder(startAt) ?? ExistingFolder(Path.GetDirectoryName(startAt));
            if (folder != null) dialog.InitialDirectory = folder;

            try
            {
                if (File.Exists(startAt)) dialog.FileName = Path.GetFileName(startAt);
            }
            catch (Exception)
            {
                // A path with characters the file system rejects. Not worth a word.
            }
        }

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    });

    public Task<string?> PickSaveFileAsync(string title, string? startAt, string suggestedName, string filter) => ShowAsync(() =>
    {
        // The extension without its dot, which is the form the dialog documents; whatever the
        // operator types, the file gets it (see below), so a restore can find it again.
        var extension = Path.GetExtension(suggestedName).TrimStart('.');

        var dialog = new SaveFileDialog
        {
            Title = title,
            Filter = filter,
            FileName = suggestedName,
            AddExtension = true,
            OverwritePrompt = true,
        };
        if (extension.Length > 0) dialog.DefaultExt = extension;

        var start = ExistingFolder(startAt);
        if (start != null) dialog.InitialDirectory = start;

        if (dialog.ShowDialog() != true) return null;

        var chosen = dialog.FileName;
        if (extension.Length > 0 && !chosen.EndsWith("." + extension, StringComparison.OrdinalIgnoreCase))
            chosen += "." + extension;
        return chosen;
    });

    /// <summary>The path if it is a folder that exists, otherwise null. Never throws.</summary>
    private static string? ExistingFolder(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;

        try
        {
            return Directory.Exists(path) ? Path.GetFullPath(path) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Queues the dialog on the UI thread's dispatcher - even when already on it, so it opens after
    /// the WebView2 callback the click came in has returned - and turns any failure into "nothing
    /// was chosen".
    /// </summary>
    private static async Task<string?> ShowAsync(Func<string?> dialog)
    {
        try
        {
            var app = Application.Current;
            if (app == null) return dialog();

            return await app.Dispatcher.InvokeAsync(dialog, DispatcherPriority.Normal);
        }
        catch (Exception ex)
        {
            // Logged rather than swallowed silently: a picker that never opens is otherwise
            // indistinguishable from one that was cancelled.
            Logger.Log($"The file picker could not be opened ({ex.GetType().Name}: {ex.Message}) - type the path instead.");
            return null;
        }
    }
}
