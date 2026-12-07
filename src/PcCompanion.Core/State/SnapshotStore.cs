using PcCompanion.Core.Protocol;

namespace PcCompanion.Core.State;

public sealed class SnapshotStore
{
    private readonly object _gate = new();
    private MediaSnapshot _media;
    private IReadOnlyList<AgentTaskSnapshot> _agentTasks;
    private StateSnapshot _latest;
    private long _nextSnapshotId;

    public SnapshotStore()
        : this(CreateInitialSnapshot())
    {
    }

    public SnapshotStore(StateSnapshot initialSnapshot)
    {
        _media = initialSnapshot.Media;
        _agentTasks = initialSnapshot.AgentTasks;
        _latest = initialSnapshot;
        _nextSnapshotId = long.TryParse(initialSnapshot.SnapshotId, out var snapshotId) ? snapshotId : 0;
    }

    public StateSnapshot Latest
    {
        get
        {
            lock (_gate)
            {
                return _latest;
            }
        }
    }

    public StateSnapshot UpdateMedia(MediaSnapshot media)
    {
        lock (_gate)
        {
            _media = media;
            return PublishLocked();
        }
    }

    public StateSnapshot UpdateAgentTasks(IReadOnlyList<AgentTaskSnapshot> agentTasks)
    {
        ArgumentNullException.ThrowIfNull(agentTasks);
        lock (_gate)
        {
            _agentTasks = agentTasks.ToArray();
            return PublishLocked();
        }
    }

    public static StateSnapshot CreateInitialSnapshot()
    {
        var now = DateTime.UtcNow;
        return new StateSnapshot(
            "1",
            now,
            "ready",
            new MediaSnapshot(
                MediaPlaybackState.Stopped,
                string.Empty,
                string.Empty,
                string.Empty,
                0,
                0,
                "simulation",
                now),
            Array.Empty<AgentTaskSnapshot>());
    }

    private StateSnapshot PublishLocked()
    {
        var id = Interlocked.Increment(ref _nextSnapshotId);
        _latest = new StateSnapshot(
            id.ToString(),
            DateTime.UtcNow,
            "ready",
            _media,
            _agentTasks);
        return _latest;
    }
}
