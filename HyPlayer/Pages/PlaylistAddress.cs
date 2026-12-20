using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace HyPlayer.Pages;

// Share text is data. Only the playlist ID is passed to the player. Never visit the
// pasted URL or follow a short-link redirect. Mirrors Android's InputIds.kt.
internal static class PlaylistAddress
{
    private static readonly Regex Link = new(
        @"(?<![a-z0-9+.-])https?://(?:y\.)?music\.163\.com/(?:\#/|m/)?playlist(?:/detail)?\?([^\s#，。！？；、（）<>""'《》]+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static string Parse(string value)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > 2048) return null;
        if (MusicAtlasId.IsValid(text)) return text;
        var match = Link.Match(text);
        if (!match.Success) return null;
        var values = match.Groups[1].Value.TrimEnd(')', ',', ';').Split('&')
            .Where(pair => pair == "id" || pair.StartsWith("id=", StringComparison.Ordinal)).ToArray();
        if (values.Length != 1 || values[0].Length <= 3) return null;
        var id = values[0].Substring(3);
        return MusicAtlasId.IsValid(id) ? id : null;
    }
}
