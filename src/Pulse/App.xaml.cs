using System;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace Pulse;

public partial class App : Application
{
    private static Mutex? _singleInstance;

    private AppConfig _cfg = new();
    private MediaMonitor? _monitor;
    private SpotifyTitleWatcher? _spotify;
    private OverlayWindow? _overlay;
    private TrayController? _tray;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // One overlay per session, otherwise two cards stack on top of each other.
        _singleInstance = new Mutex(initiallyOwned: true, "Pulse.NowPlayingOverlay", out bool isFirst);
        if (!isFirst)
        {
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            // A cosmetic overlay should never pop a modal error dialog over a
            // game, but failing silently makes it undebuggable - so surface it
            // in the tray instead.
            args.Handled = true;
            _tray?.ShowBalloon(args.Exception.Message);
        };

        _cfg = AppConfig.Load();
        AlbumArtLookup.Enabled = _cfg.OnlineArtFallback;

        _overlay = new OverlayWindow(_cfg);

        _tray = new TrayController();
        _tray.TestRequested += OnTestRequested;
        _tray.ReloadRequested += OnReloadRequested;
        _tray.QuitRequested += () => Shutdown();

        _monitor = new MediaMonitor();
        _monitor.Changed += OnTrackChanged;

        // Fallback for PCs where the Spotify desktop app never registers with SMTC.
        _spotify = new SpotifyTitleWatcher(() => _monitor?.HasSessionFrom("Spotify") ?? false);
        _spotify.Changed += OnTrackChanged;
        _spotify.ArtReady += (key, art) =>
            Dispatcher.InvokeAsync(() => _overlay?.UpdateArt(key, art), DispatcherPriority.Normal);

        _ = StartMonitorAsync();
    }

    private async System.Threading.Tasks.Task StartMonitorAsync()
    {
        try
        {
            if (_monitor != null) await _monitor.StartAsync();
        }
        catch (Exception ex)
        {
            _tray?.ShowBalloon($"Could not reach Windows media info: {ex.Message}");
        }
    }

    /// <summary>
    /// Called from a WinRT thread pool thread, so hop to the UI dispatcher first.
    /// </summary>
    private void OnTrackChanged(TrackInfo info)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (_overlay == null) return;
            if (!_cfg.AllowsApp(info.AppId)) return;
            if (!info.IsPlaying && !_cfg.ShowOnPlayPause) return;

            _overlay.ShowTrack(info);
        }, DispatcherPriority.Normal);
    }

    private async void OnTestRequested()
    {
        if (_monitor == null || _overlay == null) return;

        var snapshot = await _monitor.SnapshotAsync();

        snapshot ??= new TrackInfo
        {
            Title = "Nothing playing",
            Artist = "Start something and press a media key",
            AppId = string.Empty,
            IsPlaying = false
        };

        _overlay.ShowTrack(snapshot);
    }

    private void OnReloadRequested()
    {
        _cfg = AppConfig.Load();
        AlbumArtLookup.Enabled = _cfg.OnlineArtFallback;
        _overlay?.ApplyConfig(_cfg);
        _tray?.ShowBalloon("Settings reloaded.");
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _spotify?.Dispose();
        _monitor?.Dispose();
        _tray?.Dispose();

        try { _singleInstance?.ReleaseMutex(); } catch { }
        _singleInstance?.Dispose();

        base.OnExit(e);
    }
}
