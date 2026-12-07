namespace PcCompanion.Core.Media;

public sealed class MediaSessionSelector
{
    private string? _currentSourceId;

    public string? CurrentSourceId => _currentSourceId;

    public MediaSessionSnapshot? Select(IReadOnlyList<MediaSessionSnapshot> sessions)
    {
        ArgumentNullException.ThrowIfNull(sessions);

        if (sessions.Count == 0)
        {
            _currentSourceId = null;
            return null;
        }

        var current = Find(sessions, _currentSourceId);
        var playing = sessions.FirstOrDefault(session => session.State == Protocol.MediaPlaybackState.Playing);

        MediaSessionSnapshot? selected;
        if (current is not null && current.State == Protocol.MediaPlaybackState.Playing)
        {
            selected = current;
        }
        else if (playing is not null)
        {
            selected = playing;
        }
        else if (current is not null)
        {
            selected = current;
        }
        else
        {
            selected = sessions.FirstOrDefault(session => session.IsSystemCurrent) ?? sessions[0];
        }

        _currentSourceId = selected.SourceId;
        return selected;
    }

    public static MediaSessionSnapshot? Select(
        IReadOnlyList<MediaSessionSnapshot> sessions,
        string? currentSourceId)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        if (sessions.Count == 0)
        {
            return null;
        }

        var current = Find(sessions, currentSourceId);
        if (current is not null && current.State == Protocol.MediaPlaybackState.Playing)
        {
            return current;
        }

        var playing = sessions.FirstOrDefault(session => session.State == Protocol.MediaPlaybackState.Playing);
        if (playing is not null)
        {
            return playing;
        }

        if (current is not null)
        {
            return current;
        }

        return sessions.FirstOrDefault(session => session.IsSystemCurrent) ?? sessions[0];
    }

    private static MediaSessionSnapshot? Find(IReadOnlyList<MediaSessionSnapshot> sessions, string? sourceId)
    {
        return sourceId is null
            ? null
            : sessions.FirstOrDefault(session => string.Equals(session.SourceId, sourceId, StringComparison.Ordinal));
    }
}
