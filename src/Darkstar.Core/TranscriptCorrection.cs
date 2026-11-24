using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Darkstar;

// Fixing the transcript after the transcriber, before anything reads it. Three steps, each
// deliberately narrower than the last is wide:
//
//   1. SPELLING - a fixed table of the ways a transcriber spells radio words ("bogie", "bulls eye",
//      "A T I S"). Only ever another spelling of the SAME word; a test holds every entry to that.
//   2. CORRECTIONS - corrections.json, written by the operator, usually from the list of
//      transmissions the bot heard but did not understand (SpeechReview). The one step that may
//      turn words into a request, because a person decided it should.
//   3. CALLSIGNS - a word that is almost the callsign of somebody on SRS ("Mobeus" for "Mobius")
//      becomes that callsign. Never a request word: those are protected, so a near miss on
//      "picture" can never become a pilot called "Pitcher", and nothing here can invent a request.
//
// Every change is returned with its reason, so the log can say what was heard and what was used.

/// <summary>One line of corrections.json: words the transcriber writes, and what was meant.</summary>
public sealed class CorrectionEntry
{
    public string Heard { get; set; } = "";
    public string Meant { get; set; } = "";
}

/// <summary>One change made to a transcript, and why.</summary>
/// <param name="Source">"spelling", "corrections.json" or "callsign".</param>
public sealed record AppliedCorrection(string From, string To, string Source);

/// <summary>The transcript after correction, with every change that was made to it.</summary>
public sealed record CorrectedTranscript(string Text, IReadOnlyList<AppliedCorrection> Changes)
{
    public bool Changed => Changes.Count > 0;

    /// <summary>For the log: "bogie -> bogey (spelling), Mobeus -> Mobius (callsign)".</summary>
    public string Describe() => string.Join(", ", Changes.Select(c => $"{c.From} -> {c.To} ({c.Source})"));
}

/// <summary>Loads and saves corrections.json, next to config.json.</summary>
public static class CorrectionBook
{
    public const string FileName = "corrections.json";

    /// <summary>
    /// The shortest "heard" that is applied. Two letters occur inside every other sentence; a
    /// correction that fired on "on" or "to" would rewrite half the traffic.
    /// </summary>
    public const int MinHeardLetters = 3;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>Writes the list back, backing up the previous version first.</summary>
    public static void Save(string path, List<CorrectionEntry> entries)
    {
        BackupUtils.BackupBeforeWrite(path);
        File.WriteAllText(path, JsonSerializer.Serialize(entries, JsonOptions));
    }

    /// <summary>
    /// The list, or an empty one written to disk when there is none yet. Empty by default: a
    /// correction is a decision about one server's traffic, and nothing a fresh install could
    /// guess.
    /// </summary>
    public static List<CorrectionEntry> LoadOrCreateDefault(string path)
    {
        if (!File.Exists(path))
        {
            try
            {
                File.WriteAllText(path, "[]");
                Logger.Log($"No {FileName} was found. An empty one was created: {Path.GetFullPath(path)}");
            }
            catch (Exception ex)
            {
                Logger.Log($"WARNING: Could not create {FileName} ({ex.Message}) - no corrections will be used.");
            }
            return new List<CorrectionEntry>();
        }

        try
        {
            var entries = JsonSerializer.Deserialize<List<CorrectionEntry>>(File.ReadAllText(path), JsonOptions)
                          ?? new List<CorrectionEntry>();
            return entries
                .Where(e => e != null)
                .Select(e => new CorrectionEntry { Heard = (e.Heard ?? "").Trim(), Meant = (e.Meant ?? "").Trim() })
                .ToList();
        }
        catch (Exception ex)
        {
            Logger.Log($"WARNING: {FileName} could not be read ({ex.Message}) - no corrections will be used.");
            return new List<CorrectionEntry>();
        }
    }

    /// <summary>Why an entry is not applied, or null when it is fine.</summary>
    public static string? Problem(CorrectionEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.Heard)) return "nothing to look for";
        if (entry.Heard.Count(char.IsLetterOrDigit) < MinHeardLetters)
            return $"\"{entry.Heard}\" is too short - it would match inside ordinary words";
        if (string.Equals(entry.Heard.Trim(), entry.Meant.Trim(), StringComparison.OrdinalIgnoreCase))
            return "heard and meant are the same";
        return null;
    }

    /// <summary>
    /// The request a correction turns its words into, if any - shown in the editor, because that is
    /// the one kind of correction that changes what the bot does rather than how it spells.
    /// </summary>
    public static string? MakesRequest(CorrectionEntry entry, IEnumerable<string?> requestTriggers) =>
        TriggerMatcher.FindMatch(entry.Meant, requestTriggers.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t!))
            is { } trigger && TriggerMatcher.FindMatch(entry.Heard, new[] { trigger }) == null
            ? trigger
            : null;
}

/// <summary>Corrects a transcript. Pure: the same input always gives the same output.</summary>
public static class TranscriptFixer
{
    /// <summary>
    /// How transcribers spell radio words they do not know. Each entry is another spelling of the
    /// SAME word - spaces, dots, an "ie" for a "ey" - and never one word for another: "pitcher" for
    /// "picture" is a mishearing, and turning mishearings into requests is corrections.json's job,
    /// where a person decides it. SpeechUnderstandingTests holds every entry to that rule.
    /// </summary>
    public static IReadOnlyList<(string Heard, string Meant)> Spellings { get; } = new[]
    {
        ("bogie dope", "bogey dope"),
        ("bogy dope", "bogey dope"),
        ("bogie", "bogey"),
        ("bogies", "bogeys"),
        ("bulls eye", "bullseye"),
        ("bull's eye", "bullseye"),
        ("bulls-eye", "bullseye"),
        ("bull seye", "bullseye"),
        ("a t i s", "ATIS"),
        ("a.t.i.s.", "ATIS"),
        ("a.t.i.s", "ATIS"),
        ("b r a a", "BRAA"),
        ("b.r.a.a.", "BRAA"),
        ("r t b", "RTB"),
        ("r.t.b.", "RTB"),
        ("radio czech", "radio check"),
        ("check-in", "check in"),
        ("checking-in", "checking in"),
        ("check-out", "check out"),
        ("checking-out", "checking out"),
        ("cancel threat-circle", "cancel threat circle"),
        ("threat-circle", "threat circle"),
    };

    /// <summary>
    /// The shortest callsign word that is ever corrected towards. Shorter names sit within one
    /// letter of too many ordinary words to be a safe target.
    /// </summary>
    public const int MinCallsignLetters = 5;

    /// <summary>
    /// Runs all three steps.
    /// </summary>
    /// <param name="transcript">What the transcriber returned.</param>
    /// <param name="spelling">Step 1 and 3 together - CorrectTranscripts. corrections.json applies either way.</param>
    /// <param name="corrections">corrections.json.</param>
    /// <param name="callsigns">The callsigns in play: the bot's own and everybody's on SRS.</param>
    /// <param name="protectedPhrases">Every request phrase and answer word - never touched by step 3.</param>
    public static CorrectedTranscript Apply(
        string? transcript,
        bool spelling,
        IEnumerable<CorrectionEntry>? corrections,
        IEnumerable<string>? callsigns,
        IEnumerable<string?>? protectedPhrases)
    {
        var text = transcript ?? "";
        var changes = new List<AppliedCorrection>();
        if (text.Trim().Length == 0) return new CorrectedTranscript(text, changes);

        if (spelling)
        {
            foreach (var (heard, meant) in Spellings)
                text = ReplacePhrase(text, heard, meant, "spelling", changes);
        }

        foreach (var entry in corrections ?? Array.Empty<CorrectionEntry>())
        {
            if (CorrectionBook.Problem(entry) != null) continue;
            text = ReplacePhrase(text, entry.Heard.Trim(), entry.Meant.Trim(), CorrectionBook.FileName, changes);
        }

        if (spelling)
            text = FixCallsigns(text, callsigns, protectedPhrases, changes);

        return new CorrectedTranscript(text, changes);
    }

    /// <summary>Replaces every whole-word, case-insensitive occurrence of a phrase.</summary>
    private static string ReplacePhrase(string text, string heard, string meant, string source, List<AppliedCorrection> changes)
    {
        if (heard.Length == 0) return text;

        // Spaces in the phrase match any run of spaces, so "bulls  eye" is still "bulls eye".
        var body = string.Join(@"\s+", heard.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape));
        var prefix = char.IsLetterOrDigit(heard[0]) ? @"(?<![\w'])" : "";
        var suffix = char.IsLetterOrDigit(heard[^1]) ? @"(?![\w'])" : "";
        var pattern = new Regex(prefix + body + suffix, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        return pattern.Replace(text, m =>
        {
            changes.Add(new AppliedCorrection(m.Value, meant, source));
            return meant;
        });
    }

    private static readonly Regex Word = new(@"[A-Za-z]+", RegexOptions.CultureInvariant);

    /// <summary>
    /// Step 3. A word, or two words written together, that is within a letter or two of the word
    /// part of a callsign in play becomes that callsign - "Mobeus 1-1" becomes "Mobius 1-1" and
    /// "dark star" becomes "Darkstar". Only when exactly one callsign is that close, and never for
    /// a word that belongs to a request phrase or to a callsign that does.
    /// </summary>
    private static string FixCallsigns(string text, IEnumerable<string>? callsigns, IEnumerable<string?>? protectedPhrases,
        List<AppliedCorrection> changes)
    {
        var protectedWords = new HashSet<string>(
            (protectedPhrases ?? Array.Empty<string?>())
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .SelectMany(p => Word.Matches(p!).Select(m => m.Value)),
            StringComparer.OrdinalIgnoreCase);

        var names = (callsigns ?? Array.Empty<string>())
            .SelectMany(c => Word.Matches(PilotNames.StripTags(c)).Select(m => m.Value))
            .Where(w => w.Length >= MinCallsignLetters && !protectedWords.Contains(w))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (names.Count == 0) return text;

        var words = Word.Matches(text).ToList();
        var replacements = new List<(int Start, int Length, string From, string To)>();

        for (var i = 0; i < words.Count; i++)
        {
            var single = words[i];

            // Two words written apart that are one name: "dark star", "spring field".
            if (i + 1 < words.Count && OnlySpaceBetween(text, single, words[i + 1]))
            {
                var pair = words[i + 1];
                if (!protectedWords.Contains(single.Value) && !protectedWords.Contains(pair.Value))
                {
                    var joined = single.Value + pair.Value;
                    var pairHit = Closest(joined, names);

                    // "mobius one" is a name and a number, not two halves of one name.
                    if (pairHit != null && !names.Contains(single.Value, StringComparer.OrdinalIgnoreCase))
                    {
                        var from = text.Substring(single.Index, pair.Index + pair.Length - single.Index);
                        replacements.Add((single.Index, from.Length, from, pairHit));
                        i++;
                        continue;
                    }
                }
            }

            if (single.Length < MinCallsignLetters || protectedWords.Contains(single.Value)) continue;
            // Already a name - in any case. Capitals are not what decides whether a pilot is found.
            if (names.Contains(single.Value, StringComparer.OrdinalIgnoreCase)) continue;

            var hit = Closest(single.Value, names);
            if (hit != null)
                replacements.Add((single.Index, single.Length, single.Value, hit));
        }

        if (replacements.Count == 0) return text;

        var builder = new StringBuilder(text);
        foreach (var r in replacements.OrderByDescending(r => r.Start))
        {
            builder.Remove(r.Start, r.Length).Insert(r.Start, r.To);
            changes.Add(new AppliedCorrection(r.From, r.To, "callsign"));
        }
        return builder.ToString();
    }

    private static bool OnlySpaceBetween(string text, Match left, Match right)
    {
        var gap = text.Substring(left.Index + left.Length, right.Index - left.Index - left.Length);
        return gap.Length > 0 && gap.All(c => c == ' ');
    }

    /// <summary>
    /// The one name the word is close to, or null when none is - or more than one is, because
    /// picking between two pilots on a guess is worse than leaving the word alone.
    /// </summary>
    internal static string? Closest(string word, IReadOnlyList<string> names)
    {
        var w = word.ToLowerInvariant();
        string? best = null;
        var bestDistance = int.MaxValue;
        var tie = false;

        foreach (var name in names)
        {
            var n = name.ToLowerInvariant();
            if (w == n) return name;

            // Same first letter, or the same sound - a transcriber gets the start of a name right
            // far more often than not, and two names apart in both are not one name misheard.
            if (w[0] != n[0] && Soundex(w) != Soundex(n)) continue;

            var allowed = n.Length >= 8 ? 2 : 1;
            var distance = Distance(w, n);
            if (distance > allowed) continue;

            if (distance < bestDistance) { best = name; bestDistance = distance; tie = false; }
            else if (distance == bestDistance) tie = true;
        }

        return tie ? null : best;
    }

    /// <summary>Edit distance: insertions, deletions and substitutions.</summary>
    internal static int Distance(string a, string b)
    {
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) previous[j] = j;

        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
            }
            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }

    /// <summary>American Soundex: the first letter and three digits for the consonant sounds that follow.</summary>
    internal static string Soundex(string word)
    {
        var letters = word.Where(char.IsLetter).Select(char.ToUpperInvariant).ToArray();
        if (letters.Length == 0) return "";

        static char Code(char c) => c switch
        {
            'B' or 'F' or 'P' or 'V' => '1',
            'C' or 'G' or 'J' or 'K' or 'Q' or 'S' or 'X' or 'Z' => '2',
            'D' or 'T' => '3',
            'L' => '4',
            'M' or 'N' => '5',
            'R' => '6',
            'H' or 'W' => '-',
            _ => '0',
        };

        var result = new StringBuilder().Append(letters[0]);
        var last = Code(letters[0]);
        foreach (var c in letters.Skip(1))
        {
            var code = Code(c);
            if (code == '-') continue;
            if (code != '0' && code != last) result.Append(code);
            last = code;
            if (result.Length == 4) break;
        }

        return result.ToString().PadRight(4, '0');
    }
}

/// <summary>One transcript the bot heard and did not understand, with how often.</summary>
public sealed class ReviewEntry
{
    public string Heard { get; set; } = "";
    public int Count { get; set; }
    public DateTime LastUtc { get; set; }
}

/// <summary>
/// The transmissions the bot heard but could not answer, kept in speech-review.json for the config
/// editor - which is where they turn into corrections. The bot already counts them for the log
/// (SpeechQuality); this keeps the words, grouped, so the commonest misses are at the top.
/// </summary>
public static class SpeechReview
{
    public const string FileName = "speech-review.json";

    /// <summary>Enough to show what keeps going wrong; a list longer than this is not read.</summary>
    public const int MaxEntries = 50;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    /// <summary>The list on disk, or an empty one. Never throws: it is a convenience.</summary>
    public static List<ReviewEntry> Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return new List<ReviewEntry>();
            return JsonSerializer.Deserialize<List<ReviewEntry>>(File.ReadAllText(path), JsonOptions) ?? new List<ReviewEntry>();
        }
        catch (Exception)
        {
            return new List<ReviewEntry>();
        }
    }

    /// <summary>Writes the list through a temporary file, so the editor never reads half of it.</summary>
    public static void Save(string path, List<ReviewEntry> entries)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(entries, JsonOptions));
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>
    /// Adds one miss. The same words heard again - any case, any punctuation - count up the
    /// existing entry; the list is kept commonest first and cut at <see cref="MaxEntries"/>.
    /// </summary>
    public static List<ReviewEntry> Add(List<ReviewEntry> entries, string heard, DateTime nowUtc)
    {
        var key = Key(heard);
        if (key.Length == 0) return entries;

        var existing = entries.FirstOrDefault(e => Key(e.Heard) == key);
        if (existing != null)
        {
            existing.Count++;
            existing.LastUtc = nowUtc;
            existing.Heard = heard.Trim();
        }
        else
        {
            entries.Add(new ReviewEntry { Heard = heard.Trim(), Count = 1, LastUtc = nowUtc });
        }

        return entries
            .OrderByDescending(e => e.Count)
            .ThenByDescending(e => e.LastUtc)
            .Take(MaxEntries)
            .ToList();
    }

    /// <summary>The entries no correction covers yet - the ones still worth looking at.</summary>
    public static List<ReviewEntry> Open(IEnumerable<ReviewEntry> entries, IEnumerable<CorrectionEntry>? corrections)
    {
        var heard = (corrections ?? Array.Empty<CorrectionEntry>())
            .Where(c => CorrectionBook.Problem(c) == null)
            .Select(c => c.Heard)
            .ToList();

        return entries
            .Where(e => !heard.Any(h => TriggerMatcher.FindMatch(e.Heard, new[] { h }) != null))
            .ToList();
    }

    /// <summary>The comparison form: lower case, letters, digits and single spaces.</summary>
    internal static string Key(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var builder = new StringBuilder(text.Length);
        foreach (var c in text.ToLowerInvariant())
            builder.Append(char.IsLetterOrDigit(c) ? c : ' ');
        return Regex.Replace(builder.ToString(), @"\s+", " ").Trim();
    }
}
