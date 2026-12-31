namespace Darkstar;

/// <summary>
/// Whether the speech model can produce a wake word at all.
///
/// Vosk does not spell what it hears; it picks from the words its model knows. A wake word that is
/// not among them - an invented name, a German word in an English model - is never recognised, no
/// matter how clearly it is spoken, and nothing used to say so. This is asked once at startup.
/// </summary>
public static class WakeWordVocabulary
{
    public enum Verdict
    {
        /// <summary>The model knows every word of at least one accepted spelling.</summary>
        Known,

        /// <summary>Not as written, but as two words it does know: "darkstar" as "dark star".</summary>
        InTwo,

        /// <summary>The model cannot produce any accepted spelling.</summary>
        Unknown,
    }

    /// <param name="Unknown">The words the model does not know.</param>
    /// <param name="HeardAs">For <see cref="Verdict.InTwo"/>: how it will come out.</param>
    public sealed record Result(Verdict Verdict, IReadOnlyList<string> Unknown, string? HeardAs = null);

    /// <param name="acceptedPhrases">The wake word first, then its variants.</param>
    /// <param name="isKnown">Asks the model for one lower-case word.</param>
    public static Result Check(IReadOnlyList<string> acceptedPhrases, Func<string, bool> isKnown)
    {
        var unknown = new List<string>();

        foreach (var phrase in acceptedPhrases)
        {
            var words = HotwordVariants.Normalize(phrase).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var missing = words.Where(w => !isKnown(w)).ToList();
            if (words.Length > 0 && missing.Count == 0) return new Result(Verdict.Known, Array.Empty<string>());
            unknown.AddRange(missing.Where(w => !unknown.Contains(w)));
        }

        // Accepted without being configured, because BuildRegex ignores where the spaces are. Two
        // letters at least on each side: almost any word can be cut into single letters.
        foreach (var phrase in acceptedPhrases)
        {
            var letters = HotwordVariants.Compact(phrase);
            for (var cut = letters.Length - 2; cut >= 2; cut--)
            {
                if (isKnown(letters[..cut]) && isKnown(letters[cut..]))
                    return new Result(Verdict.InTwo, unknown, $"{letters[..cut]} {letters[cut..]}");
            }
        }

        return new Result(Verdict.Unknown, unknown);
    }

    /// <summary>
    /// Every way of writing the accepted phrases with words the model knows: as they are, and cut in
    /// two ("overlord", "over lord"). Empty when there is none.
    /// </summary>
    public static List<string> Spellings(IReadOnlyList<string> acceptedPhrases, Func<string, bool> isKnown)
    {
        var spellings = new List<string>();

        foreach (var phrase in acceptedPhrases)
        {
            var words = HotwordVariants.Normalize(phrase).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length > 0 && words.All(isKnown)) spellings.Add(string.Join(' ', words));

            var letters = HotwordVariants.Compact(phrase);
            for (var cut = 2; cut <= letters.Length - 2; cut++)
            {
                if (isKnown(letters[..cut]) && isKnown(letters[cut..]))
                    spellings.Add($"{letters[..cut]} {letters[cut..]}");
            }
        }

        return spellings.Distinct(StringComparer.Ordinal).ToList();
    }
}
