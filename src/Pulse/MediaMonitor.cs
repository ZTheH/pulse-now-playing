using System;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace Pulse;

/// <summary>A snapshot of whatever Windows currently considers the active media session.</summary>
public sealed class TrackInfo
{
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public string AppId { get; init; } = "";
    public bool IsPlaying { get; init; }
    public byte[]? Art { get; init; }
    public TimeSpan Position { get; init; }
    public TimeSpan Duration { get; init; }

    /// <summary>Identity of the track, used to tell a real change from a metadata refresh.</summary>
    public string Key => $"{AppId}\u0001{Title}\u0001{Artist}";

    public double Progress =>
        Duration.TotalSeconds > 1 && Position >= TimeSpan.Zero
            ? Math.Clamp(Position.TotalSeconds / Duration.TotalSeconds, 0, 1)
            : 0;
}

/// <summary>
/// Thin wrapper over the Windows System Media Transport Controls (SMTC).
/// Read-only: it never sends playback commands.
///
/// Note: every event below arrives on a WinRT thread pool thread, never the UI
/// thread. Consumers must marshal to the dispatcher themselves.
/// </summary>
public sealed class MediaMonitor : IDisposable
{
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _pending;
    private string _lastKey = string.Empty;
    private bool _lastPlaying;
    private bool _disposed;

    /// <summary>Raised when the track changed, or playback was paused/resumed.</summary>
    public event Action<TrackInfo>? Changed;

    public async Task StartAsync()
    {
        _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        _manager.CurrentSessionChanged += OnCurrentSessionChanged;
        AttachCurrentSession();
        // Prime the de-duplication state without flashing the overlay at launch.
        await PublishAsync(silent: true).ConfigureAwait(false);
    }

    /// <summary>
    /// True when Windows currently has a media session whose source app id contains
    /// <paramref name="fragment"/>. Used to decide whether the Spotify title fallback
    /// is needed.
    /// </summary>
    public bool HasSessionFrom(string fragment)
    {
        try
        {
            var sessions = _manager?.GetSessions();
            if (sessions == null) return false;

            foreach (var s in sessions)
            {
                var id = s.SourceAppUserModelId ?? string.Empty;
                if (id.Contains(fragment, StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
        catch
        {
            // Sessions can vanish mid-enumeration.
        }
        return false;
    }

    private void OnCurrentSessionChanged(
        GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args)
    {
        AttachCurrentSession();
        _ = PublishAsync(silent: false);
    }

    private void AttachCurrentSession()
    {
        try
        {
            if (_session != null)
            {
                _session.MediaPropertiesChanged -= OnMediaPropertiesChanged;
                _session.PlaybackInfoChanged -= OnPlaybackInfoChanged;
            }

            _session = _manager?.GetCurrentSession();

            if (_session != null)
            {
                _session.MediaPropertiesChanged += OnMediaPropertiesChanged;
                _session.PlaybackInfoChanged += OnPlaybackInfoChanged;
            }
        }
        catch
        {
            // Session can vanish mid-swap when a player closes; nothing to do.
        }
    }

    private void OnMediaPropertiesChanged(
        GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args)
        => _ = PublishAsync(silent: false);

    private void OnPlaybackInfoChanged(
        GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args)
        => _ = PublishAsync(silent: false);

    /// <summary>
    /// Serialises reads, but never drops one: if an event lands while a read is
    /// already running it is flagged and serviced straight afterwards. Without
    /// this, a track change arriving mid-read would simply be lost.
    /// </summary>
    private async Task PublishAsync(bool silent)
    {
        if (_disposed) return;

        if (!await _gate.WaitAsync(0).ConfigureAwait(false))
        {
            Interlocked.Exchange(ref _pending, 1);
            return;
        }

        try
        {
            Interlocked.Exchange(ref _pending, 0);
            await ReadAndRaiseAsync(silent).ConfigureAwait(false);

            while (!_disposed && Interlocked.CompareExchange(ref _pending, 0, 1) == 1)
                await ReadAndRaiseAsync(silent: false).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task ReadAndRaiseAsync(bool silent)
    {
        try
        {
            var session = _session;
            if (session == null)
            {
                _lastKey = string.Empty;
                return;
            }

            var props = await session.TryGetMediaPropertiesAsync();
            if (props == null) return;

            var title = (props.Title ?? string.Empty).Trim();
            var artist = (props.Artist ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(title) && string.IsNullOrEmpty(artist)) return;

            var playback = session.GetPlaybackInfo();
            var isPlaying = playback?.PlaybackStatus
                == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

            var timeline = session.GetTimelineProperties();

            var info = new TrackInfo
            {
                Title = title,
                Artist = artist,
                AppId = session.SourceAppUserModelId ?? string.Empty,
                IsPlaying = isPlaying,
                Position = Elapsed(timeline),
                Duration = Length(timeline),
                Art = await ReadThumbnailAsync(props.Thumbnail).ConfigureAwait(false)
            };

            var trackChanged = info.Key != _lastKey;
            var playStateChanged = info.IsPlaying != _lastPlaying;

            _lastKey = info.Key;
            _lastPlaying = info.IsPlaying;

            if (silent) return;
            if (!trackChanged && !playStateChanged) return;

            Changed?.Invoke(info);
        }
        catch
        {
            // TryGetMediaPropertiesAsync throws RPC errors when a player exits
            // mid-call. Dropping the update is the correct response.
        }
    }

    /// <summary>
    /// Timelines are not guaranteed to start at zero, so both values are taken
    /// relative to StartTime.
    /// </summary>
    private static TimeSpan Elapsed(GlobalSystemMediaTransportControlsSessionTimelineProperties? t)
    {
        if (t == null) return TimeSpan.Zero;
        var value = t.Position - t.StartTime;
        return value < TimeSpan.Zero ? TimeSpan.Zero : value;
    }

    private static TimeSpan Length(GlobalSystemMediaTransportControlsSessionTimelineProperties? t)
    {
        if (t == null) return TimeSpan.Zero;
        var value = t.EndTime - t.StartTime;
        return value < TimeSpan.Zero ? TimeSpan.Zero : value;
    }

    /// <summary>
    /// Pulls the current state on demand, bypassing de-duplication.
    /// Used by the tray's "Test overlay" item.
    /// </summary>
    public async Task<TrackInfo?> SnapshotAsync()
    {
        try
        {
            var session = _session ?? _manager?.GetCurrentSession();
            if (session == null) return null;

            var props = await session.TryGetMediaPropertiesAsync();
            if (props == null) return null;

            var playback = session.GetPlaybackInfo();
            var timeline = session.GetTimelineProperties();

            return new TrackInfo
            {
                Title = (props.Title ?? string.Empty).Trim(),
                Artist = (props.Artist ?? string.Empty).Trim(),
                AppId = session.SourceAppUserModelId ?? string.Empty,
                IsPlaying = playback?.PlaybackStatus
                    == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                Position = Elapsed(timeline),
                Duration = Length(timeline),
                Art = await ReadThumbnailAsync(props.Thumbnail).ConfigureAwait(false)
            };
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Reads album art out of the WinRT stream reference.
    /// Uses DataReader rather than AsStreamForRead so this does not depend on the
    /// WinRT stream interop extensions being present.
    /// </summary>
    private static async Task<byte[]?> ReadThumbnailAsync(IRandomAccessStreamReference? reference)
    {
        if (reference == null) return null;

        try
        {
            using var stream = await reference.OpenReadAsync();
            if (stream == null || stream.Size == 0 || stream.Size > 12_000_000) return null;

            var size = (uint)stream.Size;
            var buffer = new Windows.Storage.Streams.Buffer(size);
            await stream.ReadAsync(buffer, size, InputStreamOptions.None);

            using var reader = DataReader.FromBuffer(buffer);
            var bytes = new byte[buffer.Length];
            reader.ReadBytes(bytes);
            return bytes.Length > 0 ? bytes : null;
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try
        {
            if (_session != null)
            {
                _session.MediaPropertiesChanged -= OnMediaPropertiesChanged;
                _session.PlaybackInfoChanged -= OnPlaybackInfoChanged;
            }
            if (_manager != null)
                _manager.CurrentSessionChanged -= OnCurrentSessionChanged;
        }
        catch { }

        _gate.Dispose();
    }
}
