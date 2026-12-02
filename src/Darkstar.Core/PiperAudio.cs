using OggVorbisEncoder;

namespace Darkstar;

/// <summary>
/// From Piper's WAV to a file DCS-SR-ExternalAudio.exe can send. Its <c>--file</c> takes MP3 or Ogg
/// Vorbis at 16 kHz or more and nothing else, and Piper writes 16-bit mono WAV at the voice's own
/// rate (22050 Hz for every medium voice). Ogg because a pure .NET encoder exists for it
/// (OggVorbisEncoder, MIT): no ffmpeg to install, no native DLL, nothing to go missing on a server.
/// </summary>
public static class PiperAudio
{
    /// <summary>ExternalAudio refuses anything slower (it resamples down to this itself).</summary>
    public const int MinSampleRate = 16000;

    /// <summary>
    /// Silence added after the speech. The encoder's last packet can be marked a little short, and
    /// a decoder then drops what it thinks is padding; this makes sure that is silence and not the
    /// end of the last word - "angels twenty" must not arrive as "angels twen".
    /// </summary>
    public const double TailSeconds = 0.3;

    /// <summary>
    /// Vorbis quality, -0.1 to 1. 0.4 is about 64 kbit/s at 22 kHz mono - far above what an AM
    /// radio passes, and still a file of a few dozen kilobytes per call.
    /// </summary>
    public const float Quality = 0.4f;

    private const int WriteChunk = 1024;

    /// <summary>The audio in a WAV file: its sample rate and its samples, mono.</summary>
    public sealed record Pcm(int SampleRate, short[] Samples)
    {
        public double Seconds => SampleRate > 0 ? Samples.Length / (double)SampleRate : 0;
    }

    /// <summary>
    /// Reads a 16-bit PCM WAV - what Piper writes - walking the chunks rather than assuming a
    /// 44-byte header, since a writer may put a LIST chunk first. Stereo is mixed down. Null for
    /// anything else, which then is a message rather than an exception.
    /// </summary>
    public static Pcm? ReadWav(byte[] wav)
    {
        if (wav.Length < 12 || Ascii(wav, 0) != "RIFF" || Ascii(wav, 8) != "WAVE") return null;

        int channels = 0, rate = 0, bits = 0, format = 0;
        var pos = 12;

        while (pos + 8 <= wav.Length)
        {
            var id = Ascii(wav, pos);
            var declared = BitConverter.ToUInt32(wav, pos + 4);
            var body = pos + 8;
            var remaining = wav.Length - body;

            // Some writers leave the data size at 0 or 0xFFFFFFFF when they could not seek back to
            // fill it in; the rest of the file is then the data. Any other chunk claiming more
            // than the file holds means the file is cut off.
            int available;
            if (declared <= (uint)remaining) available = (int)declared;
            else if (id == "data") available = remaining;
            else return null;
            if (id == "data" && declared == 0) available = remaining;
            var size = available;

            if (id == "fmt " && available >= 16)
            {
                format = BitConverter.ToInt16(wav, body);
                channels = BitConverter.ToInt16(wav, body + 2);
                rate = BitConverter.ToInt32(wav, body + 4);
                bits = BitConverter.ToInt16(wav, body + 14);
            }
            else if (id == "data")
            {
                // 1 = PCM, 0xFFFE = WAVE_FORMAT_EXTENSIBLE (still PCM for 16 bits).
                if ((format != 1 && format != unchecked((short)0xFFFE)) || bits != 16 || channels < 1 || rate <= 0) return null;

                var frames = available / (2 * channels);
                var samples = new short[frames];
                for (var i = 0; i < frames; i++)
                {
                    var sum = 0;
                    for (var c = 0; c < channels; c++)
                        sum += BitConverter.ToInt16(wav, body + (i * channels + c) * 2);
                    samples[i] = (short)(sum / channels);
                }
                return new Pcm(rate, samples);
            }

            pos = body + size + (size & 1);   // chunks are word-aligned
        }
        return null;
    }

    /// <summary>
    /// Encodes mono samples as Ogg Vorbis, with <see cref="TailSeconds"/> of silence after them.
    /// The sample rate must be one Vorbis has a setup for (8 to 50 kHz covers every Piper voice).
    /// </summary>
    public static byte[] EncodeOgg(Pcm pcm)
    {
        var tail = (int)(pcm.SampleRate * TailSeconds);
        var samples = new float[pcm.Samples.Length + tail];
        for (var i = 0; i < pcm.Samples.Length; i++) samples[i] = pcm.Samples[i] / 32768f;
        var channels = new[] { samples };

        using var output = new MemoryStream();

        var info = VorbisInfo.InitVariableBitRate(1, pcm.SampleRate, Quality);
        var stream = new OggStream(new Random().Next());

        var comments = new Comments();
        comments.AddTag("ENCODER", "Darkstar (Piper)");

        // Three header packets, then a page break: the Ogg Vorbis spec wants the audio to start
        // on a page of its own.
        stream.PacketIn(HeaderPacketBuilder.BuildInfoPacket(info));
        stream.PacketIn(HeaderPacketBuilder.BuildCommentsPacket(comments));
        stream.PacketIn(HeaderPacketBuilder.BuildBooksPacket(info));
        Flush(stream, output, force: true);

        var state = ProcessingState.Create(info);
        for (var offset = 0; offset < samples.Length; offset += WriteChunk)
        {
            state.WriteData(channels, Math.Min(WriteChunk, samples.Length - offset), offset);
            Drain(state, stream, output);
        }

        state.WriteEndOfStream();
        Drain(state, stream, output);
        Flush(stream, output, force: true);

        return output.ToArray();
    }

    private static void Drain(ProcessingState state, OggStream stream, Stream output)
    {
        while (!stream.Finished && state.PacketOut(out OggPacket packet))
        {
            stream.PacketIn(packet);
            Flush(stream, output, force: false);
        }
    }

    private static void Flush(OggStream stream, Stream output, bool force)
    {
        while (stream.PageOut(out OggPage page, force))
        {
            output.Write(page.Header, 0, page.Header.Length);
            output.Write(page.Body, 0, page.Body.Length);
        }
    }

    private static string Ascii(byte[] data, int offset) =>
        offset + 4 <= data.Length ? System.Text.Encoding.ASCII.GetString(data, offset, 4) : "";
}
