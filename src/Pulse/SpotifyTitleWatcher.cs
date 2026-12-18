using System;
using System.Diagnostics;
using System.Threading;

namespace Pulse;

/// <summary>
/// Fallback for machines where the Spotify desktop app does not register with
/// Windows' System Media Transport Controls (SMTC), so MediaMonitor never sees it.
///
/// The Spotify desktop window title is "Artist - Title" while a track is playing
/// and "Spotify" / "Spotify Free" / "Spotify Premium" when paused, so we read that.
/// Read-only; nothing is sent to Spotify. No album art is available this way.
///
/// This is a light 1-second check, and it does nothing at all while SMTC already
/// reports Spotify (the <c>smtcCovers</c> callback), so there is no double overlay.
/// </summary>
public sealed class SpotifyTitleWatcher : IDisposable
{
    private const string ProcessName = "Spotify";
    private const string AppId = "Spotify.exe";

    private readonly Func<bool> _smtcCovers;
    private readonly Timer _timer;
    private int _busy;
    private bool _disposed;

    private bool _primed;
    private TrackInfo? _current;     // last track we saw playing
    private bool _wasPlaying;
    private int _idleReads;

    /// <summary>Raised when the track changed, or playback was paused/resumed.</summary>
    public event Action<TrackInfo>? Changed;

    public SpotifyTitleWatcher(Func<bool> smtcCovers)
    {
        _smtcCovers = smtcCovers;
        _timer = new Timer(_ => Tick(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    private void Tick()
    {
        if (_disposed) return;
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;

        try
        {
            if (_smtcCovers())
            {
                // Windows already tells us about Spotify; stay out of the way and
                // forget our state so we re-prime silently if SMTC ever drops it.
                _primed = false;
                _current = null;
                _wasPlaying = false;
                _idleReads = 0;
                return;
            }

            var title = ReadWindowTitle();
            if (title == null)
            {
                // Spotify not running: treat like idle.
                title = string.Empty;
            }

            Evaluate(title);
        }
        catch
        {
            // A cosmetic fallback must never take the app down.
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    private static string? ReadWindowTitle()
    {
        var processes = Process.GetProcessesByName(ProcessName);
        try
        {
            foreach (var p in processes)
            {
                try
                {
                    var t = p.MainWindowTitle;
                    if (!string.IsNullOrWhiteSpace(t)) return t.Trim();
                }
                catch
                {
                    // Process exited between enumeration and read.
                }
            }
            return null;
        }
        finally
        {
            foreach (var p in processes) p.Dispose();
        }
    }

    private void Evaluate(string windowTitle)
    {
        var parsed = Parse(windowTitle);   // null => idle / paused / not a track

        if (parsed != null)
        {
            _idleReads = 0;

            var track = new TrackInfo
            {
                Title = parsed.Value.Title,
                Artist = parsed.Value.Artist,
                AppId = AppId,
                IsPlaying = true
            };

            var trackChanged = _current == null || _current.Key != track.Key;
            var resumed = !_wasPlaying;

            _current = track;
            _wasPlaying = true;

            if (!_primed)
            {
                _primed = true;   // already playing when we started: stay quiet
                return;
            }

            if (trackChanged || resumed) Changed?.Invoke(track);
            return;
        }

        // Idle title. Require two in a row so a momentary "Spotify" title while
        // tracks switch is not reported as a pause.
        _idleReads++;
        if (!_primed)
        {
            _primed = true;
            return;
        }

        if (_idleReads >= 2 && _wasPlaying && _current != null)
        {
            _wasPlaying = false;
            Changed?.Invoke(new TrackInfo
            {
                Title = _current.Title,
                Artist = _current.Artist,
                AppId = AppId,
                IsPlaying = false
            });
        }
    }

    /// <summary>"Artist - Title" => parts; idle titles and ads => null.</summary>
    private static (string Artist, string Title)? Parse(string windowTitle)
    {
        if (string.IsNullOrWhiteSpace(windowTitle)) return null;

        if (windowTitle.StartsWith("Spotify", StringComparison.OrdinalIgnoreCase) &&
            !windowTitle.Contains(" - ", StringComparison.Ordinal))
            return null;

        if (windowTitle.Equals("Advertisement", StringComparison.OrdinalIgnoreCase))
            return null;

        var sep = windowTitle.IndexOf(" - ", StringComparison.Ordinal);
        if (sep <= 0 || sep + 3 >= windowTitle.Length) return null;

        var artist = windowTitle.Substring(0, sep).Trim();
        var title = windowTitle.Substring(sep + 3).Trim();
        if (artist.Length == 0 || title.Length == 0) return null;

        return (artist, title);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Dispose();
    }
}
