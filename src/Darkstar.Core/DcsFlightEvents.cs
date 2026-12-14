using Grpc.Core;
using Grpc.Net.Client;
using RurouniJones.Dcs.Grpc.V0.Common;
using RurouniJones.Dcs.Grpc.V0.Mission;

namespace Darkstar;

/// <summary>
/// Takeoffs and landings from DCS-gRPC's event stream, for <see cref="TowerCalls"/>.
///
/// Its own subscription rather than a share of the F10 menu's: DCS-gRPC hands every subscriber
/// every event, and the two features fail and reconnect independently - a dropped menu stream must
/// not silence the tower, nor the other way round. Everything except takeoff and land is skipped
/// at once, so the cost is one more stream of mostly ignored messages.
/// </summary>
public static class DcsFlightEvents
{
    /// <summary>
    /// Yields every takeoff and landing of a unit, for as long as the stream holds. Events without
    /// a unit (a weapon, a static object) are skipped; AI aircraft are not - they come out with an
    /// empty player name, and <see cref="TowerCalls"/> ignores them, so this stays a plain reader.
    /// </summary>
    public static async IAsyncEnumerable<TowerCalls.FlightEvent> StreamAsync(GrpcChannel channel, Metadata headers,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var mission = new MissionService.MissionServiceClient(channel);
        using var stream = mission.StreamEvents(new StreamEventsRequest(), headers, cancellationToken: cancellationToken);

        while (await stream.ResponseStream.MoveNext(cancellationToken))
        {
            var current = stream.ResponseStream.Current;
            if (current == null) continue;

            var flight = current.EventCase switch
            {
                StreamEventsResponse.EventOneofCase.Takeoff =>
                    From(TowerCalls.Kind.Departure, current.Takeoff.Initiator, current.Takeoff.Place),
                StreamEventsResponse.EventOneofCase.Land =>
                    From(TowerCalls.Kind.Arrival, current.Land.Initiator, current.Land.Place),
                _ => null,
            };

            if (flight != null) yield return flight;
        }
    }

    /// <summary>The event in the tower's terms, or null when it was not an aircraft at an airbase.</summary>
    internal static TowerCalls.FlightEvent? From(TowerCalls.Kind kind, Initiator? initiator, Airbase? place)
    {
        if (initiator?.InitiatorCase != Initiator.InitiatorOneofCase.Unit || initiator.Unit == null) return null;
        if (place == null || string.IsNullOrWhiteSpace(place.Name)) return null;   // off-field, e.g. a road

        var unit = initiator.Unit;
        return new TowerCalls.FlightEvent(
            kind,
            unit.HasPlayerName ? unit.PlayerName.Trim() : "",
            CoalitionNumber(unit.Coalition),
            place.Name,
            place.DisplayName ?? "",
            place.Category == AirbaseCategory.Airdrome);
    }

    /// <summary>DCS-gRPC's coalition as the rest of the bot numbers it: 1 red, 2 blue, 0 otherwise.</summary>
    public static int CoalitionNumber(Coalition coalition) => coalition switch
    {
        Coalition.Red => 1,
        Coalition.Blue => 2,
        _ => 0,
    };
}
