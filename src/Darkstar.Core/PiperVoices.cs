using System.Globalization;
using System.Text.RegularExpressions;

namespace Darkstar;

/// <summary>
/// One Piper voice the config editor offers for download, with what its model card says about it.
/// </summary>
/// <param name="Model">The file name without extension, e.g. <c>en_US-ryan-medium</c> - language_REGION-speaker-quality.</param>
/// <param name="Gender">"Male" or "Female", as heard; Piper's own files do not say.</param>
/// <param name="License">The dataset licence as the voice's MODEL_CARD states it.</param>
/// <param name="NonCommercial">True when that licence rules out commercial use.</param>
public sealed record PiperCatalogVoice(string Model, string Gender, string License, bool NonCommercial = false)
{
    private string[] Parts => Model.Split('-');

    /// <summary>"en_US".</summary>
    public string Region => Parts[0];

    /// <summary>"en".</summary>
    public string Language => Region.Split('_')[0];

    /// <summary>"ryan", "northern_english_male".</summary>
    public string Speaker => Parts.Length > 1 ? Parts[1] : Model;

    /// <summary>"medium".</summary>
    public string Quality => Parts.Length > 2 ? Parts[2] : "";

    /// <summary>"en-US", the way the rest of the editor writes a culture.</summary>
    public string Culture => Region.Replace('_', '-');

    /// <summary>The folder the voice lives in on Hugging Face, e.g. <c>en/en_US/ryan/medium/</c>.</summary>
    public string RepositoryPath => $"{Language}/{Region}/{Speaker}/{Quality}/";

    public string ModelUrl => PiperVoices.VoicesBaseUrl + RepositoryPath + Model + ".onnx";
    public string ConfigUrl => PiperVoices.VoicesBaseUrl + RepositoryPath + Model + ".onnx.json";
    public string ModelCardUrl => PiperVoices.ModelCardBaseUrl + RepositoryPath + "MODEL_CARD";

    /// <summary>"piper:en_US-ryan-medium" - what goes into a Voice field.</summary>
    public string VoiceName => PiperVoices.VoiceNameOf(Model);

    /// <summary>"ryan (en-US, male)" for a list.</summary>
    public string Describe() => $"{Speaker.Replace('_', ' ')} ({Culture}, {Gender.ToLowerInvariant()})";
}

/// <summary>
/// Piper: neural text-to-speech that runs on this PC (https://github.com/rhasspy/piper, MIT).
/// Far more natural than the SAPI5 voices ExternalAudio speaks with, no account, no network while
/// speaking. Optional: a voice field that says <c>piper:en_US-ryan-medium</c> speaks with Piper,
/// every other name keeps going to ExternalAudio as before.
///
/// HOW IT REACHES THE RADIO: Piper writes a WAV, <see cref="PiperAudio"/> turns that into Ogg
/// Vorbis, and DCS-SR-ExternalAudio.exe sends the file (<c>--file</c>, which takes only MP3 or Ogg).
/// So SRS still sees the official tool and nothing else - the protocol stays its problem.
///
/// WHICH VERSIONS, AND WHY PINNED: the last Piper with a ready-made Windows executable is
/// 2023.11.14-2; its successor (piper1-gpl, 1.5 and later) ships as a Python package only. The
/// voices on Hugging Face have since been retrained for 1.5 ("Requires Piper 1.5 or higher" on
/// their model cards) with options the old executable does not know. The archived Piper's own
/// voice list links them at the repository's <c>v1.0.0</c> tag, and so does this: that is the set
/// built for that executable. Downloading from <c>main</c> instead would fetch voices that load
/// and then sound wrong.
/// </summary>
public static class PiperVoices
{
    /// <summary>What marks a voice field as a Piper voice.</summary>
    public const string Prefix = "piper:";

    public const string Release = "2023.11.14-2";
    public const string DownloadUrl = "https://github.com/rhasspy/piper/releases/download/" + Release + "/piper_windows_amd64.zip";

    /// <summary>The voices' revision on Hugging Face - see the class summary for why not <c>main</c>.</summary>
    public const string VoicesRevision = "v1.0.0";
    public const string VoicesBaseUrl = "https://huggingface.co/rhasspy/piper-voices/resolve/" + VoicesRevision + "/";
    public const string ModelCardBaseUrl = "https://huggingface.co/rhasspy/piper-voices/blob/" + VoicesRevision + "/";

    /// <summary>
    /// Piper's folder inside the bot's own folder, beside logs\, recordings\ and models\ - never
    /// anywhere else, so everything that belongs to the bot on a server is in one place. Inside
    /// it: piper.exe with its DLLs and espeak-ng-data, <see cref="VoicesFolderName"/> and
    /// <see cref="TempFolderName"/>.
    /// </summary>
    public const string FolderName = "piper";
    public const string VoicesFolderName = "voices";

    /// <summary>
    /// The WAV and Ogg files of the moment. Here rather than in %TEMP%, which for the bot running
    /// as a service is the service account's own temp folder somewhere under C:\Windows.
    /// </summary>
    public const string TempFolderName = "temp";
    public const string ExeName = "piper.exe";

    /// <summary>Roughly, for the download buttons: a medium voice is about 63 MB, Piper itself about 21 MB.</summary>
    public const int VoiceSizeMb = 63;
    public const int PiperSizeMb = 21;

    /// <summary>Faster than 0.5 is gabble, slower than 1.5 drags; outside that the setting is a typo.</summary>
    public const double MinLengthScale = 0.5, MaxLengthScale = 1.5;

    /// <summary>
    /// The voices offered for download, licences as their model cards at <see cref="VoicesRevision"/>
    /// state them. English first, US then British, men before women - the order a controller voice
    /// is usually picked in - and one German voice. Medium quality throughout: "high" is three times
    /// the size and inaudible over an AM radio.
    /// </summary>
    public static readonly IReadOnlyList<PiperCatalogVoice> Catalog = new PiperCatalogVoice[]
    {
        new("en_US-joe-medium", "Male", "CC0"),
        new("en_US-bryce-medium", "Male", "public domain"),
        new("en_US-norman-medium", "Male", "public domain (LibriVox)"),
        new("en_US-ryan-medium", "Male", "CC BY-NC-SA 4.0", NonCommercial: true),
        new("en_US-hfc_male-medium", "Male", "CC BY-NC-SA 4.0", NonCommercial: true),
        new("en_US-ljspeech-medium", "Female", "public domain"),
        new("en_US-kristin-medium", "Female", "public domain (LibriVox)"),
        new("en_US-amy-medium", "Female", "see model card (Mimic 3)"),
        new("en_US-lessac-medium", "Female", "Blizzard 2013 licence", NonCommercial: true),
        new("en_US-hfc_female-medium", "Female", "CC BY-NC-SA 4.0", NonCommercial: true),
        new("en_GB-northern_english_male-medium", "Male", "CC BY-SA 4.0"),
        new("en_GB-alan-medium", "Male", "see model card (Mimic 3)"),
        new("en_GB-alba-medium", "Female", "CC BY 4.0"),
        new("en_GB-cori-medium", "Female", "public domain (LibriVox)"),
        new("de_DE-thorsten-medium", "Male", "CC0"),
    };

    private static readonly Regex ModelPattern = new(@"^[a-z]{2,3}_[A-Z]{2}-[a-z0-9_]+-(x_low|low|medium|high)$", RegexOptions.CultureInvariant);

    /// <summary>Whether a voice field means Piper.</summary>
    public static bool IsPiper(string? voice) =>
        voice != null && voice.TrimStart().StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>"piper:en_US-ryan-medium" -> "en_US-ryan-medium". Only for names <see cref="IsPiper"/> accepts.</summary>
    public static string ModelOf(string voice) => voice.Trim()[Prefix.Length..].Trim();

    public static string VoiceNameOf(string model) => Prefix + model.Trim();

    /// <summary>
    /// Whether a model name has Piper's shape. Also what keeps a voice field from naming a file
    /// outside the voices folder: no slashes, no dots, no "..".
    /// </summary>
    public static bool IsValidModelName(string? model) => model != null && ModelPattern.IsMatch(model);

    /// <summary>The catalogue entry for a model, or null for one downloaded by hand.</summary>
    public static PiperCatalogVoice? Find(string model) =>
        Catalog.FirstOrDefault(v => string.Equals(v.Model, model, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The Piper folder of a bot folder - the folder config.json is in, which the bot (also as a
    /// service) and the editor already share. Not a setting: a Piper somewhere else is a Piper
    /// the service account may not reach, and a server with the bot's parts in three places.
    /// </summary>
    public static string FolderIn(string botFolder) => Path.Combine(botFolder, FolderName);

    public static string ExePath(string folder) => Path.Combine(folder, ExeName);
    public static string VoicesFolder(string folder) => Path.Combine(folder, VoicesFolderName);
    public static string TempFolder(string folder) => Path.Combine(folder, TempFolderName);
    public static string ModelPath(string folder, string model) => Path.Combine(VoicesFolder(folder), model + ".onnx");
    public static string ConfigPath(string folder, string model) => ModelPath(folder, model) + ".json";

    /// <summary>Whether a voice is on disk: Piper needs the .onnx and its .onnx.json side by side.</summary>
    public static bool IsInstalled(string folder, string model) =>
        File.Exists(ModelPath(folder, model)) && File.Exists(ConfigPath(folder, model));

    /// <summary>
    /// The Piper voices in the voices folder, as entries for the editor's voice lists. Sorted the
    /// catalogue's way, hand-downloaded ones after it. A folder that does not exist is no voices.
    /// </summary>
    public static List<TtsVoice> Installed(string folder)
    {
        var voices = new List<TtsVoice>();
        try
        {
            var dir = VoicesFolder(folder);
            if (!Directory.Exists(dir)) return voices;

            var models = Directory.GetFiles(dir, "*.onnx")
                .Select(Path.GetFileNameWithoutExtension)
                .Where(m => m != null && IsValidModelName(m) && File.Exists(ConfigPath(folder, m)))
                .Cast<string>()
                .OrderBy(m => Find(m) is { } known ? Catalog.ToList().IndexOf(known) : int.MaxValue)
                .ThenBy(m => m, StringComparer.Ordinal);

            foreach (var model in models)
            {
                var known = Find(model);
                voices.Add(new TtsVoice(VoiceNameOf(model), model.Split('-')[0].Replace('_', '-'), known?.Gender ?? ""));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An unreadable folder lists nothing; the editor says Piper is not set up.
        }
        return voices;
    }

    /// <summary>
    /// What stands between a Piper voice and the radio, as a sentence that says what to do - or
    /// null when Piper and the voice are both there.
    /// </summary>
    public static string? Problem(string folder, string voice)
    {
        var model = IsPiper(voice) ? ModelOf(voice) : voice.Trim();

        if (!IsValidModelName(model))
            return $"\"{voice.Trim()}\" is not a Piper voice name - it should look like piper:en_US-joe-medium.";
        if (!File.Exists(ExePath(folder)))
            return $"Piper is not installed in {folder} - download it on CH5 Speech, Piper voices.";
        if (!IsInstalled(folder, model))
            return $"The Piper voice {model} is not downloaded (looked in {VoicesFolder(folder)}) - download it on CH5 Speech, Piper voices.";
        return null;
    }

    /// <summary>
    /// Every Piper voice the configuration uses: the global voice, the towers', the radios'
    /// own and the pilot voice - for the bot to check once at startup instead of finding out on the first call.
    /// </summary>
    public static List<string> UsedBy(AppConfig config) =>
        new[] { config.VoiceName, config.TowerVoiceName, config.F10EchoVoice }
            .Concat((config.Radios ?? new List<RadioConfig>()).Select(r => r.Voice))
            .Where(IsPiper)
            .Select(v => v!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>The speaking pace as Piper wants it on its command line, clamped to something sensible.</summary>
    public static string LengthScaleArgument(double lengthScale) =>
        Math.Clamp(double.IsFinite(lengthScale) ? lengthScale : 1.0, MinLengthScale, MaxLengthScale)
            .ToString("0.###", CultureInfo.InvariantCulture);
}

/// <summary>
/// Where Piper is and how fast it speaks - what the bot's sender and the editor's Listen buttons
/// both need. The folder is always <see cref="PiperVoices.FolderIn"/> the bot's folder.
/// </summary>
public sealed record PiperSetup(string Folder, double LengthScale)
{
    public static PiperSetup From(AppConfig config, string botFolder) =>
        new(PiperVoices.FolderIn(botFolder), config.PiperLengthScale);

    public string Exe => PiperVoices.ExePath(Folder);

    public string TempFolder => PiperVoices.TempFolder(Folder);

    public string ModelPath(string voice) => PiperVoices.ModelPath(Folder, PiperVoices.ModelOf(voice));

    public string? Problem(string voice) => PiperVoices.Problem(Folder, voice);
}
