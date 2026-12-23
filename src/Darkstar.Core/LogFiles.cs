using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Darkstar;

/// <summary>
/// Finding and reading the bot's log files from outside the bot - which is harder than it looks,
/// because the file being written is the one Windows tells the truth about last.
///
/// THE TRAP: "newest file wins" implemented as "highest LastWriteTime" picks the WRONG file while
/// the bot is running. Windows updates a file's size and modification time in the directory entry
/// lazily - typically only when the last handle closes - so an actively written log can look
/// hours older than a finished one from a previous run. The config editor's log tail used to do
/// exactly that, and the symptom was a log that appeared to fill up only once the bot was stopped.
///
/// The fix is to not ask the file system: the bot names each log after the moment it started
/// (darkstar_yyyy-MM-dd_HH-mm-ss.log), and that name is accurate the instant the file exists.
/// </summary>
public static class LogFiles
{
    /// <summary>Matches the timestamp the bot puts in every log file name.</summary>
    private static readonly Regex NamePattern =
        new(@"darkstar_(?<stamp>\d{4}-\d{2}-\d{2}_\d{2}-\d{2}-\d{2})\.log$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private const string StampFormat = "yyyy-MM-dd_HH-mm-ss";

    /// <summary>
    /// The most recent log file out of the given paths, or null when there are none.
    ///
    /// Ordered by the timestamp in the file name, because that is the only source that is correct
    /// for a file still being written to. Files whose names don't carry a timestamp (renamed,
    /// copied, kept by hand) are ranked below every properly named one and compared by write time
    /// among themselves - so they are still reachable, but never beat the live log.
    /// </summary>
    public static string? PickNewest(IEnumerable<string>? paths)
    {
        if (paths == null) return null;

        string? best = null;
        DateTime bestStamp = DateTime.MinValue;
        var bestIsNamed = false;

        foreach (var path in paths)
        {
            var named = TryParseTimestamp(path, out var stamp);

            if (!named)
            {
                try { stamp = File.GetLastWriteTimeUtc(path); }
                catch { continue; }
            }

            // A properly named file always beats an unnamed one, whatever the timestamps say.
            if (best == null ||
                (named && !bestIsNamed) ||
                (named == bestIsNamed && stamp > bestStamp))
            {
                best = path;
                bestStamp = stamp;
                bestIsNamed = named;
            }
        }

        return best;
    }

    /// <summary>The start time encoded in a log file's name.</summary>
    public static bool TryParseTimestamp(string? path, out DateTime timestamp)
    {
        timestamp = DateTime.MinValue;
        if (string.IsNullOrWhiteSpace(path)) return false;

        var match = NamePattern.Match(path);
        if (!match.Success) return false;

        return DateTime.TryParseExact(match.Groups["stamp"].Value, StampFormat,
            CultureInfo.InvariantCulture, DateTimeStyles.None, out timestamp);
    }

    /// <summary>
    /// Reads a log file that another process is currently writing to.
    ///
    /// <c>File.ReadAllLines</c> would do for the bot's own files, but only because the bot happens
    /// to share them generously. Asking for FileShare.ReadWrite explicitly means this also works
    /// on a log written by something stricter, and it cannot start failing if the bot's own
    /// sharing mode is ever tightened.
    /// </summary>
    public static List<string> ReadAllLinesShared(string path)
    {
        var lines = new List<string>();

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);

        while (reader.ReadLine() is { } line)
            lines.Add(line);

        return lines;
    }

    /// <summary>
    /// The last <paramref name="maxLines"/> lines of a log another process is writing to, read from
    /// the end - the same lines <see cref="ReadAllLinesShared"/> would end with.
    ///
    /// The config editor's log panel shows forty lines and refreshes every two seconds. Reading the
    /// whole file for that meant reading a debug log of a long server session - easily a hundred
    /// megabytes - every two seconds. This reads the last 64 KB, and more only when forty lines do
    /// not fit in it. Cut only after a line feed, which never occurs inside a UTF-8 character.
    /// </summary>
    public static List<string> ReadLastLinesShared(string path, int maxLines, int firstChunkBytes = 64 * 1024)
    {
        var lines = new List<string>();
        if (maxLines <= 0) return lines;

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        var length = stream.Length;
        var chunk = (long)Math.Max(16, firstChunkBytes);

        while (true)
        {
            var start = Math.Max(0, length - chunk);
            var buffer = new byte[length - start];
            stream.Position = start;
            var read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);

            // A trailing line feed ends the last line rather than starting an empty one.
            var end = read;
            if (end > 0 && buffer[end - 1] == (byte)'\n') end--;

            var from = -1;
            var breaks = 0;
            for (var i = end - 1; i >= 0; i--)
            {
                if (buffer[i] == (byte)'\n' && ++breaks == maxLines)
                {
                    from = i + 1;
                    break;
                }
            }

            if (from >= 0 || start == 0)
            {
                var offset = Math.Max(0, from);
                if (start == 0 && offset == 0 && read >= 3 && buffer[0] == 0xEF && buffer[1] == 0xBB && buffer[2] == 0xBF)
                    offset = 3; // the byte order mark, which StreamReader would have swallowed too

                using var reader = new StringReader(Encoding.UTF8.GetString(buffer, offset, read - offset));
                while (reader.ReadLine() is { } line)
                    lines.Add(line);

                // A file with bare carriage returns has more lines than line feeds.
                return lines.Count <= maxLines ? lines : lines.GetRange(lines.Count - maxLines, maxLines);
            }

            chunk *= 4;
        }
    }
}
