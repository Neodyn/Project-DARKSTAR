using System.Text.Json;
using Vosk;

namespace Darkstar;

/// <summary>
/// Goes over a transmission again in which the wake word was not heard, this time listening for
/// nothing else.
///
/// The detector transcribes: every word of English competes, and a wake word in an accent loses
/// against whatever ordinary words come closest. That is why a recording can hold a wake word any
/// person hears clearly and the detector still misses it. Here the recogniser may only choose
/// between the wake word and "something else" (<c>[unk]</c>).
///
/// It finds more, and it is wrong more often - so a find is never answered as it is. It sends the
/// transmission to the transcription engine, and <see cref="KeyedRequest"/> decides from the text.
///
/// Runs once per missed transmission, over a recording that is already complete, and off the
/// receive loop. Needs a model whose word graph is built at run time: the small ones. The large
/// ones hold theirs ready-made and ignore the restriction (<see cref="IsSupported"/>).
/// </summary>
public sealed class HotwordSecondLook
{
    private const int FrameBytes = 960 * 2; // 20 ms at 48 kHz, as everywhere else

    private readonly Model _model;
    private readonly string _grammar;
    private readonly HotwordAudioFilter _filter;
    private readonly bool _autoGain;
    private readonly System.Text.RegularExpressions.Regex _keywordRegex;

    private HotwordSecondLook(Model model, IReadOnlyList<string> spellings, HotwordAudioFilter filter, bool autoGain)
    {
        _model = model;
        _grammar = JsonSerializer.Serialize(spellings.Append("[unk]"));
        _filter = filter;
        _autoGain = autoGain;
        _keywordRegex = HotwordVariants.BuildRegex(spellings);
    }

    /// <summary>Null when this model cannot do it, or knows no spelling of the wake word.</summary>
    public static HotwordSecondLook? Create(Model model, string modelPath, IReadOnlyList<string> acceptedPhrases,
        HotwordAudioFilter filter, bool autoGain)
    {
        if (!IsSupported(modelPath)) return null;

        // Only words the model knows. Vosk drops the others from the list without a word, and what
        // is left of "adler horst" would then be listened for on its own.
        var spellings = WakeWordVocabulary.Spellings(acceptedPhrases, word => VoskHotwordDetector.Knows(model, word));
        return spellings.Count == 0 ? null : new HotwordSecondLook(model, spellings, filter, autoGain);
    }

    /// <summary>Whether the model's word graph can be replaced: it then comes in two parts.</summary>
    public static bool IsSupported(string modelPath)
    {
        var path = VoskModelCheck.Check(modelPath).ResolvedPath;
        return path != null &&
               (File.Exists(Path.Combine(path, "graph", "HCLr.fst")) || File.Exists(Path.Combine(path, "HCLr.fst")));
    }

    /// <summary>Whether the wake word is in this transmission (PCM16, 48 kHz mono).</summary>
    public bool Hears(byte[] pcm16Mono48k)
    {
        using var recognizer = new VoskRecognizer(_model, DecimatingLowPass.OutputSampleRate, _grammar);
        var lowPass = _filter == HotwordAudioFilter.LowPass ? new DecimatingLowPass() : null;
        var autoGain = _autoGain ? new SpeechAutoGain() : null;

        for (var offset = 0; offset + 2 <= pcm16Mono48k.Length; offset += FrameBytes)
        {
            var frame = pcm16Mono48k.AsSpan(offset, Math.Min(FrameBytes, pcm16Mono48k.Length - offset)).ToArray();
            autoGain?.Process(frame);

            var samples = lowPass != null ? lowPass.Process(frame) : DecimatingLowPass.AverageDecimate(frame);
            if (samples.Length > 0 && recognizer.AcceptWaveform(samples, samples.Length) &&
                _keywordRegex.IsMatch(VoskHotwordDetector.ExtractText(recognizer.Result(), isFinal: true)))
                return true;
        }

        var tail = new byte[DecimatingLowPass.OutputSampleRate / 5 * 2]; // see VoskHotwordDetector.EndTransmission
        recognizer.AcceptWaveform(tail, tail.Length);
        return _keywordRegex.IsMatch(VoskHotwordDetector.ExtractText(recognizer.FinalResult(), isFinal: true));
    }
}
