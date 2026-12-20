using System;
using System.Collections.Generic;
using System.Linq;
using HyPlayer.Pages;

namespace HyPlayer.HyPlayControl;

// Each server mutation belongs to the song and account that originated it, not the song that
// happens to be playing when the response arrives. The UI only reflects successful changes.
internal sealed class PlaybackLikes
{
    private readonly object _gate = new();
    private readonly HashSet<string> _liked = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Change> _pending = new(StringComparer.Ordinal);
    private long _session;
    private bool _ready;
    private bool _loading;

    internal sealed class Change
    {
        public string Song { get; }
        public bool Like { get; }
        internal Change(string song, bool like) { Song = song; Like = like; }
    }

    internal void Reset(long session)
    {
        lock (_gate)
        {
            _session = session;
            _ready = _loading = false;
            _liked.Clear();
            _pending.Clear();
        }
    }

    internal bool Ready { get { lock (_gate) return _ready; } }
    internal string[] Snapshot() { lock (_gate) return _liked.ToArray(); }
    internal bool Contains(string song) { lock (_gate) return song != null && _liked.Contains(song); }

    internal bool BeginLoad(long session)
    {
        lock (_gate)
        {
            if (session != _session || _loading || _ready) return false;
            return _loading = true;
        }
    }

    internal bool FinishLoad(long session, IEnumerable<string> songs)
    {
        lock (_gate)
        {
            if (session != _session || !_loading) return false;
            _loading = false;
            if (songs == null) return false;
            _liked.Clear();
            foreach (var id in songs)
                if (MusicAtlasId.IsValid(id)) _liked.Add(id);
            return _ready = true;
        }
    }

    internal void ObserveChange(long session, IEnumerable<string> keys, bool liked)
    {
        lock (_gate)
        {
            if (session != _session || !_ready) return;
            foreach (var key in keys)
            {
                if (!MusicAtlasId.IsValid(key) || _pending.ContainsKey(key)) continue;
                if (liked) _liked.Add(key);
                else _liked.Remove(key);
            }
        }
    }

    internal Change BeginChange(long session, string song)
    {
        lock (_gate)
        {
            if (session != _session || !_ready || !MusicAtlasId.IsValid(song) || _pending.ContainsKey(song)) return null;
            var change = new Change(song, !_liked.Contains(song));
            _pending.Add(song, change);
            return change;
        }
    }

    internal bool Complete(Change change, bool success)
    {
        lock (_gate)
        {
            if (change == null || !_pending.TryGetValue(change.Song, out var current) ||
                !ReferenceEquals(change, current)) return false;
            _pending.Remove(change.Song);
            if (!success) return false;
            if (change.Like) _liked.Add(change.Song);
            else _liked.Remove(change.Song);
            return true;
        }
    }
}
