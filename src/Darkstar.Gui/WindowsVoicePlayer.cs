using System.Globalization;
using System.IO;
using System.Media;
using System.Speech.Synthesis;

namespace Darkstar.Gui;

/// <summary>
/// The Listen buttons' player, for both kinds of voice the radio can speak in:
/// <list type="bullet">
/// <item>Windows' SAPI5 voices through System.Speech, the engine DCS-SR-ExternalAudio.exe speaks
/// with. A name SAPI does not know is reported as missing rather than played in some other voice,
/// because that is exactly the name that would be silence on the frequency.</item>
/// <item>"piper:..." voices through <see cref="PiperRunner"/> - the same call the bot makes before
/// sending - played as the WAV Piper writes.</item>
/// </list>
/// So what plays here is the voice the radio will use, minus the radio's own sound.
///
/// Nothing in here may throw: it runs inside Blazor event handlers, where an exception takes the
/// editor's render loop down with it. Every failure becomes a <see cref="VoicePlayResult"/>.
/// </summary>
public sealed class WindowsVoicePlayer : IVoicePlayer, IDisposable
{
    private SpeechSynthesizer? _speaking;
    private CancellationTokenSource? _piperRun;
    private SoundPlayer? _sound;

    public object? Owner { get; private set; }

    public event Action? Changed;

    public Task<VoicePlayResult> PlayAsync(object owner, string? voice, string text, string gender, string culture,
        PiperSetup piper)
    {
        Stop();
        return PiperVoices.IsPiper(voice)
            ? PlayPiperAsync(owner, voice!.Trim(), text, piper)
            : PlaySapiAsync(owner, voice, text, gender, culture);
    }

    private async Task<VoicePlayResult> PlayPiperAsync(object owner, string voice, string text, PiperSetup piper)
    {
        var problem = piper.Problem(voice);
        if (problem != null) return VoicePlayResult.Failed(problem);

        var run = new CancellationTokenSource();
        _piperRun = run;
        Owner = owner;
        Notify();

        var wav = Path.Combine(piper.TempFolder, Guid.NewGuid().ToString("N") + ".wav");
        try
        {
            Directory.CreateDirectory(piper.TempFolder);

            var error = await PiperRunner.SynthesizeAsync(piper, voice, text, wav, run.Token);
            if (run.IsCancellationRequested) return VoicePlayResult.Done;   // Stop pressed while Piper worked
            if (error != null) return VoicePlayResult.Failed(error);

            using var sound = new SoundPlayer(wav);
            sound.Load();
            _sound = sound;

            // PlaySync on a pool thread, so the end is known; Stop() ends it from the UI thread.
            await Task.Run(sound.PlaySync);
            return VoicePlayResult.Done;
        }
        catch (Exception ex)
        {
            return VoicePlayResult.Failed(ex.Message);
        }
        finally
        {
            if (ReferenceEquals(_piperRun, run))
            {
                _piperRun = null;
                _sound = null;
                Owner = null;
            }
            run.Dispose();
            PiperRunner.TryDelete(wav);
            Notify();
        }
    }

    private async Task<VoicePlayResult> PlaySapiAsync(object owner, string? voice, string text, string gender, string culture)
    {
        SpeechSynthesizer synth;
        try
        {
            synth = new SpeechSynthesizer();
        }
        catch (Exception ex)
        {
            return VoicePlayResult.Failed(ex.Message);
        }

        try
        {
            var name = (voice ?? "").Trim();
            if (name.Length > 0)
            {
                // Looked up, not just selected: SelectVoice on a missing name throws an exception
                // whose text says nothing a reader can act on, and a disabled voice is as good as
                // missing for ExternalAudio too.
                var installed = synth.GetInstalledVoices()
                    .FirstOrDefault(v => v.Enabled && string.Equals(v.VoiceInfo.Name, name, StringComparison.OrdinalIgnoreCase));
                if (installed == null)
                {
                    synth.Dispose();
                    return VoicePlayResult.Missing();
                }
                try
                {
                    synth.SelectVoice(installed.VoiceInfo.Name);
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
                {
                    synth.Dispose(); // listed, and still it does not start
                    return VoicePlayResult.Failed(VoicePreview.Unloadable(installed.VoiceInfo.Name));
                }
            }
            else
            {
                // ExternalAudio's own fallback.
                var wanted = string.Equals(gender, "male", StringComparison.OrdinalIgnoreCase) ? VoiceGender.Male
                    : string.Equals(gender, "neutral", StringComparison.OrdinalIgnoreCase) ? VoiceGender.Neutral
                    : VoiceGender.Female;
                CultureInfo? cultureInfo = null;
                try { cultureInfo = CultureInfo.GetCultureInfo(culture); } catch (CultureNotFoundException) { }
                try
                {
                    if (cultureInfo != null) synth.SelectVoiceByHints(wanted, VoiceAge.NotSet, 0, cultureInfo);
                    else synth.SelectVoiceByHints(wanted);
                }
                catch (InvalidOperationException)
                {
                    synth.Dispose();
                    return VoicePlayResult.Failed(VoicePreview.NoneFits(gender, culture));
                }
            }

            synth.SetOutputToDefaultAudioDevice();
        }
        catch (Exception ex)
        {
            synth.Dispose();
            return VoicePlayResult.Failed(ex.Message);
        }

        var done = new TaskCompletionSource<VoicePlayResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        synth.SpeakCompleted += (_, e) =>
            done.TrySetResult(e.Error != null && !e.Cancelled ? VoicePlayResult.Failed(e.Error.Message) : VoicePlayResult.Done);

        _speaking = synth;
        Owner = owner;
        Notify();

        try
        {
            synth.SpeakAsync(text);
        }
        catch (Exception ex)
        {
            done.TrySetResult(VoicePlayResult.Failed(ex.Message));
        }

        var result = await done.Task;

        // Another button may have started meanwhile; then the editor already shows that one.
        if (ReferenceEquals(_speaking, synth))
        {
            _speaking = null;
            Owner = null;
        }

        try { synth.Dispose(); } catch { /* already gone */ }
        Notify();
        return result;
    }

    public void Stop()
    {
        try { _speaking?.SpeakAsyncCancelAll(); }
        catch { /* finished in the meantime */ }

        try { _piperRun?.Cancel(); }
        catch { /* finished and disposed in the meantime */ }

        try { _sound?.Stop(); }
        catch { /* finished in the meantime */ }
    }

    public void Dispose()
    {
        Stop();
    }

    private void Notify()
    {
        try { Changed?.Invoke(); }
        catch { /* a button that went away while redrawing - nothing to do */ }
    }
}
