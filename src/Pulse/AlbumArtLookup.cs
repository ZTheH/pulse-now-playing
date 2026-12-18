using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Pulse;

/// <summary>
/// Looks up album art by artist + title through Apple's public iTunes Search API
/// (no account, no key). Used only by the Spotify title fallback, because the
/// Spotify desktop window title carries no artwork.
///
/// Privacy: when enabled, the artist and track title are sent to itunes.apple.com.
/// Turn it off with "OnlineArtFallback": false in config.json.
/// </summary>
public static class AlbumArtLookup
{
    public static bool Enabled { get; set; } = true;

    private static readonly HttpClient Http = CreateClient();
    private static readonly object Gate = new();
    private static readonly Dictionary<string, byte[]?> Cache = new();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Pulse-NowPlaying/1.0");
        return c;
    }

    public static bool TryGetCached(string artist, string title, out byte[]? art)
    {
        lock (Gate) return Cache.TryGetValue(KeyOf(artist, title), out art);
    }

    public static async Task<byte[]?> GetAsync(string artist, string title)
    {
        if (!Enabled) return null;

        var key = KeyOf(artist, title);
        lock (Gate)
        {
            if (Cache.TryGetValue(key, out var hit)) return hit;
        }

        byte[]? art = null;
        try
        {
            art = await FetchAsync(artist, title).ConfigureAwait(false);
        }
        catch
        {
            // Offline or blocked: the card simply shows without art.
        }

        lock (Gate)
        {
            if (Cache.Count > 200) Cache.Clear();
            Cache[key] = art;
        }
        return art;
    }

    private static async Task<byte[]?> FetchAsync(string artist, string title)
    {
        var cleanTitle = CleanTitle(title);
        var term = Uri.EscapeDataString($"{artist} {cleanTitle}");
        var url = $"https://itunes.apple.com/search?term={term}&entity=song&limit=10";

        using var json = await Http.GetStreamAsync(url).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(json).ConfigureAwait(false);

        if (!doc.RootElement.TryGetProperty("results", out var results)) return null;

        var wantTitle = Normalise(cleanTitle);
        var wantArtist = Normalise(artist);
        string? artUrl = null;

        foreach (var r in results.EnumerateArray())
        {
            var gotTitle = Normalise(CleanTitle(Str(r, "trackName")));
            var gotArtist = Normalise(Str(r, "artistName"));
            if (gotTitle.Length == 0 || gotArtist.Length == 0) continue;

            var titleOk = gotTitle == wantTitle;
            var artistOk = gotArtist.Contains(wantArtist, StringComparison.Ordinal)
                           || wantArtist.Contains(gotArtist, StringComparison.Ordinal);

            // A wrong cover is worse than none, so both must match.
            if (titleOk && artistOk)
            {
                artUrl = Str(r, "artworkUrl100");
                break;
            }
        }

        if (string.IsNullOrEmpty(artUrl)) return null;

        artUrl = artUrl.Replace("100x100bb", "300x300bb", StringComparison.Ordinal);
        return await Http.GetByteArrayAsync(artUrl).ConfigureAwait(false);
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? string.Empty
            : string.Empty;

    /// <summary>Drops "(feat. X)", "[Remix]" and " - Remastered 2011" style suffixes.</summary>
    private static string CleanTitle(string title)
    {
        var t = Regex.Replace(title ?? string.Empty, @"\s*[\(\[].*?[\)\]]", string.Empty);
        var dash = t.IndexOf(" - ", StringComparison.Ordinal);
        if (dash > 0) t = t.Substring(0, dash);
        return t.Trim();
    }

    private static string Normalise(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s)
            if (char.IsLetterOrDigit(ch)) sb.Append(char.ToLowerInvariant(ch));
        return sb.ToString();
    }

    private static string KeyOf(string artist, string title) =>
        Normalise(artist) + "|" + Normalise(CleanTitle(title));
}
