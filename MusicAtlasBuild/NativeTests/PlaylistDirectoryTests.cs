using HyPlayer.HyPlayControl;
using Role = HyPlayer.HyPlayControl.PlaylistDirectory.Role;
using Command = HyPlayer.HyPlayControl.PlaylistDirectory.Command;

internal static class PlaylistDirectoryTests
{
    internal static async Task RunAsync(Action<bool, string> check)
    {
        const string owner = "9007199254740993";
        check(PlaylistDirectory.Classify(owner, owner, null, false, 0) == Role.Created, "my first ordinary playlist remains visible");
        check(PlaylistDirectory.Classify(owner, null, owner, false, 5) == Role.Favorites, "playlist owner fallback");
        check(PlaylistDirectory.Classify(owner, "72", null, true, 5) == Role.Saved, "saved favorites from another user");
        check(PlaylistDirectory.Classify(owner, null, null, false, 5) == Role.Unknown &&
              PlaylistDirectory.Classify(owner, owner, "71", false, 5) == Role.Unknown, "missing or conflicting identity is read only");
        check(PlaylistDirectory.FavoriteId(new[] { "0", "34", "34" }) == "34" &&
              PlaylistDirectory.FavoriteId(new[] { "34", "72" }) == null &&
              PlaylistDirectory.FavoriteId(Array.Empty<string>()) == null, "favorite list requires a unique candidate");
        foreach (var role in Enum.GetValues<Role>())
        foreach (var visible in new[] { false, true })
        {
            var action = PlaylistDirectory.ActionFor(role, false, visible);
            check((action == Command.Delete) == (role == Role.Created), "delete only a created ordinary playlist");
            check((action == Command.Unsubscribe) == (role == Role.Saved), "remove saved playlist using unsubscribe");
            check(PlaylistDirectory.ActionFor(role, true, visible) ==
                (visible && role == Role.Created ? Command.MakePublic : Command.None), "privacy requires own private playlist");
        }
        var ids = Enumerable.Range(1, 229).Select(i => i.ToString()).ToArray();
        var calls = new List<int>();
        var rows = await PlaylistDirectory.LoadAsync((int offset, int count, CancellationToken _) =>
        {
            calls.Add(offset);
            var section = ids.Skip(offset).Take(count).ToArray();
            if (offset == 100) section[0] = "7";
            return Task.FromResult(section);
        }, id => id, CancellationToken.None);
        check(calls.SequenceEqual(new[] { 0, 100, 200 }) && rows.SequenceEqual(ids.Where(id => id != "101")),
            "paged by raw slots, duplicate ignored and last row retained");
        calls.Clear();
        try
        {
            await PlaylistDirectory.LoadAsync((int offset, int count, CancellationToken _) =>
            {
                calls.Add(offset);
                return Task.FromResult(ids.Take(count).ToArray());
            }, id => id, CancellationToken.None);
            check(false, "repeated playlist page must not replace cache");
        }
        catch (InvalidOperationException) { check(calls.Count == 2, "repeated directory stops at second request"); }
        using var stop = new CancellationTokenSource();
        try
        {
            await PlaylistDirectory.LoadAsync((int offset, int count, CancellationToken _) =>
            {
                stop.Cancel();
                return Task.FromResult(new[] { owner });
            }, id => id, stop.Token);
            check(false, "stale directory cannot be published");
        }
        catch (OperationCanceledException) { check(true, "account left during request"); }
    }
}
