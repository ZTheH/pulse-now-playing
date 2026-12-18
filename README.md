# Pulse

A tiny now-playing overlay for Windows. It stays invisible until you press a
media key, slides a card down from the top of the screen showing the track,
artist and album art, then fades away again after about three seconds.

No Spotify account, no API keys, no login, no subscription. It reads the same
system media info that Windows itself uses, so it works with Spotify, the
browser, VLC, or anything else that registers with Windows as a media player.

## How it works

Windows exposes whatever is currently playing through **SMTC** (System Media
Transport Controls) — the API behind the little media panel that appears when
you press a media key. Pulse subscribes to its change events and does nothing in
between, so it costs no CPU while idle.

It is strictly **read-only**. Pulse never sends play, pause or skip commands;
your keyboard already does that.

## Build it

You need the [.NET 8 SDK](https://dotnet.microsoft.com/download) or newer.

```
git clone <this repo>
cd pulse
dotnet build -c Release
```

The executable lands in `src/Pulse/bin/Release/net8.0-windows10.0.19041.0/Pulse.exe`,
with `config.json` next to it.

For a standalone build that runs on a machine with no .NET installed:

```
dotnet publish src/Pulse/Pulse.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish
```

### Or skip building entirely

Every push to `main` builds the app on a Windows runner via GitHub Actions. Open
the **Actions** tab, pick the latest run, and download the `Pulse-win-x64`
artifact. That version needs nothing installed.

## Run it at startup

Launch `Pulse.exe` once, then right-click the tray icon and tick **Start with
Windows**. That writes a single value to your own user's `Run` key and nothing
else — no admin rights, no service, no scheduled task.

To undo it, untick the same item.

## Tray menu

| Item | What it does |
| --- | --- |
| Show overlay now | Displays the current track, to preview your styling |
| Reload config.json | Applies edits without restarting |
| Edit config.json | Opens the file in your default editor |
| Start with Windows | Toggles the per-user `Run` entry |
| Quit Pulse | Exits |

## Configuration

Everything visual lives in `config.json` beside the executable. Edit it, then
pick **Reload config.json** from the tray — no rebuild needed.

### Layout

| Key | Default | Notes |
| --- | --- | --- |
| `displayMs` | `3200` | How long the card stays on screen |
| `position` | `"top-center"` | Also `top-left`, `top-right`, `bottom-center`, `bottom-left`, `bottom-right` |
| `offsetX` / `offsetY` | `28` | Distance from the screen edge |
| `width` | `400` | Card width |
| `artSize` | `64` | Album art square |
| `cornerRadius` | `18` | Card rounding; the art uses this minus 8 |
| `padding` | `12` | Inner padding |

### Colour

Colours accept `#RRGGBB` or `#AARRGGBB`.

| Key | Default | Notes |
| --- | --- | --- |
| `backgroundColor` | `#E60E0E12` | Card fill; the `E6` is the alpha |
| `borderColor` | `#1FFFFFFF` | Hairline border |
| `titleColor` | `#FFFFFFFF` | Track title |
| `artistColor` | `#99FFFFFF` | Artist line |
| `sourceColor` | `#59FFFFFF` | Source app label |
| `accentFromArt` | `true` | Pull the accent colour out of the album art |
| `fallbackAccent` | `#FF1DB954` | Used when art has no usable colour |
| `accentWashOpacity` | `0.14` | Strength of the coloured bleed behind the art |

When `accentFromArt` is on, Pulse decodes a thumbnail of the cover, averages the
pixels weighted by how colourful they are, then forces the result into a
saturation and lightness band that stays readable on dark glass. That accent
drives the progress bar, the glow behind the artwork and the drop shadow tint.

### Type

| Key | Default |
| --- | --- |
| `titleFontSize` | `15.0` |
| `artistFontSize` | `12.5` |
| `fontFamily` | `"Segoe UI Variable Display, Segoe UI"` |

`fontFamily` takes a comma-separated fallback list.

### Behaviour

| Key | Default | Notes |
| --- | --- | --- |
| `showProgressBar` | `true` | Hairline at the bottom that creeps forward while visible |
| `showSourceApp` | `false` | Adds a third line naming the player |
| `showOnPlayPause` | `true` | Also appear on pause/resume, not just track changes |
| `clickThrough` | `true` | Mouse passes straight through the card |

The window is always created with `WS_EX_NOACTIVATE` and `WS_EX_TOOLWINDOW`, so
it never steals focus and never shows up in Alt-Tab or the taskbar.

### Animation

| Key | Default |
| --- | --- |
| `fadeInMs` | `220` |
| `fadeOutMs` | `320` |
| `slideDistance` | `18` |

### Filtering sources

```json
"ignoredApps": ["msedge", "chrome"],
"onlyApps": []
```

Both match case-insensitively against the player's app identifier. `onlyApps`
takes priority when it is non-empty, so `["Spotify"]` limits the overlay to
Spotify alone.

## Notes and limits

- The overlay will not appear over games running in **exclusive fullscreen**.
  Borderless or windowed fullscreen is fine. This is a Windows limitation that
  applies to every overlay that is not injected into the game, and injection is
  exactly what anti-cheat software objects to.
- Positioning uses the **primary** monitor's work area.
- Volume changes are deliberately not handled. Windows already draws its own
  volume indicator, and SMTC has no volume event, so catching it would need a
  global keyboard hook or an audio endpoint callback.
- Requires Windows 10 version 1809 or newer, which is when SMTC's global session
  API arrived.

## Project layout

```
src/Pulse/
  App.xaml[.cs]             app lifetime, wiring, single-instance guard
  OverlayWindow.xaml[.cs]   the card, its animations and placement
  MediaMonitor.cs           SMTC wrapper and change de-duplication
  AccentExtractor.cs        album art to accent colour
  AppConfig.cs              config.json loading and validation
  TrayController.cs         tray icon and menu
  StartupRegistration.cs    opt-in Run key entry
  NativeMethods.cs          click-through / no-activate window styles
```
