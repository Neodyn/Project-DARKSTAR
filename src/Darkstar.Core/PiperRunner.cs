using System.Diagnostics;
using System.Text;

namespace Darkstar;

/// <summary>
/// Runs piper.exe once: text in, WAV out, then - for the radio - the Ogg file ExternalAudio sends.
/// Shared by the bot (every Piper transmission) and the config editor (the Listen buttons), so a
/// voice that plays in the editor was made exactly the way the radio will make it.
///
/// One process per call. Loading a medium voice takes about half a second, which a reply that
/// already waited for the transcription and Gemini can afford; keeping a Piper per voice warm
/// would save that at the price of ~100 MB each for the whole session.
/// </summary>
public static class PiperRunner
{
    /// <summary>A long ATIS on a slow PC is a few seconds; a minute means piper.exe hangs.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    /// <summary>Leftovers older than this are removed at startup - a crash between making and sending.</summary>
    public static readonly TimeSpan TempMaxAge = TimeSpan.FromHours(1);

    /// <summary>
    /// Deletes WAV and Ogg files a crash or a killed process left in Piper's temp folder. Only
    /// those two kinds and only old ones: a Listen button in the editor may be using the folder
    /// at the same moment. Returns how many went.
    /// </summary>
    public static int CleanTemp(PiperSetup piper, DateTime nowUtc)
    {
        var removed = 0;
        try
        {
            if (!Directory.Exists(piper.TempFolder)) return 0;

            foreach (var file in Directory.EnumerateFiles(piper.TempFolder))
            {
                var ext = Path.GetExtension(file);
                if (!ext.Equals(".wav", StringComparison.OrdinalIgnoreCase) && !ext.Equals(".ogg", StringComparison.OrdinalIgnoreCase)) continue;
                if (nowUtc - File.GetLastWriteTimeUtc(file) < TempMaxAge) continue;

                try { File.Delete(file); removed++; } catch { /* in use - next start */ }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An unreadable temp folder is the next Piper call's problem, and it will say so.
        }
        return removed;
    }

    /// <summary>
    /// The command line. Text goes in on stdin rather than here: no quoting to get wrong, and
    /// Piper reads one line per utterance, which <see cref="TextFor"/> makes sure it gets.
    /// </summary>
    public static string Arguments(string modelPath, string wavPath, double lengthScale) =>
        $"--model \"{modelPath}\" --output_file \"{wavPath}\" --length_scale {PiperVoices.LengthScaleArgument(lengthScale)}";

    /// <summary>
    /// The text as one line: Piper treats every line as its own utterance and every empty one as
    /// nothing, so a reply that spans lines would come out as several files' worth of pauses.
    /// </summary>
    public static string TextFor(string text) =>
        System.Text.RegularExpressions.Regex.Replace(text ?? "", @"\s+", " ").Trim();

    /// <summary>Speaks <paramref name="text"/> into <paramref name="wavPath"/>. Null on success, otherwise what went wrong.</summary>
    public static async Task<string?> SynthesizeAsync(PiperSetup piper, string voice, string text, string wavPath,
        CancellationToken token = default)
    {
        var problem = piper.Problem(voice);
        if (problem != null) return problem;

        var line = TextFor(text);
        if (line.Length == 0) return "There is nothing to say.";

        var psi = new ProcessStartInfo
        {
            FileName = piper.Exe,
            Arguments = Arguments(piper.ModelPath(voice), wavPath, piper.LengthScale),
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            CreateNoWindow = true,
            // espeak-ng-data and the DLLs sit next to piper.exe, where it looks for them.
            WorkingDirectory = piper.Folder,
        };

        using var process = new Process { StartInfo = psi };
        try
        {
            process.Start();
        }
        catch (Exception ex)
        {
            return $"Piper could not be started ({ex.Message}).";
        }

        var stdErr = process.StandardError.ReadToEndAsync(CancellationToken.None);
        _ = process.StandardOutput.ReadToEndAsync(CancellationToken.None);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(Timeout);

        try
        {
            await process.StandardInput.WriteLineAsync(line);
            process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { /* gone already */ }
            return token.IsCancellationRequested ? "Cancelled." : $"Piper did not finish within {Timeout.TotalSeconds:0} seconds.";
        }
        catch (IOException ex)
        {
            // stdin closed under us: piper.exe died on start, usually a missing DLL. Its exit code
            // and stderr below say more than this exception.
            try { await process.WaitForExitAsync(CancellationToken.None); } catch { /* best effort */ }
            if (process.HasExited && process.ExitCode == 0) return $"Piper stopped reading ({ex.Message}).";
        }

        var errors = (await stdErr).Trim();
        if (process.ExitCode != 0)
            return $"Piper exited with code {process.ExitCode}" + (errors.Length > 0 ? $": {LastLine(errors)}" : ".");

        if (!File.Exists(wavPath) || new FileInfo(wavPath).Length <= 44)
            return "Piper produced no audio" + (errors.Length > 0 ? $": {LastLine(errors)}" : ".");

        return null;
    }

    /// <summary>The result of <see cref="MakeOggAsync"/>: the file to send, or why there is none.</summary>
    public sealed record OggResult(string? Path, string? Error, double Seconds = 0);

    /// <summary>
    /// Text to an Ogg file in Piper's temp folder, ready for ExternalAudio's <c>--file</c>.
    /// The caller deletes it after sending. The WAV in between is deleted here, whatever happens.
    /// </summary>
    public static async Task<OggResult> MakeOggAsync(PiperSetup piper, string voice, string text,
        CancellationToken token = default)
    {
        var name = Guid.NewGuid().ToString("N");
        string wav, ogg;
        try
        {
            Directory.CreateDirectory(piper.TempFolder);
            wav = Path.Combine(piper.TempFolder, name + ".wav");
            ogg = Path.Combine(piper.TempFolder, name + ".ogg");
        }
        catch (Exception ex)
        {
            return new OggResult(null, $"No room for Piper's files in {piper.TempFolder} ({ex.Message}).");
        }

        try
        {
            var error = await SynthesizeAsync(piper, voice, text, wav, token);
            if (error != null) return new OggResult(null, error);

            var pcm = PiperAudio.ReadWav(await File.ReadAllBytesAsync(wav, token));
            if (pcm == null) return new OggResult(null, "Piper's WAV file could not be read (not 16-bit PCM).");
            if (pcm.SampleRate < PiperAudio.MinSampleRate)
                return new OggResult(null, $"The voice speaks at {pcm.SampleRate} Hz; ExternalAudio needs at least {PiperAudio.MinSampleRate}. Pick a medium or high voice.");

            await File.WriteAllBytesAsync(ogg, PiperAudio.EncodeOgg(pcm), token);
            return new OggResult(ogg, null, pcm.Seconds);
        }
        catch (OperationCanceledException)
        {
            TryDelete(ogg);
            return new OggResult(null, "Cancelled.");
        }
        catch (Exception ex)
        {
            TryDelete(ogg);
            return new OggResult(null, $"Converting Piper's audio failed ({ex.GetType().Name}: {ex.Message}).");
        }
        finally
        {
            TryDelete(wav);
        }
    }

    public static void TryDelete(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try { File.Delete(path); } catch { /* a temp file left over is not worth a failure */ }
    }

    private static string LastLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? text;
}
