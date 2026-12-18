using System;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Pulse;

public partial class OverlayWindow : Window
{
    /// <summary>Transparent gutter around the card, matching Root's margin in XAML.</summary>
    private const double ShadowMargin = 30;

    private AppConfig _cfg;
    private readonly DispatcherTimer _hideTimer;
    private bool _isShowing;
    private string _currentKey = string.Empty;

    public OverlayWindow(AppConfig cfg)
    {
        InitializeComponent();

        _cfg = cfg;

        _hideTimer = new DispatcherTimer();
        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            BeginHide();
        };

        ApplyConfig(cfg);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        NativeMethods.MakeOverlayWindow(handle, _cfg.ClickThrough);
    }

    /// <summary>Pushes every styling value from config.json into the visual tree.</summary>
    public void ApplyConfig(AppConfig cfg)
    {
        _cfg = cfg;

        Width = cfg.Width + ShadowMargin * 2;
        Root.Margin = new Thickness(ShadowMargin);

        Card.CornerRadius = new CornerRadius(cfg.CornerRadius);
        AccentWash.CornerRadius = new CornerRadius(cfg.CornerRadius);
        Card.Background = Brush(cfg.BackgroundColor, Color.FromArgb(0xE6, 0x0E, 0x0E, 0x12));
        Card.BorderBrush = Brush(cfg.BorderColor, Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF));

        ContentGrid.Margin = new Thickness(cfg.Padding);

        foreach (var art in new[] { ArtPlaceholder, ArtHolder, ArtEdge, PauseScrim })
        {
            art.Width = cfg.ArtSize;
            art.Height = cfg.ArtSize;
            art.CornerRadius = new CornerRadius(Math.Max(2, cfg.CornerRadius - 8));
        }

        var family = SafeFontFamily(cfg.FontFamily);
        TitleText.FontFamily = family;
        ArtistText.FontFamily = family;
        SourceText.FontFamily = family;

        TitleText.FontSize = cfg.TitleFontSize;
        ArtistText.FontSize = cfg.ArtistFontSize;

        TitleText.Foreground = Brush(cfg.TitleColor, Colors.White);
        ArtistText.Foreground = Brush(cfg.ArtistColor, Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF));
        SourceText.Foreground = Brush(cfg.SourceColor, Color.FromArgb(0x59, 0xFF, 0xFF, 0xFF));

        ProgressTrack.Visibility = cfg.ShowProgressBar ? Visibility.Visible : Visibility.Collapsed;

        // Leave room at the bottom for the progress hairline, otherwise tighten up.
        ContentGrid.Margin = cfg.ShowProgressBar
            ? new Thickness(cfg.Padding, cfg.Padding, cfg.Padding, cfg.Padding + 4)
            : new Thickness(cfg.Padding);

        if (IsLoaded)
            NativeMethods.MakeOverlayWindow(new WindowInteropHelper(this).Handle, cfg.ClickThrough);
    }

    /// <summary>Populates the card and runs the show animation.</summary>
    public void ShowTrack(TrackInfo info)
    {
        _currentKey = info.Key;

        TitleText.Text = string.IsNullOrWhiteSpace(info.Title) ? "Unknown track" : info.Title;
        ArtistText.Text = info.Artist;
        ArtistText.Visibility = string.IsNullOrWhiteSpace(info.Artist)
            ? Visibility.Collapsed
            : Visibility.Visible;

        SourceText.Text = PrettyAppName(info.AppId);
        SourceText.Visibility = _cfg.ShowSourceApp && SourceText.Text.Length > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

        PauseScrim.Visibility = info.IsPlaying ? Visibility.Collapsed : Visibility.Visible;

        var image = Decode(info.Art);
        ArtBrush.ImageSource = image;
        ArtHolder.Visibility = image != null ? Visibility.Visible : Visibility.Collapsed;

        var accent = (_cfg.AccentFromArt ? AccentExtractor.FromImage(info.Art) : null)
                     ?? ColorFrom(_cfg.FallbackAccent, Color.FromRgb(0x1D, 0xB9, 0x54));

        ApplyAccent(accent);

        bool wasVisible = IsVisible;

        if (!wasVisible)
        {
            // Show first (still fully transparent) so that a window handle exists
            // and layout can run - ActualWidth/ActualHeight are 0 before that.
            BeginAnimation(OpacityProperty, null);
            Opacity = 0;
            Show();
        }

        UpdateLayout();
        PositionWindow();

        if (!wasVisible)
        {
            BeginReveal();
        }
        else
        {
            // Already on screen: refresh content and restart the countdown
            // rather than replaying the entrance.
            Slide.BeginAnimation(TranslateTransform.YProperty, null);
            Slide.Y = 0;
            BeginAnimation(OpacityProperty, null);
            Opacity = 1;
        }

        AnimateProgress(info);

        _hideTimer.Stop();
        _hideTimer.Interval = TimeSpan.FromMilliseconds(_cfg.DisplayMs);
        _hideTimer.Start();
        _isShowing = true;
    }

    /// <summary>
    /// Fills in album art that arrived after the card was already shown (art that
    /// has to be looked up online). Ignored if the card has moved on to another track.
    /// </summary>
    public void UpdateArt(string key, byte[] art)
    {
        if (!_isShowing || key != _currentKey) return;

        var image = Decode(art);
        if (image == null) return;

        ArtBrush.ImageSource = image;
        ArtHolder.Visibility = Visibility.Visible;

        var accent = (_cfg.AccentFromArt ? AccentExtractor.FromImage(art) : null)
                     ?? ColorFrom(_cfg.FallbackAccent, Color.FromRgb(0x1D, 0xB9, 0x54));
        ApplyAccent(accent);
    }

    private void ApplyAccent(Color accent)
    {
        var wash = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0.5),
            EndPoint = new Point(1, 0.5)
        };
        wash.GradientStops.Add(new GradientStop(
            Color.FromArgb((byte)(255 * _cfg.AccentWashOpacity), accent.R, accent.G, accent.B), 0.0));
        wash.GradientStops.Add(new GradientStop(
            Color.FromArgb(0, accent.R, accent.G, accent.B), 0.85));
        wash.Freeze();
        AccentWash.Background = wash;

        var fill = new SolidColorBrush(accent);
        fill.Freeze();
        ProgressFill.Background = fill;

        var edge = new SolidColorBrush(Color.FromArgb(0x4D, accent.R, accent.G, accent.B));
        edge.Freeze();
        ArtEdge.BorderBrush = edge;

        if (Card.Effect is DropShadowEffect shadow)
        {
            shadow.Color = Color.FromRgb(
                (byte)(accent.R / 5), (byte)(accent.G / 5), (byte)(accent.B / 5));
        }
    }

    private void AnimateProgress(TrackInfo info)
    {
        ProgressFill.BeginAnimation(WidthProperty, null);

        if (!_cfg.ShowProgressBar)
        {
            ProgressFill.Width = 0;
            return;
        }

        double track = ProgressTrack.ActualWidth;
        if (track <= 0) track = _cfg.Width - (_cfg.Padding + 2) * 2;

        double start = info.Progress * track;

        if (!info.IsPlaying || info.Duration.TotalSeconds <= 1)
        {
            ProgressFill.Width = start;
            return;
        }

        // Creep forward in real time while the card is on screen.
        double seconds = _cfg.DisplayMs / 1000.0;
        double end = Math.Min(track,
            start + track * (seconds / info.Duration.TotalSeconds));

        var animation = new DoubleAnimation(start, end, TimeSpan.FromMilliseconds(_cfg.DisplayMs))
        {
            FillBehavior = FillBehavior.HoldEnd
        };
        ProgressFill.BeginAnimation(WidthProperty, animation);
    }

    private void BeginReveal()
    {
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(_cfg.FadeInMs))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        BeginAnimation(OpacityProperty, fade);

        var slide = new DoubleAnimation(-_cfg.SlideDistance, 0,
            TimeSpan.FromMilliseconds(Math.Max(_cfg.FadeInMs, 260)))
        {
            EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 }
        };
        Slide.BeginAnimation(TranslateTransform.YProperty, slide);
    }

    private void BeginHide()
    {
        if (!_isShowing) return;
        _isShowing = false;

        var slide = new DoubleAnimation(0, -_cfg.SlideDistance * 0.6,
            TimeSpan.FromMilliseconds(_cfg.FadeOutMs))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        Slide.BeginAnimation(TranslateTransform.YProperty, slide);

        var fade = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(_cfg.FadeOutMs))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        fade.Completed += (_, _) =>
        {
            if (!_isShowing)
            {
                Hide();
                BeginAnimation(OpacityProperty, null);
                Opacity = 0;
            }
        };
        BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>
    /// Places the card against the primary monitor's work area.
    /// Screen bounds come back in physical pixels, so they are converted to the
    /// device-independent units WPF uses for Left/Top.
    /// </summary>
    private void PositionWindow()
    {
        var work = System.Windows.Forms.Screen.PrimaryScreen?.WorkingArea
                   ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);

        var dpi = VisualTreeHelper.GetDpi(this);
        double scaleX = dpi.DpiScaleX <= 0 ? 1 : dpi.DpiScaleX;
        double scaleY = dpi.DpiScaleY <= 0 ? 1 : dpi.DpiScaleY;

        double left = work.Left / scaleX;
        double top = work.Top / scaleY;
        double width = work.Width / scaleX;
        double height = work.Height / scaleY;

        double w = ActualWidth > 0 ? ActualWidth : Width;
        double h = ActualHeight > 0 ? ActualHeight : 120;

        var position = (_cfg.Position ?? "top-center").Trim().ToLowerInvariant();

        double x = position switch
        {
            "top-left" or "bottom-left" => left + _cfg.OffsetX - ShadowMargin,
            "top-right" or "bottom-right" => left + width - w - _cfg.OffsetX + ShadowMargin,
            _ => left + (width - w) / 2.0
        };

        double y = position.StartsWith("bottom")
            ? top + height - h - _cfg.OffsetY + ShadowMargin
            : top + _cfg.OffsetY - ShadowMargin;

        Left = Math.Round(x);
        Top = Math.Round(y);
    }

    private static BitmapImage? Decode(byte[]? bytes)
    {
        if (bytes == null || bytes.Length < 64) return null;

        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.StreamSource = new MemoryStream(bytes, writable: false);
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.DecodePixelWidth = 256;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Turns an AppUserModelId into something readable, e.g. "Spotify".</summary>
    private static string PrettyAppName(string? appId)
    {
        if (string.IsNullOrWhiteSpace(appId)) return string.Empty;

        var name = appId;

        int bang = name.IndexOf('!');
        if (bang > 0) name = name[..bang];

        int underscore = name.IndexOf("__", StringComparison.Ordinal);
        if (underscore > 0) name = name[..underscore];

        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            name = name[..^4];

        int dot = name.LastIndexOf('.');
        if (dot > 0 && dot < name.Length - 1) name = name[(dot + 1)..];

        return name;
    }

    private static SolidColorBrush Brush(string? hex, Color fallback)
    {
        var brush = new SolidColorBrush(ColorFrom(hex, fallback));
        brush.Freeze();
        return brush;
    }

    private static Color ColorFrom(string? hex, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(hex)) return fallback;

        try
        {
            var parsed = ColorConverter.ConvertFromString(hex.Trim());
            if (parsed is Color color) return color;
        }
        catch { }

        return fallback;
    }

    private static FontFamily SafeFontFamily(string? spec)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(spec)) return new FontFamily(spec);
        }
        catch { }

        return new FontFamily("Segoe UI");
    }
}
