using RurouniJones.Dcs.Grpc.V0.Common;
using static Darkstar.Tests.Test;

namespace Darkstar.Tests;

/// <summary>
/// The tower that notices takeoffs and landings (TowerCalls, DcsFlightEvents): which tower speaks
/// for which airbase, who counts as listening, what is said - and the rules that keep it quiet:
/// AI traffic, pilots not on the frequency, touch-and-goes, bounces and duplicate events.
/// </summary>
internal static class TowerCallsTests
{
    public static void Run()
    {
        var config = new AppConfig();

        Section("Which tower speaks");

        var awacs = new TowerCalls.Radio(251_000_000, "Overlord", Airfield: false, Tactical: true);
        var batumi = new TowerCalls.Radio(133_000_000, "Batumi Tower", Airfield: true, Tactical: false);
        var senaki = new TowerCalls.Radio(133_500_000, "Senaki Tower", Airfield: true, Tactical: false);
        var generated = new List<TowerCalls.Radio> { awacs, batumi, senaki };

        Check("the airfield's own tower", TowerCalls.TowerFor("Batumi", "", true, generated, "Tower") == batumi);
        Check("named the way the generator names it - Senaki-Kolkhi is Senaki Tower",
            TowerCalls.TowerFor("Senaki-Kolkhi", "", true, generated, "Tower") == senaki);
        Check("spelling of a hand-typed callsign does not matter",
            TowerCalls.TowerFor("Batumi", "", true, new List<TowerCalls.Radio> { awacs, batumi with { Callsign = "BATUMI  tower" } }, "Tower") != null);
        Check("an airfield without its own tower among several: nobody - picking one would be a guess",
            TowerCalls.TowerFor("Kobuleti", "", true, generated, "Tower") == null);
        Check("two radios claiming one airfield: nobody either",
            TowerCalls.TowerFor("Batumi", "", true, new List<TowerCalls.Radio> { batumi, batumi with { FrequencyHz = 134_000_000 } }, "Tower") == null);

        var center = new TowerCalls.Radio(122_000_000, "Krasnodar-Center Tower", Airfield: true, Tactical: false);
        var pashkovsky = new TowerCalls.Radio(128_000_000, "Krasnodar-Pashkovsky Tower", Airfield: true, Tactical: false);
        Check("two airfields that shorten to the same callsign each have their own tower",
            TowerCalls.TowerFor("Krasnodar-Pashkovsky", "", true, new List<TowerCalls.Radio> { center, pashkovsky }, "Tower") == pashkovsky);

        var single = new List<TowerCalls.Radio> { awacs, new(133_000_000, "Tower", Airfield: true, Tactical: false) };
        Check("one airfield radio speaks for every airfield", TowerCalls.TowerFor("Kobuleti", "", true, single, "Tower")?.Callsign == "Tower");
        Check("but not at a FARP or on a ship", TowerCalls.TowerFor("FARP London", "", false, single, "Tower") == null);
        Check("no airfield radio, no tower", TowerCalls.TowerFor("Batumi", "", true, new List<TowerCalls.Radio> { awacs }, "Tower") == null);
        Check("no airbase (a road, a field), no tower", TowerCalls.TowerFor("", "", true, single, "Tower") == null);

        Section("Who is listening");

        var clients = new List<TuneInGreeting.ClientRadios>
        {
            new("g1", "Mobius 1-1", 2, new[] { 133_000_000.0, 251_000_000.0 }),
            new("g2", "[JG52] Springfield 2-1 | Reaper", 2, new[] { 251_000_000.0 }),
        };
        Check("the pilot on the tower frequency", TowerCalls.IsTunedTo(clients, "Mobius 1-1", 133_000_000, "|"));
        Check("in any spelling of the same name", TowerCalls.IsTunedTo(clients, "MOBIUS 11", 133_000_000, "|"));
        Check("not when they are elsewhere", !TowerCalls.IsTunedTo(clients, "Springfield 2-1 | Reaper", 133_000_000, "|"));
        Check("the handle identifies the pilot when the slot changed",
            TowerCalls.IsTunedTo(clients, "Enfield 1-1 | Reaper", 251_000_000, "|"));
        Check("a name SRS does not know counts as not listening", !TowerCalls.IsTunedTo(clients, "Colt 1-1", 133_000_000, "|"));
        Check("nor does an empty one", !TowerCalls.IsTunedTo(clients, "", 133_000_000, "|"));

        Section("What is said");

        var handoff = new RadioRoles.Handler(251_000_000, "Overlord");
        var departure = TowerCalls.Build(TowerCalls.Kind.Departure, "Mobius 1-1", "Batumi Tower", handoff, config);
        Eq("after takeoff: airborne, and where to go next", departure,
            $"{PilotNames.ForSpeech("Mobius 1-1")}, Batumi Tower, airborne. Contact Overlord on " +
            $"{RadioRoles.SpeakFrequency(251_000_000, config.DcsIntelSlowSpeech)}. Good day.");
        Eq("no single tactical radio: no handoff and no gap",
            TowerCalls.Build(TowerCalls.Kind.Departure, "Mobius 1-1", "Batumi Tower", null, config),
            $"{PilotNames.ForSpeech("Mobius 1-1")}, Batumi Tower, airborne. Good day.");
        Check("after landing: welcome back",
            TowerCalls.Build(TowerCalls.Kind.Arrival, "Mobius 1-1", "Batumi Tower", null, config)
                .Contains("Batumi Tower, welcome back", StringComparison.Ordinal));
        Check("an empty text switches that call off",
            TowerCalls.Build(TowerCalls.Kind.Arrival, "Mobius 1-1", "Batumi Tower", null, new AppConfig { TowerArrivalText = " " }) == "");
        Check("off by default - the bot talking without being asked is opt-in", !config.TowerCallsEnabled);

        Section("When it stays quiet");

        var t0 = new DateTime(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);
        var state = new TowerCalls.State();
        Check("a takeoff is called", state.ShouldCallDeparture("mobius11", t0));
        Check("the same event again a moment later is not", !state.ShouldCallDeparture("mobius11", t0.AddSeconds(5)));
        Check("another pilot's is", state.ShouldCallDeparture("colt11", t0.AddSeconds(5)));

        var landed = state.Landed("mobius11", t0.AddMinutes(30));
        Check("a landing is welcomed after the delay", state.ShouldWelcome("mobius11", landed, landed + TowerCalls.ArrivalDelay));

        var touch = state.Landed("mobius11", t0.AddMinutes(40));
        Check("a touch-and-go: the takeoff right after is not called",
            !state.ShouldCallDeparture("mobius11", touch.AddSeconds(6)));
        Check("and the welcome is dropped", !state.ShouldWelcome("mobius11", touch, touch + TowerCalls.ArrivalDelay));

        var first = state.Landed("mobius11", t0.AddMinutes(50));
        var bounce = state.Landed("mobius11", first.AddSeconds(2));
        Check("a bounced landing is welcomed once - the first welcome gives way to the later landing",
            !state.ShouldWelcome("mobius11", first, first + TowerCalls.ArrivalDelay)
            && state.ShouldWelcome("mobius11", bounce, bounce + TowerCalls.ArrivalDelay));
        Check("a takeoff well after landing is a departure again", state.ShouldCallDeparture("mobius11", bounce.AddMinutes(5)));

        Section("From the DCS event");

        var playerTakeoff = DcsFlightEvents.From(TowerCalls.Kind.Departure,
            new Initiator { Unit = new Unit { PlayerName = " Mobius 1-1 ", Coalition = Coalition.Blue } },
            new Airbase { Name = "Senaki-Kolkhi", DisplayName = "Senaki", Category = AirbaseCategory.Airdrome });
        Check("a player's takeoff at an airfield", playerTakeoff is
            { Kind: TowerCalls.Kind.Departure, PlayerName: "Mobius 1-1", Coalition: 2, AirbaseName: "Senaki-Kolkhi", IsAirdrome: true });
        var ai = DcsFlightEvents.From(TowerCalls.Kind.Arrival,
            new Initiator { Unit = new Unit { Coalition = Coalition.Red } },
            new Airbase { Name = "Maykop", Category = AirbaseCategory.Airdrome });
        Check("AI comes out without a player name - and red as 1", ai is { PlayerName: "", Coalition: 1 });
        Check("a ship is not an airfield", DcsFlightEvents.From(TowerCalls.Kind.Arrival,
            new Initiator { Unit = new Unit { PlayerName = "Mobius 1-1" } },
            new Airbase { Name = "CVN-74", Category = AirbaseCategory.Ship }) is { IsAirdrome: false });
        Check("no airbase: no event", DcsFlightEvents.From(TowerCalls.Kind.Departure,
            new Initiator { Unit = new Unit { PlayerName = "Mobius 1-1" } }, null) == null);
        Check("not a unit (a weapon, say): no event", DcsFlightEvents.From(TowerCalls.Kind.Departure,
            new Initiator { Weapon = new Weapon() }, new Airbase { Name = "Batumi" }) == null);

        Section("Wired in where it belongs");

        var bot = ReadSource("src/Darkstar.Bot/BotService.cs");
        Check("the bot reads takeoffs and landings from DCS-gRPC", bot.Contains("DcsFlightEvents.StreamAsync(channel, headers, stoppingToken)", StringComparison.Ordinal));
        Check("ignores AI traffic", bot.Contains("if (flight.PlayerName.Length == 0) continue;", StringComparison.Ordinal));
        Check("speaks only to a pilot SRS shows on the tower frequency",
            bot.Contains("TowerCalls.IsTunedTo(srsClients.Values, flight.PlayerName, tower.FrequencyHz", StringComparison.Ordinal));
        Check("lets a touch-and-go cancel the welcome",
            bot.Contains("await Task.Delay(TowerCalls.ArrivalDelay, stoppingToken);", StringComparison.Ordinal)
            && bot.Contains("towerState.ShouldWelcome(key, landedAt, DateTime.UtcNow)", StringComparison.Ordinal));
        Check("and queues behind the radio like any reply", bot.Contains("await TransmitAsync(session, text, token);", StringComparison.Ordinal));
        Check("CH4 has the switch and both texts", ReadSource("src/Darkstar.Gui/Pages/RadiosPanel.razor") is var panel
            && panel.Contains("Store.Config.TowerCallsEnabled = !Store.Config.TowerCallsEnabled", StringComparison.Ordinal)
            && panel.Contains("@bind=\"Store.Config.TowerDepartureText\"", StringComparison.Ordinal)
            && panel.Contains("@bind=\"Store.Config.TowerArrivalText\"", StringComparison.Ordinal));
    }
}
