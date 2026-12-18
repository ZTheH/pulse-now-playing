using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Pulse;

/// <summary>
/// Fallback for machines where the Spotify desktop app does not register with
/// Windows' System Media Transport Controls (SMTC), so MediaMonitor never sees it.
///
/// The Spotify desktop window title is "Artist - Title" while a track is playing
/// and "Spotify" / "Spotify Free" / "Spotify Premium" when paused. We react to the
/// Windows "window name changed" event, so the card appears the instant the title
/// changes. A slow 1-second check stays as a safety net. Read-only: nothing is sent
/// to Spotify. Album art comes from <see cref="AlbumArtLookup"/>.
///
/// Must be created on the UI thread (the WinEvent hook needs its message loop).
/// It does nothing while SMTC already reports Spotify (the <c>smtcCovers</c> callback).
/// </summary>
public sealed class SpotifyTitleWatcher : IDisposable
{
    private const string ProcessName = "Spotify";
    private const string AppId = "Spotify.exe";
    private const int PauseConfirmMs = 300;

    private readonly Func<bool> _smtcCovers;
    private readonly Timer _safetyNet;
    private readonly Timer _pauseCheck;
    private readonly object _sync = new();
    private bool _disposed;

    private bool _primed;
    private TrackInfo? _current;     // last track we saw playing
    private bool _wasPlaying;
    private long _idleSinceTicks;    // 0 = not idle

    // WinEvent hook
    private IntPtr _hook = IntPtr.Zero;
    private readonly WinEventDelegate _hookProc;   // field: keeps the delegate alive
    private readonly Dictionary<IntPtr, bool> _windowIsSpotify = new();

    /// <summary>Raised when the track changed, or playback was paused/resumed.</summary>
    public event Action<TrackInfo>? Changed;

    /// <summary>Raised when album art for a track arrives after the card is already shown.</summary>
    public event Action<string, byte[]>? ArtReady;

    public SpotifyTitleWatcher(Func<bool> smtcCovers)
    {
        _smtcCovers = smtcCovers;

        _hookProc = OnWinEvent;
        try
        {
            _hook = SetWinEventHook(
                EVENT_OBJECT_NAMECHANGE, EVENT_OBJECT_NAMECHANGE,
                IntPtr.Zero, _hookProc, 0, 0, WINEVENT_OUTOFCONTEXT);
        }
        catch
        {
            _hook = IntPtr.Zero;   // the safety-net timer still works
        }

        _pauseCheck = new Timer(_ => Poll(), null, Timeout.Infinite, Timeout.Infinite);
        _safetyNet = new Timer(_ => Poll(), null, TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(1));
    }

    // ---- event path (UI thread) -------------------------------------------------

    private void OnWinEvent(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild,
                            uint thread, uint time)
    {
        if (_disposed || idObject != OBJID_WINDOW || hwnd == IntPtr.Zero) return;

        try
        {
            if (!IsSpotifyWindow(hwnd)) return;
            if (_smtcCovers()) { ResetState(); return; }

            var sb = new StringBuilder(512);
            GetWindowText(hwnd, sb, sb.Capacity);
            var title = sb.ToString().Trim();
            if (title.Length == 0) return;

            Evaluate(title);
        }
        catch
        {
            // Never let a cosmetic hook throw into the message loop.
        }
    }

    private bool IsSpotifyWindow(IntPtr hwnd)
    {
        if (_windowIsSpotify.TryGetValue(hwnd, out var known)) return known;

        bool result = false;
        try
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid != 0)
            {
                using var p = Process.GetProcessById((int)pid);
                result = p.ProcessName.Equals(ProcessName, StringComparison.OrdinalIgnoreCase);
            }
        }
        catch
        {
            result = false;
        }

        if (_windowIsSpotify.Count > 2000) _windowIsSpotify.Clear();
        _windowIsSpotify[hwnd] = result;
        return result;
    }

    // ---- polling path (thread pool) ---------------------------------------------

    private void Poll()
    {
        if (_disposed) return;

        try
        {
            if (_smtcCovers()) { ResetState(); return; }
            Evaluate(ReadWindowTitle() ?? string.Empty);
        }
        catch
        {
            // A cosmetic fallback must never take the app down.
        }
    }

    private void ResetState()
    {
        lock (_sync)
        {
            _primed = false;
            _current = null;
            _wasPlaying = false;
            _idleSinceTicks = 0;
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

    // ---- state machine ----------------------------------------------------------

    private void Evaluate(string windowTitle)
    {
        TrackInfo? toRaise = null;
        TrackInfo? fetchArtFor = null;

        lock (_sync)
        {
            var parsed = Parse(windowTitle);   // null => idle / paused / not a track

            if (parsed != null)
            {
                _idleSinceTicks = 0;

                AlbumArtLookup.TryGetCached(parsed.Value.Artist, parsed.Value.Title, out var cachedArt);

                var track = new TrackInfo
                {
                    Title = parsed.Value.Title,
                    Artist = parsed.Value.Artist,
                    AppId = AppId,
                    IsPlaying = true,
                    Art = cachedArt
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

                if (trackChanged || resumed)
                {
                    toRaise = track;
                    if (cachedArt == null) fetchArtFor = track;
                }
            }
            else
            {
                if (!_primed)
                {
                    _primed = true;
                    return;
                }

                if (_wasPlaying && _current != null)
                {
                    var now = DateTime.UtcNow.Ticks;

                    if (_idleSinceTicks == 0)
                    {
                        // First idle sighting: confirm shortly, so a momentary
                        // "Spotify" title between tracks is not reported as a pause.
                        _idleSinceTicks = now;
                        _pauseCheck.Change(PauseConfirmMs, Timeout.Infinite);
                    }
                    else if (now - _idleSinceTicks >= TimeSpan.FromMilliseconds(PauseConfirmMs - 20).Ticks)
                    {
                        _wasPlaying = false;
                        toRaise = new TrackInfo
                        {
                            Title = _current.Title,
                            Artist = _current.Artist,
                            AppId = AppId,
                            IsPlaying = false,
                            Art = _current.Art
                        };
                    }
                }
            }
        }

        if (toRaise != null) Changed?.Invoke(toRaise);
        if (fetchArtFor != null) _ = FetchArtAsync(fetchArtFor);
    }

    private async Task FetchArtAsync(TrackInfo track)
    {
        try
        {
            var art = await AlbumArtLookup.GetAsync(track.Artist, track.Title).ConfigureAwait(false);
            if (art == null || _disposed) return;

            lock (_sync)
            {
                if (_current != null && _current.Key == track.Key)
                    _current = new TrackInfo
                    {
                        Title = _current.Title,
                        Artist = _current.Artist,
                        AppId = _current.AppId,
                        IsPlaying = _current.IsPlaying,
                        Art = art
                    };
            }

            ArtReady?.Invoke(track.Key, art);
        }
        catch
        {
            // No art is fine.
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

        try
        {
            if (_hook != IntPtr.Zero) UnhookWinEvent(_hook);
        }
        catch { }

        _safetyNet.Dispose();
        _pauseCheck.Dispose();
    }

    // ---- native -----------------------------------------------------------------

    private const uint EVENT_OBJECT_NAMECHANGE = 0x800C;
    private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
    private const int OBJID_WINDOW = 0;

    private delegate void WinEventDelegate(
        IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild,
        uint dwEventThread, uint dwmsEventTime);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(
        uint eventMin, uint eventMax, IntPtr hmodWinEventProc, WinEventDelegate lpfnWinEventProc,
        uint idProcess, uint idThread, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
}
