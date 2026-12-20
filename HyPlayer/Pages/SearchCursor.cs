using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.HyPlayControl;

namespace HyPlayer.Pages;

// All mutations happen on the page dispatcher. A request describes the submitted query,
// not the edit box. Only a successful response may advance the displayed page.
internal sealed class SearchCursor
{
    internal const int Limit = 30;
    internal string Keyword { get; private set; } = "";
    internal string Kind { get; private set; } = "1";
    internal int Page { get; private set; }
    internal bool More { get; private set; }
    private readonly PlaybackRequests _requests = new();

    internal readonly struct Query
    {
        internal readonly string Keyword;
        internal readonly string Kind;
        internal readonly int Page;
        internal readonly long Session;
        internal readonly PlaybackRequests.Request Request;
        internal CancellationToken Token => Request.Token;
        internal int Offset => checked(Page * Limit);
        internal Query(string keyword, string kind, int page, long session, PlaybackRequests.Request request)
        {
            Keyword = keyword;
            Kind = kind;
            Page = page;
            Session = session;
            Request = request;
        }
    }

    internal void Reset(string keyword, string kind)
    {
        Cancel();
        Keyword = keyword?.Trim() ?? "";
        Kind = kind ?? "1";
        Page = 0;
        More = false;
    }

    internal Query Begin(int target, long session)
    {
        if (target < 0 || target > int.MaxValue / Limit) throw new ArgumentOutOfRangeException(nameof(target));
        return new Query(Keyword, Kind, target, session, _requests.Begin());
    }

    internal bool Current(Query query, long session) => session == query.Session &&
        query.Request.Version == _requests.Version && !query.Token.IsCancellationRequested && _requests.Loading;

    internal bool Complete(Query query, long session, int total, int returned)
    {
        if (!Current(query, session)) return false;
        _requests.Finish(query.Request);
        // An index can shrink between calls. Keep the existing, navigable page on screen.
        if (returned == 0 && query.Page > Page)
        {
            More = false;
            return false;
        }
        Page = query.Page;
        More = returned > 0 && total > (Page + 1L) * Limit;
        return true;
    }

    internal void Cancel() => _requests.Invalidate();
}

// A suggestion request never controls main search results. A stale or failed hint should
// quietly disappear, leaving Enter and the search button available.
internal sealed class SearchHints
{
    private readonly PlaybackRequests _pending = new();
    internal void Clear() => _pending.Invalidate();

    internal async Task<string[]> ReadAsync(string text,
        Func<string, CancellationToken, Task<IEnumerable<string>>> retrieve, int delay = 220)
    {
        var term = text?.Trim();
        if (string.IsNullOrEmpty(term))
        {
            Clear();
            return null;
        }
        var current = _pending.Begin();
        try
        {
            await Task.Delay(delay, current.Token);
            var hints = await retrieve(term, current.Token);
            current.Token.ThrowIfCancellationRequested();
            return hints?.Select(s => s?.Trim()).Where(s => !string.IsNullOrEmpty(s))
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(10).ToArray();
        }
        catch (Exception) { return null; }
        finally { _pending.Finish(current); }
    }
}
