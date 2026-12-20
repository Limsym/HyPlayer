using System;
using System.Collections.Generic;
using System.Linq;
using Windows.Data.Json;

namespace HyPlayer.Pages;

// Explicitly portable display metadata. No playback URL, local file handle, token or provider payload.
internal sealed class MusicAtlasTrack
{
    public string Id;
    public string Name;
    public string Alias;
    public string Translation;
    public string Disc;
    public int Number;
    public double Duration;
    public bool Vip;
    public bool Cloud;
    public bool Available = true;
    public string AlbumId;
    public string Album;
    public string Cover;
    public List<KeyValuePair<string, string>> Artists = new();

    internal static JsonValue S(string text) => JsonValue.CreateStringValue(text ?? "");
    internal static string Resource(string value) => MusicAtlasId.IsValid(value) ? value : "0";

    internal static string Artwork(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 2048 ||
            !Uri.TryCreate(value, UriKind.Absolute, out var uri) || !string.IsNullOrEmpty(uri.UserInfo) ||
            !uri.IsDefaultPort || (uri.Scheme != "http" && uri.Scheme != "https") ||
            !uri.Host.EndsWith(".music.126.net", StringComparison.OrdinalIgnoreCase)) return null;
        return "https://" + uri.Host + uri.AbsolutePath;
    }

    internal bool Valid => MusicAtlasId.IsValid(Id) && !string.IsNullOrWhiteSpace(Name) && Name.Length <= 1024 &&
        Duration >= 0 && Duration <= TimeSpan.FromDays(7).TotalMilliseconds;

    private static string Bounded(string text, int maximum = 1024)
    {
        if (string.IsNullOrEmpty(text)) return "";
        if (text.Length <= maximum) return text;
        return text.Substring(0, char.IsHighSurrogate(text[maximum - 1]) ? maximum - 1 : maximum);
    }

    public JsonObject ToJson()
    {
        if (!Valid) throw new InvalidOperationException("歌曲详情不完整。");
        var artists = new JsonArray();
        foreach (var artist in Artists.Take(128))
            artists.Add(new JsonObject { ["id"] = S(Resource(artist.Key)), ["name"] = S(Bounded(artist.Value)) });
        return new JsonObject
        {
            ["id"] = S(Id), ["name"] = S(Name), ["alias"] = S(Bounded(Alias)), ["translation"] = S(Bounded(Translation)),
            ["cd"] = S(Bounded(Disc, 80)), ["track"] = JsonValue.CreateNumberValue(Number),
            ["duration"] = JsonValue.CreateNumberValue(Duration), ["vip"] = JsonValue.CreateBooleanValue(Vip),
            ["cloud"] = JsonValue.CreateBooleanValue(Cloud), ["available"] = JsonValue.CreateBooleanValue(Available),
            ["album"] = new JsonObject { ["id"] = S(Resource(AlbumId)), ["name"] = S(Bounded(Album)), ["cover"] = S(Artwork(Cover)) },
            ["artists"] = artists
        };
    }

    public static MusicAtlasTrack Read(JsonObject value)
    {
        var album = value.GetNamedObject("album", new JsonObject());
        var song = new MusicAtlasTrack
        {
            Id = value.GetNamedString("id"), Name = value.GetNamedString("name"),
            Alias = Bounded(value.GetNamedString("alias", "")), Translation = Bounded(value.GetNamedString("translation", "")),
            Disc = Bounded(value.GetNamedString("cd", ""), 80), Number = checked((int)value.GetNamedNumber("track", -1)),
            Duration = value.GetNamedNumber("duration", 0), Vip = value.GetNamedBoolean("vip", false),
            Cloud = value.GetNamedBoolean("cloud", false), Available = value.GetNamedBoolean("available", true),
            AlbumId = Resource(album.GetNamedString("id", "")), Album = Bounded(album.GetNamedString("name", "")),
            Cover = Artwork(album.GetNamedString("cover", ""))
        };
        if (!song.Valid) throw new InvalidOperationException("歌曲详情无效。");
        foreach (var artist in value.GetNamedArray("artists", new JsonArray()).Take(128))
        {
            var row = artist.GetObject();
            song.Artists.Add(new KeyValuePair<string, string>(Resource(row.GetNamedString("id", "")), Bounded(row.GetNamedString("name", ""))));
        }
        return song;
    }
}
