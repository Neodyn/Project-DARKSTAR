namespace Darkstar;

/// <summary>
/// Which wake word and which voice a radio has: its own, else the towers' if it is one, else the
/// global one. In one place, because the bot, the editor, the F10 markers and the recording test all
/// have to give the same answer - a marker naming the wrong wake word is worse than none.
/// </summary>
public static class RadioIdentity
{
    /// <summary>
    /// A tower: a radio told to answer airfield requests and told not to answer tactical ones, which
    /// is what the generator on CH4 makes. Both have to be set. A radio left on "Default" follows the
    /// global switches and must not change its wake word because one of them was turned.
    /// </summary>
    public static bool IsTower(RadioConfig radio) =>
        radio.AnswerAirfieldRequests == true && radio.AnswerTacticalRequests == false;

    /// <summary>The wake word as it is configured, for showing and saying.</summary>
    public static string WakeWord(RadioConfig radio, AppConfig config)
    {
        if (!string.IsNullOrWhiteSpace(radio.Keyword)) return radio.Keyword.Trim();
        return UsesTowerWakeWord(radio, config) ? config.TowerKeyword.Trim() : config.VoskKeyword;
    }

    /// <summary>Every spelling the radio accepts, its wake word first.</summary>
    public static List<string> WakeWords(RadioConfig radio, AppConfig config) =>
        UsesTowerWakeWord(radio, config)
            ? HotwordVariants.Resolve(null, radio.KeywordVariants, config.TowerKeyword, config.TowerKeywordVariants)
            : HotwordVariants.Resolve(radio.Keyword, radio.KeywordVariants, config.VoskKeyword, config.VoskKeywordVariants);

    /// <summary>Whether this radio's wake word is <see cref="AppConfig.TowerKeyword"/>.</summary>
    public static bool UsesTowerWakeWord(RadioConfig radio, AppConfig config) =>
        string.IsNullOrWhiteSpace(radio.Keyword) && IsTower(radio) && !string.IsNullOrWhiteSpace(config.TowerKeyword);

    /// <summary>The voice the radio answers in; empty = ExternalAudio's own choice.</summary>
    public static string Voice(RadioConfig radio, AppConfig config)
    {
        if (!string.IsNullOrWhiteSpace(radio.Voice)) return radio.Voice.Trim();
        return IsTower(radio) ? TowerVoice(config) : config.VoiceName;
    }

    /// <summary>The voice of a tower that sets none of its own.</summary>
    public static string TowerVoice(AppConfig config) =>
        string.IsNullOrWhiteSpace(config.TowerVoiceName) ? config.VoiceName : config.TowerVoiceName.Trim();

    /// <summary>The wake word on a frequency; the global one where no radio is configured for it.</summary>
    public static string WakeWordAt(double frequencyHz, AppConfig config)
    {
        var radio = (config.Radios ?? new List<RadioConfig>())
            .FirstOrDefault(r => Math.Round(r.FrequencyHz) == Math.Round(frequencyHz));
        return radio == null ? config.VoskKeyword : WakeWord(radio, config);
    }
}
