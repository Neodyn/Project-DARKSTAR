using System.IO.Compression;

namespace Darkstar;

/// <summary>
/// The config editor's download buttons for Piper: the program from its GitHub release, the voices
/// from Hugging Face at the revision <see cref="PiperVoices"/> pins. Only ever started by a click -
/// the bot never downloads anything, and nothing here runs at startup.
///
/// Every download goes to a ".part" file first and is moved into place only when complete, so a
/// cancelled or broken download never leaves a half voice that Piper would then try to load.
/// </summary>
public static class PiperInstaller
{
    /// <summary>One shared client: the editor may download several voices in a row.</summary>
    private static readonly Lazy<HttpClient> SharedHttp = new(() =>
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Darkstar-config-editor");
        return http;
    });

    public static HttpClient Http => SharedHttp.Value;

    /// <summary>
    /// Downloads piper_windows_amd64.zip and unpacks it into <paramref name="folder"/>, leaving any
    /// voices already there alone. Null on success, otherwise what went wrong.
    /// </summary>
    public static async Task<string?> InstallPiperAsync(HttpClient http, string folder, IProgress<string>? progress,
        CancellationToken token = default)
    {
        string zipPath;
        try
        {
            Directory.CreateDirectory(folder);
            zipPath = Path.Combine(folder, "piper_windows_amd64.zip");
        }
        catch (Exception ex)
        {
            return $"Cannot create {folder}: {ex.Message}";
        }

        try
        {
            var error = await DownloadAsync(http, PiperVoices.DownloadUrl, zipPath, "Piper", progress, token);
            if (error != null) return error;

            progress?.Report("Unpacking Piper...");
            var unpacked = Unpack(zipPath, folder);
            if (unpacked != null) return unpacked;

            return File.Exists(PiperVoices.ExePath(folder))
                ? null
                : $"The download did not contain {PiperVoices.ExeName}.";
        }
        finally
        {
            PiperRunner.TryDelete(zipPath);
        }
    }

    /// <summary>Downloads one catalogue voice - its .onnx.json first, then the model. Null on success.</summary>
    public static async Task<string?> InstallVoiceAsync(HttpClient http, string folder, PiperCatalogVoice voice,
        IProgress<string>? progress, CancellationToken token = default)
    {
        try
        {
            Directory.CreateDirectory(PiperVoices.VoicesFolder(folder));
        }
        catch (Exception ex)
        {
            return $"Cannot create {PiperVoices.VoicesFolder(folder)}: {ex.Message}";
        }

        var config = PiperVoices.ConfigPath(folder, voice.Model);
        var model = PiperVoices.ModelPath(folder, voice.Model);

        var error = await DownloadAsync(http, voice.ConfigUrl, config, voice.Speaker, progress, token)
                    ?? await DownloadAsync(http, voice.ModelUrl, model, voice.Speaker, progress, token);

        if (error != null)
        {
            // Half a voice is worse than none: Installed() would list it, Piper would fail on it.
            PiperRunner.TryDelete(config);
            PiperRunner.TryDelete(model);
        }
        return error;
    }

    /// <summary>Deletes a downloaded voice. Null on success.</summary>
    public static string? RemoveVoice(string folder, string model)
    {
        if (!PiperVoices.IsValidModelName(model)) return $"\"{model}\" is not a Piper voice name.";
        try
        {
            File.Delete(PiperVoices.ModelPath(folder, model));
            File.Delete(PiperVoices.ConfigPath(folder, model));
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"Could not delete {model}: {ex.Message}";
        }
    }

    /// <summary>
    /// Where a zip entry goes: the release zip has everything under "piper/", which is dropped so
    /// piper.exe lands directly in the Piper folder. Null for an entry that would end up outside
    /// it - "../" or an absolute path in a zip is how an archive writes over files it has no
    /// business touching, and a download is exactly where that would come from.
    /// </summary>
    internal static string? TargetFor(string root, string entryName)
    {
        var name = entryName.Replace('\\', '/');
        if (name.StartsWith("piper/", StringComparison.OrdinalIgnoreCase)) name = name["piper/".Length..];
        if (name.Length == 0 || name.EndsWith('/')) return null;   // a folder entry: created with its files
        if (Path.IsPathRooted(name) || name.Contains(':')) return null;

        var full = Path.GetFullPath(Path.Combine(root, name));
        var rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                       + Path.DirectorySeparatorChar;

        return full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    private static string? Unpack(string zipPath, string folder)
    {
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            foreach (var entry in zip.Entries)
            {
                var target = TargetFor(folder, entry.FullName);
                if (target == null) continue;

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target, overwrite: true);
            }
            return null;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            // The usual IOException here: piper.exe is running (a Listen button, the bot) and
            // cannot be overwritten.
            return $"Unpacking Piper failed: {ex.Message}";
        }
    }

    private static async Task<string?> DownloadAsync(HttpClient http, string url, string target, string label,
        IProgress<string>? progress, CancellationToken token)
    {
        var part = target + ".part";
        try
        {
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
            if (!response.IsSuccessStatusCode)
                return $"Download of {label} failed: {(int)response.StatusCode} {response.ReasonPhrase} ({url}).";

            var total = response.Content.Headers.ContentLength;
            await using (var source = await response.Content.ReadAsStreamAsync(token))
            await using (var file = File.Create(part))
            {
                var buffer = new byte[81920];
                long done = 0, reported = -1;
                int read;
                while ((read = await source.ReadAsync(buffer, token)) > 0)
                {
                    await file.WriteAsync(buffer.AsMemory(0, read), token);
                    done += read;

                    var mb = done / (1024 * 1024);
                    if (mb != reported)
                    {
                        reported = mb;
                        progress?.Report(total is > 0
                            ? $"Downloading {label}: {mb} of {total.Value / (1024 * 1024)} MB"
                            : $"Downloading {label}: {mb} MB");
                    }
                }
            }

            File.Move(part, target, overwrite: true);
            return null;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return "Download cancelled.";
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or TaskCanceledException)
        {
            return $"Download of {label} failed: {ex.Message}";
        }
        finally
        {
            PiperRunner.TryDelete(part);
        }
    }
}
