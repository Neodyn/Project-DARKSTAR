using System.Text.RegularExpressions;

namespace Darkstar;

/// <summary>What playing a voice in the editor came to.</summary>
/// <param name="Played">Spoken to the end, or stopped by the operator.</param>
/// <param name="VoiceMissing">The engine has no voice of that name - the commonest case by far.</param>
/// <param name="Error">Any other failure, as the engine put it. Null when there was none.</param>
public sealed record VoicePlayResult(bool Played, bool VoiceMissing = false, string? Error = null)
{
    public static readonly VoicePlayResult Done = new(true);
    public static VoicePlayResult Missing() => new(false, VoiceMissing: true);
    public static VoicePlayResult Failed(string message) => new(false, Error: message);
}

/// <summary>
/// Listening to a TTS voice in the config editor, before a pilot hears it on the radio.
///
/// The editor plays a voice through the same engine DCS-SR-ExternalAudio.exe speaks with -
/// Windows' SAPI5 voices through System.Speech - so a name that plays here is a name that works on
/// the radio, and one that is missing here would have been silence on the frequency. What it cannot
/// do is play a cloud voice (Azure, Google): those exist only at the provider, and ExternalAudio
/// reaches them with credentials the editor does not use. Everything here is pure, so the choice of
/// sentence, the stand-in for "no voice set" and the wording of a failure are tested without Windows;
/// the player itself is <c>WindowsVoicePlayer</c> in the editor. Piper voices ("piper:...") are
/// made with <see cref="PiperRunner"/>, exactly as the bot makes them, and played from the WAV.
/// </summary>
public static class VoicePreview
{
    /// <summary>A preview is a sentence, not a briefing: longer text is cut here.</summary>
    public const int MaxTextLength = 300;

    /// <summary>Replaced by the radio's callsign in a sentence of the operator's own.</summary>
    public const string CallsignPlaceholder = "{callsign}";

    /// <summary>What a controller voice says when no sentence of the operator's is set.</summary>
    public static string ControllerSample(string? callsign) =>
        $"{Name(callsign)}, picture, single group, bullseye zero four five, twenty two, twenty thousand, hostile.";

    /// <summary>What the pilot voice of the F10 read-back says - the same shape as <see cref="PilotEcho.Build"/>.</summary>
    public static string PilotSample(string? callsign) => PilotEcho.Build(Name(callsign), "Mobius 1-1", "bogey dope");

    /// <summary>
    /// The sentence to speak: the operator's own when there is one, with <c>{callsign}</c> filled in,
    /// on one line and at most <see cref="MaxTextLength"/> characters; otherwise <paramref name="sample"/>.
    /// </summary>
    public static string TextFor(string? custom, string? callsign, string sample)
    {
        var text = Regex.Replace(custom ?? "", @"\s+", " ").Trim();
        if (text.Length == 0) return sample;

        text = text.Replace(CallsignPlaceholder, Name(callsign), StringComparison.OrdinalIgnoreCase);
        return text.Length <= MaxTextLength ? text : text[..MaxTextLength].TrimEnd();
    }

    /// <summary>
    /// The voice ExternalAudio falls back on when no name is given: one picked by gender and
    /// culture, female and British English unless <c>--gender</c> or <c>--culture</c> in the extra
    /// arguments say otherwise. The player asks the engine for the same, which is as close as the
    /// editor can get to "whatever ExternalAudio picks" without asking it.
    /// </summary>
    public static (string Gender, string Culture) DefaultHints(string? extraArgs)
    {
        var args = extraArgs ?? "";
        var gender = Regex.Match(args, @"--gender[=\s]+""?(?<v>[A-Za-z]+)", RegexOptions.IgnoreCase);
        var culture = Regex.Match(args, @"--culture[=\s]+""?(?<v>[A-Za-z]{2,3}(-[A-Za-z0-9]{2,8})*)", RegexOptions.IgnoreCase);

        return (gender.Success ? gender.Groups["v"].Value.ToLowerInvariant() : "female",
                culture.Success ? culture.Groups["v"].Value : "en-GB");
    }

    /// <summary>Whether the extra arguments send ExternalAudio to a cloud provider.</summary>
    public static bool UsesCloudVoices(string? extraArgs) =>
        Regex.IsMatch(extraArgs ?? "", @"--(azureCredentials|googleCredentials)\b", RegexOptions.IgnoreCase);

    /// <summary>
    /// The line shown beside the button after a play, or null when there is nothing to say. Names
    /// what to do, because "voice not found" alone leaves the operator guessing which list is meant.
    /// </summary>
    public static string? Message(VoicePlayResult result, string? voice, string? extraArgs)
    {
        if (result.Played) return null;

        var name = (voice ?? "").Trim();

        if (result.VoiceMissing && PiperVoices.IsValidModelName(name))
            return $"\"{name}\" is a Piper voice and needs \"{PiperVoices.Prefix}\" in front: {PiperVoices.VoiceNameOf(name)}.";

        if (result.VoiceMissing)
            return UsesCloudVoices(extraArgs)
                ? $"\"{name}\" is not on this PC - a cloud voice can only be heard over SRS."
                : $"\"{name}\" is not installed on this PC, so the radio would stay silent. Pick one from the list.";

        return $"Could not play: {result.Error}";
    }

    /// <summary>
    /// A voice Windows lists but cannot start: left over from a program that was removed, or damaged.
    /// ExternalAudio selects it the same way, so the radio stays silent with it. Packs that put Piper
    /// voices into Windows name them "piper-...", one character from Darkstar's own "piper:...".
    /// </summary>
    public static string Unloadable(string voice) =>
        $"Windows lists \"{voice}\" but cannot start it, so the radio would stay silent too. " +
        (voice.Contains("piper", StringComparison.OrdinalIgnoreCase)
            ? "Another program put it into Windows; it is not one of Darkstar's. Those begin with \"piper:\" and are on CH5, Piper voices."
            : "Reinstall it or pick another.");

    /// <summary>No voice is set, and Windows has none that fits what ExternalAudio asks for.</summary>
    public static string NoneFits(string gender, string culture) =>
        $"no voice is set here, and Windows has none for {gender}, {culture} - what ExternalAudio asks for then. Pick a voice from the list.";

    private static string Name(string? callsign) =>
        string.IsNullOrWhiteSpace(callsign) ? "Overlord" : callsign.Trim();
}
