using System.Globalization;
using System.Speech.Synthesis;

namespace Darkstar.Gui;

/// <summary>
/// The Listen buttons' player: Windows' SAPI5 voices through System.Speech, which is the engine
/// DCS-SR-ExternalAudio.exe speaks with. So what plays here is the voice the radio will use, minus
/// the radio's own sound; a name SAPI does not know is reported as missing rather than played in
/// some other voice, because that is exactly the name that would be silence on the frequency.
///
/// Nothing in here may throw: it runs inside Blazor event handlers, where an exception takes the
/// editor's render loop down with it. Every failure becomes a <see cref="VoicePlayResult"/>.
/// </summary>
public sealed class SapiVoicePlayer : IVoicePlayer, IDisposable
{
    private SpeechSynthesizer? _speaking;

    public object? Owner { get; private set; }

    public event Action? Changed;

    public async Task<VoicePlayResult> PlayAsync(object owner, string? voice, string text, string gender, string culture)
    {
        Stop();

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
                synth.SelectVoice(installed.VoiceInfo.Name);
            }
            else
            {
                // ExternalAudio's own fallback. No match is not an error: SAPI then keeps its default.
                var wanted = string.Equals(gender, "male", StringComparison.OrdinalIgnoreCase) ? VoiceGender.Male
                    : string.Equals(gender, "neutral", StringComparison.OrdinalIgnoreCase) ? VoiceGender.Neutral
                    : VoiceGender.Female;
                CultureInfo? cultureInfo = null;
                try { cultureInfo = CultureInfo.GetCultureInfo(culture); } catch (CultureNotFoundException) { }
                if (cultureInfo != null) synth.SelectVoiceByHints(wanted, VoiceAge.NotSet, 0, cultureInfo);
                else synth.SelectVoiceByHints(wanted);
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
        var synth = _speaking;
        if (synth == null) return;

        try { synth.SpeakAsyncCancelAll(); }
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
