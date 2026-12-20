using System;
using System.Collections.Generic;
using System.Linq;
using HyPlayer.Classes;

namespace HyPlayer.Pages;

internal static class MusicAtlasSongs
{
    public static MusicAtlasTrack FromSong(NCSong song)
    {
        if (song == null || song.DetailPending) return null;
        var track = new MusicAtlasTrack
        {
            Id = song.sid, Name = song.songname, Alias = song.alias, Disc = song.CDName,
            Number = song.TrackId, Translation = song.transname, Vip = song.IsVip, Cloud = song.IsCloud,
            Available = song.IsAvailable, Duration = song.LengthInMilliseconds, Album = song.Album?.name,
            AlbumId = MusicAtlasTrack.Resource(song.Album?.id), Cover = MusicAtlasTrack.Artwork(song.Album?.cover)
        };
        if (!track.Valid) return null;
        if (song.Artist != null)
            foreach (var artist in song.Artist.Where(a => a != null).Take(128))
                track.Artists.Add(new KeyValuePair<string, string>(MusicAtlasTrack.Resource(artist.id), artist.name ?? ""));
        return track;
    }

    // Keep a named, playable placeholder in the exact slot returned by the directory. Playback
    // resolves a URL from the canonical ID through the normal provider and its entitlement checks.
    public static NCSong ToSong(string id, MusicAtlasTrack row)
    {
        if (!MusicAtlasId.IsValid(id) || (row != null && (row.Id != id || !row.Valid)))
            throw new InvalidOperationException("歌曲信息与歌单不符。");
        var artists = row?.Artists.Select(a => new NCArtist
        {
            Type = HyPlayItemType.Netease, id = MusicAtlasTrack.Resource(a.Key), name = a.Value ?? ""
        }).ToList() ?? new List<NCArtist>();
        if (artists.Count == 0)
            artists.Add(new NCArtist { Type = HyPlayItemType.Netease, id = "0", name = row == null ? "详情待补" : "未知歌手" });
        return new NCSong
        {
            Type = HyPlayItemType.Netease, sid = id, songname = row?.Name ?? ("歌曲 " + id), DetailPending = row == null,
            alias = row?.Alias ?? "", transname = row?.Translation ?? "", CDName = row?.Disc ?? "", TrackId = row?.Number ?? -1,
            LengthInMilliseconds = row?.Duration ?? 0, IsVip = row?.Vip ?? false, IsCloud = row?.Cloud ?? false,
            IsAvailable = row?.Available ?? true, Artist = artists,
            Album = new NCAlbum
            {
                AlbumType = HyPlayItemType.Netease, id = MusicAtlasTrack.Resource(row?.AlbumId), name = row?.Album ?? "",
                cover = row?.Cover ?? "https://p4.music.126.net/UeTuwE7pvjBpypWLudqukA==/3132508627578625.jpg"
            }
        };
    }
}
