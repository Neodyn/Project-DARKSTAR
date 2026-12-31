namespace Darkstar;

/// <summary>
/// Whether a transmission without the wake word was meant for the bot, on a radio where the
/// transmit key is enough (<see cref="RadioConfig.AnswerWithoutWakeWord"/>).
///
/// Decided from the transcript, not from the audio. Everything the bot knows how to answer counts;
/// everything else is people talking to each other, and the bot keeps quiet: no "say again", no
/// fallback reply, no freely worded answer. Whoever wants one of those says the callsign.
/// </summary>
public static class KeyedRequest
{
    /// <summary>Why the bot answers, for the log - or null when it stays silent.</summary>
    /// <param name="transcript">What was said, corrected. Empty when nothing intelligible was.</param>
    /// <param name="namesOfTheBot">The radio's wake word with its variants, and its callsign.</param>
    /// <param name="request">The request heard in it ("bogey dope"), or null.</param>
    /// <param name="likelyRequest">The request the transcriber thinks was meant, or null: worth asking back.</param>
    /// <param name="isPhrase">Whether it matches a fixed phrase, a radio check, "say again" or a check-in.</param>
    public static string? Reason(string? transcript, IEnumerable<string> namesOfTheBot, string? request,
        string? likelyRequest, bool isPhrase)
    {
        if (string.IsNullOrWhiteSpace(transcript)) return null;

        var named = HotwordVariants.BuildRegex(namesOfTheBot).Match(transcript);
        if (named.Success) return $"\"{named.Value}\" in the transcript";
        if (request != null) return request;
        if (isPhrase) return "a known phrase";
        return likelyRequest != null ? $"probably {likelyRequest}" : null;
    }
}
