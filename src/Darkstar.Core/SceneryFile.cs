using System.Text;

namespace Darkstar;

/// <summary>One object of a map's scenery. <paramref name="Along"/> is its own Z axis as (x, z): on a sign, the reading direction.</summary>
public readonly record struct SceneryObject(string Model, MapPoint Position, MapPoint Along);

/// <summary>
/// Picks objects out of a terrain's scenery file, <c>Mods\terrains\&lt;map&gt;\Scenes\*.scn5</c>: every
/// building, tree - and taxiway sign - DCS places on the map. Read here from the DCS installation on
/// this machine, never copied.
///
/// THE FORMAT IS NOT DOCUMENTED by Eagle Dynamics. What this reader knows of it comes from the notes
/// of the dcs-terrain project (github.com/tritiumgg/dcs-terrain, MIT). A table of contents runs up to
/// the "data base"; in it a list of model names, then nodes, each naming the arrays that hold its
/// objects' models, places and axes. Nodes are found by their pattern, since what lies between them
/// is not known.
///
/// The files are large (1 GB for the Caucasus, 2 GB for the Persian Gulf) with tens of millions of
/// objects, so nothing is loaded whole: the table goes by in windows, and of the arrays only the
/// model numbers are read for every node, the rest where a wanted model turns up.
/// </summary>
public static class SceneryFile
{
    private const int Window = 32 << 20;

    /// <summary>From a node's matrix to its header, and more than the longest header (8 arrays) takes.</summary>
    private const int Before = 160, Beyond = 1024;

    private sealed record ArrayAt(long Offset, long Size);

    private sealed record Node(int Count, double X, double Z, ArrayAt Models, ArrayAt Places, ArrayAt Axes);

    /// <exception cref="InvalidDataException">The file is not one this reader knows.</exception>
    public static List<SceneryObject> Read(string path, Func<string, bool> wanted, IProgress<double>? progress = null, CancellationToken token = default)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16);
        return Read(file, wanted, progress, token);
    }

    internal static List<SceneryObject> Read(Stream file, Func<string, bool> wanted, IProgress<double>? progress = null, CancellationToken token = default)
    {
        var head = Load(file, 0, (int)Math.Min(file.Length, Window));
        if (head.Length < 64) throw new InvalidDataException("not a scenery file");
        var data = BitConverter.ToInt64(head, 8);
        var at = 32;
        var kind = Text(head, ref at, 64);
        if (kind != "landscape5::Scene5File" || data < 64 || data > file.Length)
            throw new InvalidDataException($"not a scenery file this version knows ({kind})");
        var version = Number(head, ref at);
        if (version is not (8 or 9)) throw new InvalidDataException($"scenery file version {version} is not known");

        var count = Number(head, ref at);
        if (count is < 1 or > 65536) throw new InvalidDataException($"{count} models");
        var names = new string[count];
        for (var i = 0; i < count; i++) names[i] = Text(head, ref at, 256);
        if (Number(head, ref at) != count) throw new InvalidDataException("the list of models does not add up");
        var afterModels = at + 24L * count;

        var pick = names.Select(wanted).ToArray();
        var found = new List<SceneryObject>();
        if (!pick.Contains(true)) return found;

        var nodes = Nodes(file, afterModels, data, version, token);
        if (nodes.Count == 0) throw new InvalidDataException("no objects found");

        byte[] models = Array.Empty<byte>(), places = Array.Empty<byte>(), axes = Array.Empty<byte>();
        var axisSize = version == 8 ? 8 : 12;
        for (var k = 0; k < nodes.Count; k++)
        {
            if (k % 256 == 0)
            {
                token.ThrowIfCancellationRequested();
                progress?.Report((double)k / nodes.Count);
            }

            var node = nodes[k];
            Fill(file, data + node.Models.Offset, ref models, 4 * node.Count);
            var loaded = false;
            for (var i = 0; i < node.Count; i++)
            {
                var word = BitConverter.ToUInt32(models, 4 * i);
                var model = version == 8 ? word : word & 0xffff; // version 9 keeps options in the upper half
                if (model >= names.Length || !pick[model]) continue;
                if (!loaded)
                {
                    Fill(file, data + node.Places.Offset, ref places, 12 * node.Count);
                    Fill(file, data + node.Axes.Offset, ref axes, axisSize * node.Count);
                    loaded = true;
                }

                var position = new MapPoint(node.X + BitConverter.ToSingle(places, 12 * i), node.Z + BitConverter.ToSingle(places, 12 * i + 8));
                double x, z; // the object's X axis; its Z axis is at right angles to that
                if (version == 8)
                    (x, z) = (BitConverter.ToSingle(axes, 8 * i), BitConverter.ToSingle(axes, 8 * i + 4));
                else
                    (x, z) = ((BitConverter.ToUInt16(axes, 12 * i) - 32768) / 32767.0, (BitConverter.ToUInt16(axes, 12 * i + 4) - 32768) / 32767.0);
                found.Add(new SceneryObject(names[model], position, new MapPoint(-z, x)));
            }
        }
        return found;
    }

    /// <summary>Every node between the list of models and the data.</summary>
    private static List<Node> Nodes(Stream file, long from, long data, int version, CancellationToken token)
    {
        var nodes = new List<Node>();
        var next = from + Before; // where the next header can be, in the file
        while (next + 12 <= data)
        {
            token.ThrowIfCancellationRequested();
            var start = next - Before;
            var b = Load(file, start, (int)Math.Min(Before + (long)Window + Beyond, data - start));
            var last = start + b.Length >= data ? b.Length - 12 : Before + Window - 1;
            var i = Before;
            while (i <= last)
            {
                if (b[i] == 2 && NodeAt(b, i, version, file.Length - data, out var node) is { } end)
                {
                    if (node != null) nodes.Add(node);
                    i = end;
                }
                else i++;
            }
            next = start + i;
        }
        return nodes;
    }

    /// <summary>Where the node whose header is at <paramref name="p"/> ends, or null when there is none.</summary>
    private static int? NodeAt(byte[] b, int p, int version, long dataLength, out Node? node)
    {
        node = null;
        if (BitConverter.ToUInt32(b, p) != 2) return null;
        var count = BitConverter.ToUInt32(b, p + 4);
        var arrays = BitConverter.ToUInt32(b, p + 8);
        if (count == 0 || arrays is < 1 or > 8) return null;

        ArrayAt? models = null, places = null, axes = null;
        var q = p + 12;
        for (var k = 0; k < arrays; k++)
        {
            // u32 1, the name, format and size of an element, a flag, the bytes and where they are
            if (q + 8 > b.Length || BitConverter.ToUInt32(b, q) != 1) return null;
            var length = BitConverter.ToUInt32(b, q + 4);
            if (length is < 1 or > 32 || q + 8 + length + 22 > b.Length) return null;
            var name = Encoding.ASCII.GetString(b, q + 8, (int)length);
            if (!name.All(c => c is >= 'A' and <= 'Z' or '_') || name[0] == '_') return null;
            q += 8 + (int)length;
            var array = new ArrayAt(BitConverter.ToUInt32(b, q + 16) | (long)BitConverter.ToUInt16(b, q + 20) << 32, BitConverter.ToInt64(b, q + 8));
            if (name == (version == 8 ? "TYPE" : "TYPE_OPTIONS")) models = array;
            else if (name == "P") places = array;
            else if (name == (version == 8 ? "AXISX" : "AXIS")) axes = array;
            q += 22;
        }

        bool Holds(ArrayAt? a, int size) => a != null && a.Size == (long)size * count && a.Offset + a.Size <= dataLength;
        if (count < 20_000_000 && Holds(models, 4) && Holds(places, 12) && Holds(axes, version == 8 ? 8 : 12))
            node = new Node((int)count, BitConverter.ToDouble(b, p - Before + 96), BitConverter.ToDouble(b, p - Before + 112), models!, places!, axes!);
        return q;
    }

    private static int Number(byte[] b, ref int at)
    {
        if (at + 4 > b.Length) throw new InvalidDataException("the file ends early");
        at += 4;
        return BitConverter.ToInt32(b, at - 4);
    }

    private static string Text(byte[] b, ref int at, int longest)
    {
        var length = Number(b, ref at);
        if (length < 1 || length > longest || at + length > b.Length) throw new InvalidDataException("not a scenery file this version knows");
        at += length;
        return Encoding.UTF8.GetString(b, at - length, length);
    }

    private static byte[] Load(Stream file, long at, int count)
    {
        var bytes = new byte[count];
        file.Seek(at, SeekOrigin.Begin);
        file.ReadExactly(bytes, 0, count);
        return bytes;
    }

    /// <summary>Reads into a buffer that only ever grows: one per array instead of one per node.</summary>
    private static void Fill(Stream file, long at, ref byte[] into, int count)
    {
        if (into.Length < count) into = new byte[count];
        file.Seek(at, SeekOrigin.Begin);
        file.ReadExactly(into, 0, count);
    }
}
