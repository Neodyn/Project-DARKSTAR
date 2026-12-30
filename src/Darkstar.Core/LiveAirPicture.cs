using System.Collections.Concurrent;
using Grpc.Core;
using RurouniJones.Dcs.Grpc.V0.Common;
using RurouniJones.Dcs.Grpc.V0.Mission;

namespace Darkstar;

/// <summary>
/// Every aircraft in the mission, kept current by DCS-gRPC's <c>MissionService.StreamUnits</c>
/// instead of asked for: one stream for airplanes, one for helicopters. The tactical replies and
/// the threat circles read the hostile side from here without a single query of their own.
///
/// Before this, every request and every threat circle sweep asked for each hostile air group in
/// turn - one RPC per group, and the answer waited for all of them. The stream turns that round:
/// DCS-gRPC polls the units itself (moving ones every <c>DcsIntelLiveUnitPollSeconds</c>, parked
/// ones less and less often) and sends only what changed, plus a "gone" when a unit no longer
/// exists. Late-activated units arrive with their birth, as the stream only starts with the active ones.
///
/// <b>Only used while it is complete.</b> The stream begins with a full snapshot of the mission's
/// aircraft, and there is no marker for the end of it, so a feed counts as live once that burst has
/// gone quiet for a second - or after <see cref="WarmUpLimit"/> with nothing at all, which is a
/// mission without aircraft of that kind. Until then, and whenever a stream is down, the intel
/// service reads the old way (<see cref="DcsIntelService"/>): an empty half-filled picture must
/// never be reported as "picture clean".
/// </summary>
public sealed class LiveAirPicture
{
    /// <summary>A feed that has heard nothing at all for this long after connecting has nothing to send.</summary>
    public static readonly TimeSpan WarmUpLimit = TimeSpan.FromSeconds(10);

    /// <summary>How long the snapshot burst must have been quiet before the feed counts as complete.</summary>
    public static readonly TimeSpan SnapshotQuiet = TimeSpan.FromSeconds(1);

    private static readonly TimeSpan ReconnectDelay = TimeSpan.FromSeconds(5);

    private readonly AppConfig _config;
    private readonly Feed _airplanes = new(GroupCategory.Airplane);
    private readonly Feed _helicopters = new(GroupCategory.Helicopter);
    private int _wasLive;

    public LiveAirPicture(AppConfig config) => _config = config;

    /// <summary>True while both feeds are connected and past their snapshot.</summary>
    public bool IsLive
    {
        get
        {
            var now = DateTime.UtcNow;
            var live = _airplanes.IsLive(now) && _helicopters.IsLive(now);

            // Said once each way, not on every request.
            if (live && Interlocked.Exchange(ref _wasLive, 1) == 0)
                Logger.Log($"[Intel] Live unit stream ready - {_airplanes.Count} airplane(s), {_helicopters.Count} helicopter(s) in the mission; " +
                           "tactical replies are answered from it.");
            return live;
        }
    }

    /// <summary>The aircraft of one coalition, as the tactical replies take them.</summary>
    public List<AirContact> Aircraft(Coalition coalition, bool includeHelicopters)
    {
        var result = _airplanes.Of(coalition).ToList();
        if (includeHelicopters) result.AddRange(_helicopters.Of(coalition));
        return result;
    }

    /// <summary>Runs both streams until cancelled, each reconnecting on its own when it drops.</summary>
    public Task RunAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(RunFeedAsync(_airplanes, stoppingToken), RunFeedAsync(_helicopters, stoppingToken));

    private async Task RunFeedAsync(Feed feed, CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var channel = DcsGrpcChannels.For(_config.DcsGrpcAddress);
                var headers = DcsGrpcChannels.HeadersFor(_config.DcsGrpcApiKey);
                var poll = (uint)Math.Clamp(_config.DcsIntelLiveUnitPollSeconds, 1, 10);

                using var call = new MissionService.MissionServiceClient(channel).StreamUnits(new StreamUnitsRequest
                {
                    PollRate = poll,
                    // A parked aircraft is looked at less and less often, but at least this often,
                    // so one that starts to taxi is seen moving within this time.
                    MaxBackoff = Math.Max(poll, 10u),
                    Category = feed.Category,
                }, headers, cancellationToken: stoppingToken);

                feed.Connected(DateTime.UtcNow);

                while (await call.ResponseStream.MoveNext(stoppingToken))
                    feed.Apply(call.ResponseStream.Current, DateTime.UtcNow);

                Logger.Debug($"[Intel] Live unit stream ({feed.Category}) ended - mission over? Reconnecting.");
            }
            catch (OperationCanceledException) { break; }
            catch (RpcException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                Logger.Debug($"[Intel] Live unit stream ({feed.Category}) unavailable: {ex.Message}");
            }
            finally
            {
                feed.Disconnected();
                if (Interlocked.Exchange(ref _wasLive, 0) == 1 && !stoppingToken.IsCancellationRequested)
                    Logger.Log("[Intel] Live unit stream lost - reading the mission per request until it is back.");
            }

            try { await Task.Delay(ReconnectDelay, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    /// <summary>
    /// One stream's picture. Internal, with the clock passed in, so the warm-up rule can be
    /// checked without a mission.
    /// </summary>
    internal sealed class Feed
    {
        private readonly ConcurrentDictionary<string, (Coalition Coalition, AirContact Contact)> _units = new(StringComparer.Ordinal);
        private readonly object _lock = new();
        private DateTime? _connectedAt;
        private DateTime? _lastMessageAt;
        private bool _complete;

        public Feed(GroupCategory category) => Category = category;

        public GroupCategory Category { get; }

        public int Count => _units.Count;

        /// <summary>A new stream: starts from nothing, as it begins with a fresh snapshot.</summary>
        public void Connected(DateTime now)
        {
            lock (_lock)
            {
                _units.Clear();
                _connectedAt = now;
                _lastMessageAt = null;
                _complete = false;
            }
        }

        public void Disconnected()
        {
            lock (_lock)
            {
                _connectedAt = null;
                _complete = false;
                _units.Clear();
            }
        }

        public void Apply(StreamUnitsResponse update, DateTime now)
        {
            lock (_lock) _lastMessageAt = now;

            switch (update.UpdateCase)
            {
                case StreamUnitsResponse.UpdateOneofCase.Unit when update.Unit?.Position != null:
                    _units[update.Unit.Name] = (update.Unit.Coalition, DcsIntelService.ToContact(update.Unit));
                    break;
                case StreamUnitsResponse.UpdateOneofCase.Gone when update.Gone != null:
                    _units.TryRemove(update.Gone.Name, out _);
                    break;
            }
        }

        /// <summary>Connected, and the snapshot is through - once true, true until the stream drops.</summary>
        public bool IsLive(DateTime now)
        {
            lock (_lock)
            {
                if (_connectedAt is not { } connectedAt) return false;
                if (_complete) return true;

                _complete = _lastMessageAt is { } last
                    ? now - last >= SnapshotQuiet
                    : now - connectedAt >= WarmUpLimit;
                return _complete;
            }
        }

        public IEnumerable<AirContact> Of(Coalition coalition) =>
            _units.Values.Where(u => u.Coalition == coalition).Select(u => u.Contact);
    }
}
