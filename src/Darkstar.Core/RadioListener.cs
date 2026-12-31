namespace Darkstar;

/// <summary>Hears a wake word in one speaker's audio.</summary>
public interface IHotwordDetector
{
    /// <summary>
    /// Receives consecutive PCM16 chunks (48 kHz mono) of one speaker's transmission. Returns true
    /// as soon as the wake word has been recognised.
    /// </summary>
    bool ProcessAudio(byte[] pcm16Mono48k);

    /// <summary>
    /// The transmission is over: recognises what was still in the pipeline, forgets the speaker, and
    /// is ready for the next one. True if the wake word was in that last part.
    /// </summary>
    bool EndTransmission();

    /// <summary>What was recognised in the current transmission, or in the last one that ended.</summary>
    string Heard { get; }
}

/// <summary>What happened on a radio - see <see cref="RadioListener"/>.</summary>
public enum ListenEventKind
{
    /// <summary>The wake word was recognised; a recording has begun.</summary>
    Detected,

    /// <summary>The recording is complete and can be worked on.</summary>
    Finished,

    /// <summary>A transmission ended without the wake word.</summary>
    Missed,
}

/// <param name="SpeakerId">The SRS client GUID.</param>
/// <param name="Audio">The recording (Finished) or the whole transmission (Missed); empty for Detected.</param>
/// <param name="Heard">What the recogniser made of it (Detected and Missed).</param>
/// <param name="AtTheEnd">Detected: only in the last part of the transmission, after the pilot had let go.</param>
/// <param name="ByTimeout">Finished: because no more audio came, rather than because it went quiet.</param>
public sealed record ListenEvent(ListenEventKind Kind, string SpeakerId, string SpeakerName, int Coalition,
    byte[] Audio, string Heard = "", bool AtTheEnd = false, bool ByTimeout = false);

/// <summary>
/// Listens on one radio: who is talking, whether they said the wake word, and what they said after it.
///
/// <b>Every speaker is heard on their own.</b> SRS sends each client's audio as packets of its own.
/// They used to go into one recogniser per radio, so two pilots talking at once arrived there as
/// twenty milliseconds of one, twenty of the other - noise to it, and both calls were lost. The
/// recording had the same fault: whoever talked over a request was cut into it.
///
/// <b>A transmission has an end.</b> SRS sends nothing at all once the key is released: no silence,
/// just no packets. The recogniser therefore never learned that anybody had finished. The last few
/// tenths of a second stayed in its pipeline until somebody else keyed up - so a short call went
/// unheard, or was "heard" in the next pilot's first packet and answered to the wrong pilot - and
/// the next pilot's first word was glued to the previous pilot's last. Here a gap in the packets
/// ends the transmission: what is left is recognised at once, and the next starts afresh.
///
/// <b>Only a pressed transmit key is heard.</b> There is no microphone here and nothing running in
/// between: a speaker exists from their first packet until the gap, and SRS sends packets only while
/// somebody transmits on the frequency.
///
/// Pure logic with the clock passed in; the recogniser is behind <see cref="IHotwordDetector"/>.
/// Thread-safe: audio comes in on the receive loop, <see cref="Tick"/> on the watchdog.
/// </summary>
public sealed class RadioListener
{
    /// <summary>No packet from a speaker for this long and their transmission is over. Longer than network jitter.</summary>
    public static readonly TimeSpan TransmissionGap = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// The most speakers heard at once on one radio, each with a recogniser of their own. More than
    /// this talking over each other is not a call anybody could answer.
    /// </summary>
    public const int MaxSpeakers = 4;

    /// <summary>
    /// How much of a transmission is kept while the wake word has not been heard. All of a normal
    /// one: a wake word found only at the end needs the request in front of it, and a saved miss is
    /// useless without its beginning, which is where the wake word is.
    /// </summary>
    public const double LongestTransmissionSeconds = 20;

    /// <summary>Mean absolute level below which a packet counts as silence.</summary>
    private const int SilenceLevel = 500;

    private readonly Func<IHotwordDetector> _newDetector;
    private readonly int _preRollBytes;
    private readonly int _silentPacketsToStop;
    private readonly TimeSpan _noAudioTimeout;

    private readonly object _lock = new();
    private readonly Dictionary<string, Speaker> _speakers = new(StringComparer.Ordinal);
    private readonly Stack<Ear> _idleEars = new();
    private volatile int _recordings;

    /// <param name="newDetector">
    /// Makes one recogniser. The first is made here, so that a problem shows at startup; more only
    /// when pilots really talk at the same time.
    /// </param>
    /// <param name="preRollSeconds">Audio kept from before the wake word was recognised.</param>
    /// <param name="silentPacketsToStop">So many silent packets in a row end a recording.</param>
    /// <param name="noAudioTimeout">No audio at all for this long ends one too - the usual case, the key was released.</param>
    public RadioListener(Func<IHotwordDetector> newDetector, double preRollSeconds, int silentPacketsToStop, TimeSpan noAudioTimeout)
    {
        _newDetector = newDetector;
        _preRollBytes = AudioRing.BytesForSeconds(preRollSeconds);
        _silentPacketsToStop = silentPacketsToStop;
        _noAudioTimeout = noAudioTimeout;
        _idleEars.Push(new Ear(newDetector()));
    }

    /// <summary>True while anybody's request is being recorded on this radio.</summary>
    public bool IsRecording => _recordings > 0;

    /// <summary>One packet from one speaker. Returns what it led to, in order; usually nothing.</summary>
    public IReadOnlyList<ListenEvent> Hear(string speakerId, string speakerName, int coalition, byte[] pcm, DateTime now)
    {
        if (pcm.Length < 2) return Array.Empty<ListenEvent>();

        lock (_lock)
        {
            List<ListenEvent>? events = null;

            // A gap the watchdog has not come round to yet still separates two transmissions.
            if (_speakers.TryGetValue(speakerId, out var speaker) && !StillTalking(speaker, now, ref events))
                speaker = null;

            if (speaker == null)
            {
                if (_speakers.Count >= MaxSpeakers) return Result(events);
                speaker = new Speaker(speakerId, _idleEars.Count > 0 ? _idleEars.Pop() : new Ear(_newDetector()));
                _speakers[speakerId] = speaker;
            }

            speaker.Name = speakerName;
            speaker.Coalition = coalition;
            speaker.LastHeard = now;

            if (speaker.Recording is { } recording)
            {
                recording.AddRange(pcm);
                speaker.SilentPackets = IsSilent(pcm) ? speaker.SilentPackets + 1 : 0;
                if (speaker.SilentPackets >= _silentPacketsToStop)
                    Finish(speaker, byTimeout: false, ref events);
                return Result(events);
            }

            speaker.Transmission.Append(pcm);
            if (speaker.Detector.ProcessAudio(pcm))
                Start(speaker, _preRollBytes, atTheEnd: false, ref events);

            return Result(events);
        }
    }

    /// <summary>Ends the transmissions and recordings nobody has sent audio for. Call a few times a second.</summary>
    public IReadOnlyList<ListenEvent> Tick(DateTime now)
    {
        lock (_lock)
        {
            if (_speakers.Count == 0) return Array.Empty<ListenEvent>();

            List<ListenEvent>? events = null;
            foreach (var speaker in _speakers.Values.ToArray())
                StillTalking(speaker, now, ref events);
            return Result(events);
        }
    }

    /// <summary>
    /// Applies the time since a speaker's last packet. False when that ended their transmission and
    /// they are no longer tracked.
    /// </summary>
    private bool StillTalking(Speaker speaker, DateTime now, ref List<ListenEvent>? events)
    {
        var quiet = now - speaker.LastHeard;

        if (speaker.Recording == null)
        {
            if (quiet < TransmissionGap) return true;

            if (!speaker.Detector.EndTransmission())
            {
                // Whatever follows an answered request in the same transmission is not a miss.
                if (!speaker.Answered)
                    Add(ref events, new ListenEvent(ListenEventKind.Missed, speaker.Id, speaker.Name, speaker.Coalition,
                        speaker.Transmission.ToArray(), speaker.Detector.Heard));
                Forget(speaker);
                return false;
            }

            // Recognised only now that the rest came through - "Overlord, radio check" is over
            // before the recogniser is. The whole transmission is the request.
            Start(speaker, speaker.Transmission.Count, atTheEnd: true, ref events);
        }

        // A pilot who keys up again within the timeout carries on with the same request.
        if (quiet <= _noAudioTimeout) return true;

        Finish(speaker, byTimeout: true, ref events);
        speaker.Detector.EndTransmission();
        Forget(speaker);
        return false;
    }

    private void Start(Speaker speaker, int bytesFromBefore, bool atTheEnd, ref List<ListenEvent>? events)
    {
        speaker.Recording = new List<byte>(speaker.Transmission.Last(bytesFromBefore));
        speaker.Transmission.Clear();
        speaker.SilentPackets = 0;
        _recordings++;
        Add(ref events, new ListenEvent(ListenEventKind.Detected, speaker.Id, speaker.Name, speaker.Coalition,
            Array.Empty<byte>(), speaker.Detector.Heard, AtTheEnd: atTheEnd));
    }

    private void Finish(Speaker speaker, bool byTimeout, ref List<ListenEvent>? events)
    {
        var audio = speaker.Recording!.ToArray();
        speaker.Recording = null;
        speaker.Answered = true;
        _recordings--;
        Add(ref events, new ListenEvent(ListenEventKind.Finished, speaker.Id, speaker.Name, speaker.Coalition,
            audio, ByTimeout: byTimeout));
    }

    private void Forget(Speaker speaker)
    {
        _speakers.Remove(speaker.Id);
        speaker.Transmission.Clear();
        _idleEars.Push(speaker.Ear);
    }

    private static void Add(ref List<ListenEvent>? events, ListenEvent item) => (events ??= new List<ListenEvent>()).Add(item);

    private static IReadOnlyList<ListenEvent> Result(List<ListenEvent>? events) =>
        events ?? (IReadOnlyList<ListenEvent>)Array.Empty<ListenEvent>();

    internal static bool IsSilent(byte[] pcm16)
    {
        var samples = pcm16.Length / 2;
        if (samples == 0) return true;

        long sum = 0;
        for (var i = 0; i < samples; i++)
            sum += Math.Abs((int)BitConverter.ToInt16(pcm16, i * 2));
        return sum / samples < SilenceLevel;
    }

    /// <summary>
    /// Whether a client's audio is to be listened to, or is the bot's own voice coming back.
    ///
    /// The bot used to be deaf on a radio for as long as it was talking there, plus the time
    /// ExternalAudio takes to start and stop. That kept it from answering itself, and lost every
    /// pilot who called in that time - or right after it, their first word cut off. The bot's voice
    /// can be told apart instead: ExternalAudio connects as a new client, under the bot's name, for
    /// each transmission. So nothing is listened to that carries the bot's name; and while it is
    /// transmitting, nothing from a client it has not known since before it began - which also holds
    /// when a name was changed through ExternalAudioExtraArgs.
    /// </summary>
    /// <param name="knownSince">When the client was first seen on the server; null if it never was.</param>
    /// <param name="transmittingSince">When the bot started its current transmission on this radio; null if it is not talking.</param>
    public static bool IsPilot(string? name, DateTime? knownSince, string botName, DateTime? transmittingSince)
    {
        if (string.Equals(name, botName, StringComparison.OrdinalIgnoreCase)) return false;
        return transmittingSince == null || knownSince < transmittingSince;
    }

    /// <summary>A recogniser and the buffer beside it, reused from one transmission to the next.</summary>
    private sealed class Ear
    {
        private AudioRing? _transmission;

        public Ear(IHotwordDetector detector) => Detector = detector;

        public IHotwordDetector Detector { get; }

        /// <summary>Two megabytes, so only made for a radio somebody talks on - a map has dozens of towers.</summary>
        public AudioRing Transmission => _transmission ??= new AudioRing(AudioRing.BytesForSeconds(LongestTransmissionSeconds));
    }

    private sealed class Speaker
    {
        public Speaker(string id, Ear ear)
        {
            Id = id;
            Ear = ear;
        }

        public string Id { get; }
        public Ear Ear { get; }
        public IHotwordDetector Detector => Ear.Detector;
        public string Name = "";
        public int Coalition;
        public DateTime LastHeard;

        /// <summary>The transmission so far, while the wake word has not been heard.</summary>
        public AudioRing Transmission => Ear.Transmission;

        /// <summary>The request, once it has.</summary>
        public List<byte>? Recording;

        public int SilentPackets;

        /// <summary>This transmission has already led to a request.</summary>
        public bool Answered;
    }
}
