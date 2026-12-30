using Grpc.Core;
using Grpc.Net.Client;
using RurouniJones.Dcs.Grpc.V0.Common;
using RurouniJones.Dcs.Grpc.V0.Mission;

namespace Darkstar;

/// <summary>
/// Aircraft lost in the mission, from DCS-gRPC's event stream, for the threat circle's splash
/// calls (<see cref="ThreatCircleCalls.Splash"/>).
///
/// Its own subscription, like <see cref="DcsFlightEvents"/>: DCS-gRPC hands every subscriber every
/// event, and the tower, the F10 menu and this fail and reconnect independently. Only kill, crash
/// and dead are kept. Unit-lost is left out on purpose: it is not certain to mean destroyed, and
/// "splash" for an aircraft that merely left the mission would be a lie on the radio.
/// </summary>
public static class DcsCombatEvents
{
    /// <summary>Yields every loss of a unit for as long as the stream holds.</summary>
    public static async IAsyncEnumerable<CombatEvent> StreamAsync(GrpcChannel channel, Metadata headers,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var mission = new MissionService.MissionServiceClient(channel);
        using var stream = mission.StreamEvents(new StreamEventsRequest(), headers, cancellationToken: cancellationToken);

        while (await stream.ResponseStream.MoveNext(cancellationToken))
        {
            var current = stream.ResponseStream.Current;
            if (current == null) continue;

            var loss = current.EventCase switch
            {
                StreamEventsResponse.EventOneofCase.Kill =>
                    FromKill(current.Kill.Target, current.Kill.Initiator),
                StreamEventsResponse.EventOneofCase.Crash => FromLoss(current.Crash.Initiator),
                StreamEventsResponse.EventOneofCase.Dead => FromLoss(current.Dead.Initiator),
                _ => null,
            };

            if (loss != null) yield return loss;
        }
    }

    /// <summary>A kill: the target is the victim, the initiator the shooter (if it was a unit).</summary>
    internal static CombatEvent? FromKill(Target? target, Initiator? shooter)
    {
        if (target?.TargetCase != Target.TargetOneofCase.Unit || target.Unit == null) return null;

        var victim = target.Unit;
        var killer = shooter?.InitiatorCase == Initiator.InitiatorOneofCase.Unit ? shooter.Unit : null;

        return new CombatEvent(
            victim.Name ?? "",
            victim.Type ?? "",
            DcsFlightEvents.CoalitionNumber(victim.Coalition),
            IsAircraft(victim),
            killer?.Name,
            killer == null ? 0 : DcsFlightEvents.CoalitionNumber(killer.Coalition));
    }

    /// <summary>A crash or death: the initiator is the one lost; who did it is not said.</summary>
    internal static CombatEvent? FromLoss(Initiator? initiator)
    {
        if (initiator?.InitiatorCase != Initiator.InitiatorOneofCase.Unit || initiator.Unit == null) return null;

        var unit = initiator.Unit;
        return new CombatEvent(unit.Name ?? "", unit.Type ?? "", DcsFlightEvents.CoalitionNumber(unit.Coalition), IsAircraft(unit));
    }

    private static bool IsAircraft(Unit unit) =>
        unit.Group?.Category is GroupCategory.Airplane or GroupCategory.Helicopter;
}
