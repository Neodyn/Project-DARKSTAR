using System.Text;
using RurouniJones.Dcs.Grpc.V0.Common;
using RurouniJones.Dcs.Grpc.V0.Mission;
using static Darkstar.Tests.Test;

namespace Darkstar.Tests;

/// <summary>
/// The work the bot no longer does: buffers that no longer move, files no longer read whole,
/// mission data no longer read again for every asker. Each one is only worth having if the
/// cheaper version gives the same answer as the expensive one, so that is mostly what is checked.
/// </summary>
internal static class PerformanceTests
{
    public static void Run()
    {
        Section("The pre-roll is a ring");

        var ring = new AudioRing(10);
        Check("an empty ring holds nothing", ring.Count == 0 && ring.ToArray().Length == 0);

        ring.Append(new byte[] { 1, 2, 3, 4 });
        ring.Append(new byte[] { 5, 6 });
        Check("below capacity it keeps everything, in order", ring.ToArray().SequenceEqual(new byte[] { 1, 2, 3, 4, 5, 6 }));

        ring.Append(new byte[] { 7, 8, 9, 10, 11, 12 });
        Check("past it, the oldest go first", ring.ToArray().SequenceEqual(new byte[] { 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 }),
            string.Join(",", ring.ToArray()));

        ring.Append(Enumerable.Range(20, 14).Select(i => (byte)i).ToArray());
        Check("a packet bigger than the ring leaves its own end", ring.ToArray().SequenceEqual(Enumerable.Range(24, 10).Select(i => (byte)i)));

        ring.Clear();
        Check("cleared is empty", ring.Count == 0);

        Check("capacity is whole samples, never half of one", new AudioRing(11).Capacity == 10 && new AudioRing(-4).Capacity == 0);
        Check("two seconds of 48 kHz PCM16", AudioRing.BytesForSeconds(2.0) == 192_000);
        Check("an odd number of bytes is rounded down to whole samples", AudioRing.BytesForSeconds(1.234567) % 2 == 0);
        var none = new AudioRing(0);
        none.Append(new byte[] { 1, 2 });
        Check("no pre-roll configured, nothing kept", none.Count == 0);

        // The same as the list it replaced, over many packets of varying size.
        var random = new Random(7);
        var model = new List<byte>();
        var compared = new AudioRing(1000);
        var same = true;
        for (var packet = 0; packet < 500 && same; packet++)
        {
            var data = new byte[random.Next(0, 400)];
            random.NextBytes(data);
            compared.Append(data);
            model.AddRange(data);
            if (model.Count > 1000) model.RemoveRange(0, model.Count - 1000);
            same = compared.ToArray().SequenceEqual(model);
        }
        Check("500 random packets: exactly what the list kept", same);

        Section("The log panel reads the end of the log");

        var folder = Path.Combine(Path.GetTempPath(), "darkstar-perf-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        try
        {
            var path = Path.Combine(folder, "darkstar_2026-12-22_10-00-00.log");
            var text = new StringBuilder();
            for (var i = 0; i < 5000; i++)
                text.Append("12:00:00 [Intel] line ").Append(i).Append(i % 7 == 0 ? " – Überprüfung €" : "").Append("\r\n");
            File.WriteAllText(path, text.ToString(), new UTF8Encoding(true));

            var all = LogFiles.ReadAllLinesShared(path);
            var tail = LogFiles.ReadLastLinesShared(path, 40);
            Check("the same forty lines as reading everything", tail.SequenceEqual(all.Skip(all.Count - 40)), tail.LastOrDefault() ?? "");

            var smallChunks = LogFiles.ReadLastLinesShared(path, 40, firstChunkBytes: 16);
            Check("also when the first chunk is far too small", smallChunks.SequenceEqual(all.Skip(all.Count - 40)));

            Check("more lines asked for than there are: all of them, without the byte order mark",
                LogFiles.ReadLastLinesShared(path, 10_000).SequenceEqual(all));

            File.AppendAllText(path, "12:00:01 a line still being written");
            var partial = LogFiles.ReadLastLinesShared(path, 2);
            Check("a last line without its line break is still a line",
                partial.Count == 2 && partial[1] == "12:00:01 a line still being written", string.Join(" | ", partial));

            var empty = Path.Combine(folder, "empty.log");
            File.WriteAllText(empty, "");
            Check("an empty log is no lines", LogFiles.ReadLastLinesShared(empty, 40).Count == 0);

            var store = ReadSource("src/Darkstar.Gui/ConfigStore.cs");
            Check("the config editor uses it", store.Contains("LogFiles.ReadLastLinesShared(newest, maxLines)", StringComparison.Ordinal)
                                               && !store.Contains("LogFiles.ReadAllLinesShared(newest)", StringComparison.Ordinal));
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); } catch { /* best effort */ }
        }

        Section("Mission data read once, not once per asker");

        var intel = ReadSource("src/Darkstar.Core/DcsIntelService.cs");
        Check("the hostile aircraft are shared for two seconds",
            intel.Contains("AirContactsMaxAge = TimeSpan.FromSeconds(2)", StringComparison.Ordinal));
        Check("also with a read still running - a threat circle sweep asks for every circle at once",
            intel.Contains("read = entry.Read;", StringComparison.Ordinal));
        Check("the shared read is not cancelled by one caller; each stops waiting on its own token",
            intel.Contains("hostile, CancellationToken.None);", StringComparison.Ordinal) && intel.Contains("return read.WaitAsync(token);", StringComparison.Ordinal));
        Check("a failed read is not shared", intel.Contains("!entry.Read.IsFaulted && !entry.Read.IsCanceled", StringComparison.Ordinal));

        var airfield = ReadSource("src/Darkstar.Core/DcsAirfieldService.cs");
        Check("the airfields are kept per mission, with the runways",
            airfield.Contains("_airfieldCacheSession == session && ReferenceEquals(runways, _runwayCache)", StringComparison.Ordinal));
        Check("every caller gets its own copy", airfield.Contains("return new List<Airfield>(cached);", StringComparison.Ordinal));

        Section("The live air picture");

        // Streamed rather than asked for - and only trusted once the snapshot it starts with is through.
        var feed = new LiveAirPicture.Feed(GroupCategory.Airplane);
        var c0 = new DateTime(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);
        Check("not connected: not live", !feed.IsLive(c0));

        feed.Connected(c0);
        Check("just connected: not live yet - the snapshot may still be coming", !feed.IsLive(c0.AddMilliseconds(500)));

        StreamUnitsResponse UnitUpdate(string name, Coalition side, double lat, GroupCategory category = GroupCategory.Airplane) => new()
        {
            Unit = new Unit
            {
                Name = name, Type = "MiG-29A", Coalition = side,
                Position = new Position { Lat = lat, Lon = 42, Alt = 6000 },
                Group = new Group { Name = name, Category = category },
            }
        };

        feed.Apply(UnitUpdate("Bandit 1", Coalition.Red, 43.0), c0.AddMilliseconds(600));
        feed.Apply(UnitUpdate("Colt 1-1", Coalition.Blue, 42.0), c0.AddMilliseconds(610));
        Check("during the burst: still not live", !feed.IsLive(c0.AddMilliseconds(900)));
        Check("a second of quiet after it: live", feed.IsLive(c0.AddMilliseconds(1700)));
        Check("and live it stays, however quiet the sky", feed.IsLive(c0.AddMinutes(10)));

        Check("each side sees only the other's aircraft",
            feed.Of(Coalition.Red).Single().UnitName == "Bandit 1" && feed.Of(Coalition.Blue).Single().UnitName == "Colt 1-1");

        feed.Apply(UnitUpdate("Bandit 1", Coalition.Red, 43.5), c0.AddMinutes(11));
        Check("a move replaces the old position", feed.Of(Coalition.Red).Single().Lat == 43.5 && feed.Count == 2);

        feed.Apply(new StreamUnitsResponse { Gone = new StreamUnitsResponse.Types.UnitGone { Name = "Bandit 1" } }, c0.AddMinutes(12));
        Check("gone is gone", !feed.Of(Coalition.Red).Any());

        feed.Apply(new StreamUnitsResponse { Unit = new Unit { Name = "No position", Coalition = Coalition.Red } }, c0.AddMinutes(12));
        Check("a unit without a position is not a contact", !feed.Of(Coalition.Red).Any());

        feed.Disconnected();
        Check("dropped: not live, and nothing left to answer from", !feed.IsLive(c0.AddMinutes(13)) && feed.Count == 0);

        var noHelicopters = new LiveAirPicture.Feed(GroupCategory.Helicopter);
        noHelicopters.Connected(c0);
        Check("a mission without helicopters sends nothing: not live at once...", !noHelicopters.IsLive(c0.AddSeconds(5)));
        Check("...but after the warm-up limit, an empty sky is the truth", noHelicopters.IsLive(c0 + LiveAirPicture.WarmUpLimit));

        Check("helicopters come out as helicopters",
            DcsIntelService.ToContact(UnitUpdate("Hind", Coalition.Red, 43, GroupCategory.Helicopter).Unit).IsHelicopter);

        var intelSource = ReadSource("src/Darkstar.Core/DcsIntelService.cs");
        Check("the intel service reads the stream while it is live, and the mission otherwise",
            intelSource.Contains("if (LivePicture is { IsLive: true } live)", StringComparison.Ordinal) &&
            intelSource.Contains("return Task.FromResult(live.Aircraft(hostile, _config.DcsIntelIncludeHelicopters));", StringComparison.Ordinal));
        var botSource = ReadSource("src/Darkstar.Bot/BotService.cs");
        Check("no stream where only the AWACS's own sensors count",
            botSource.Contains("\"AwacsOnly\", StringComparison.OrdinalIgnoreCase))", StringComparison.Ordinal) &&
            botSource.Contains("intel.LivePicture = new LiveAirPicture(config);", StringComparison.Ordinal));

        Section("A mission without the AWACS");

        // The fallback to mission data was always right; the log line on every request and every
        // threat circle sweep was not. Said once, looked for again every minute, its return said once.
        var awacs = new DcsIntelService.AwacsAvailability();
        var t0 = new DateTime(2026, 12, 23, 12, 0, 0, DateTimeKind.Utc);
        Check("a unit never tried is tried", awacs.ShouldTry("Darkstar", t0));
        Check("its first failure is the one to log", awacs.NoteFailure("Darkstar", t0));
        Check("then it is left alone - no failing call, no line", !awacs.ShouldTry("Darkstar", t0.AddSeconds(30)));
        Check("until a minute has passed", awacs.ShouldTry("Darkstar", t0 + DcsIntelService.AwacsAvailability.RetryInterval));
        Check("failing again is not logged again", !awacs.NoteFailure("Darkstar", t0.AddSeconds(60)));
        Check("a renamed unit is a new question, tried at once", awacs.ShouldTry("Magic", t0.AddSeconds(61)));
        Check("when it is back, that is worth a line", awacs.NoteSuccess("Darkstar"));
        Check("but only once", !awacs.NoteSuccess("Darkstar") && awacs.ShouldTry("Darkstar", t0.AddSeconds(62)));
        Check("and a unit that never went missing never says it is back", !new DcsIntelService.AwacsAvailability().NoteSuccess("Darkstar"));
        Check("missing again later is logged again", awacs.NoteFailure("Darkstar", t0.AddHours(1)));

        var both = DcsIntelService.PlanContactSource(ContactSourceMode.AwacsThenMissionData, "Darkstar");
        Check("by default the sensors first, the mission as the fallback", both.TryAwacs && both.AllowMissionData);
        Check("without a unit name only the mission", DcsIntelService.PlanContactSource(ContactSourceMode.AwacsThenMissionData, " ") is { TryAwacs: false, AllowMissionData: true });
        Check("AWACS only without a unit is a configuration error, not an empty sky",
            DcsIntelService.PlanContactSource(ContactSourceMode.AwacsOnly, "").ConfigurationError != null);

        Check("the intel service asks before it calls, and logs a repeat only to the debug log",
            intel.Contains("if (plan.TryAwacs && !_awacs.ShouldTry(awacsUnit, DateTime.UtcNow))", StringComparison.Ordinal) &&
            intel.Contains("var first = _awacs.NoteFailure(awacsUnit, DateTime.UtcNow);", StringComparison.Ordinal) &&
            intel.Contains("still not readable ({ex.StatusCode}) - using mission data.", StringComparison.Ordinal));
        Check("with AWACS only, a missing unit is still no tactical data, not a clean picture",
            intel.Contains("Source = $\"AWACS '{awacsUnit}' sensors (not in the mission)\"", StringComparison.Ordinal));

        Section("Nothing built for nobody");

        var srs = ReadSource("src/Darkstar.Bot/SrsConnection.cs");
        var guard = srs.IndexOf("if (Logger.IsDebugEnabled)\n                    {", StringComparison.Ordinal);
        if (guard < 0) guard = srs.IndexOf("if (Logger.IsDebugEnabled)\r\n                    {", StringComparison.Ordinal);
        var dump = srs.IndexOf("DumpForensics(result.Buffer);", StringComparison.Ordinal);
        Check("the hex dump of an unreadable packet is only built for the debug log", guard > 0 && dump > guard, $"{guard} / {dump}");

        var opus = ReadSource("src/Darkstar.Bot/OpusCodec.cs");
        Check("no Opus encoder: ExternalAudio encodes the replies", !opus.Contains("CreateEncoder", StringComparison.Ordinal));

        var bot = ReadSource("src/Darkstar.Bot/BotService.cs");
        Check("the pre-roll is no longer shifted with RemoveRange",
            ReadSource("src/Darkstar.Core/RadioListener.cs").Contains("speaker.Transmission.Append(pcm);", StringComparison.Ordinal) &&
            !bot.Contains("RemoveRange(0", StringComparison.Ordinal));
    }
}
