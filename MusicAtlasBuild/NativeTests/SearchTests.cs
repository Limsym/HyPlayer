using HyPlayer.Pages;

internal static class SearchTests
{
    internal static async Task RunAsync(Action<bool, string> check)
    {
        var cursor = new SearchCursor();
        const long session = 22;
        foreach (var kind in new[] { "1", "10", "100", "1000", "1002", "1004", "1006", "1009", "1014" })
        {
            cursor.Reset("  雨天  ", kind);
            var first = cursor.Begin(0, session);
            check(first.Kind == kind && first.Keyword == "雨天" && first.Offset == 0, "capture search request");
            check(cursor.Complete(first, session, 31, 30) && cursor.More, "one result on next page");
            check(!cursor.Complete(first, session, 30, 30) && cursor.More, "reject duplicate completion");
            var old = cursor.Begin(1, session);
            var current = cursor.Begin(1, session);
            check(old.Token.IsCancellationRequested && !cursor.Complete(old, session, 320, 30), "late page");
            check(!cursor.Complete(current, session + 1, 31, 1) && cursor.Page == 0, "other account");
            cursor.Cancel();
            check(cursor.Page == 0 && cursor.More && !cursor.Current(current, session), "failed page keeps prior navigation");
            var retry = cursor.Begin(1, session);
            check(retry.Offset == 30 && cursor.Complete(retry, session, 60, 30) &&
                  cursor.Page == 1 && !cursor.More, "exact multiple");
            var back = cursor.Begin(0, session);
            check(cursor.Complete(back, session, 35, 30) && cursor.More, "back page");
            check(!cursor.Complete(cursor.Begin(1, session), session, 35, 0) && !cursor.More && cursor.Page == 0,
                "index shrank, do not replace displayed page");
            var late = cursor.Begin(2, session);
            cursor.Reset("历史记录", "1006");
            var history = cursor.Begin(0, session);
            check(history.Keyword == "历史记录" && history.Kind == "1006" && history.Offset == 0 &&
                  !cursor.Complete(late, session, 118, 30), "new query invalidates previous query");
            check(cursor.Complete(history, session, 0, 0) && !cursor.More, "empty first page");
            for (var total = 1; total < 221; ++total)
            {
                var page = (total - 1) / SearchCursor.Limit;
                var query = cursor.Begin(page, session);
                check(cursor.Complete(query, session, total, total - query.Offset) && !cursor.More,
                      "no additional request at the end");
            }
        }

        var hints = new SearchHints();
        var fetchCount = 0;
        Task<IEnumerable<string>> Read(string term, CancellationToken cancellation)
        {
            Interlocked.Increment(ref fetchCount);
            return Task.FromResult<IEnumerable<string>>(new[] { term, "ABC", " abc ", "  ", null, term + "  " });
        }
        var pending = hints.ReadAsync("旧", Read, 10000);
        var found = await hints.ReadAsync("  新 ", Read, 0);
        check((await pending) == null && fetchCount == 1 && found.SequenceEqual(new[] { "新", "ABC" }),
            "debounce and deduplicate suggestions");
        var provider = new TaskCompletionSource<IEnumerable<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var lateHints = hints.ReadAsync("旧", (_, _) => provider.Task, 0);
        hints.Clear();
        provider.SetResult(new[] { "旧值" });
        check((await lateHints) == null, "ignore late result after blur");
        check((await hints.ReadAsync(" ", Read, 0)) == null && fetchCount == 1, "cleared box skips network");
        check((await hints.ReadAsync("a", (_, _) => throw new IOException(), 0)) == null, "unavailable hints");
        var many = await hints.ReadAsync("a", (_, _) => Task.FromResult(Enumerable.Range(0, 120).Select(x => x.ToString())), 0);
        check(many.Length == 10 && many[9] == "9", "bounded hints preserve provider order");
    }
}
