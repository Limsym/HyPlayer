using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;

namespace HyPlayer.HyPlayControl;

// Keep the same observable instance for x:Bind. New pages append incrementally. Replacement,
// removal, sorting or a new query publishes a single snapshot in the exact source order.
internal sealed class PlaybackFilter<T> : IDisposable where T : class
{
    private readonly Func<T, string, bool> _matches;
    private ObservableCollection<T> _source;
    private bool _disposed;
    internal PlaybackRows<T> Rows { get; } = new();
    internal string Query { get; private set; } = "";
    internal event Action Refreshed;

    internal PlaybackFilter(Func<T, string, bool> matches) => _matches = matches;

    internal void Bind(ObservableCollection<T> source)
    {
        if (_disposed || ReferenceEquals(_source, source)) return;
        if (_source != null) _source.CollectionChanged -= Changed;
        _source = source;
        if (_source != null) _source.CollectionChanged += Changed;
        Rebuild();
    }

    internal void Submit(string text)
    {
        var query = text?.Trim() ?? "";
        if (_disposed || string.Equals(query, Query, StringComparison.OrdinalIgnoreCase)) return;
        Query = query;
        Rebuild();
    }

    private bool Includes(T row) => row != null && (Query.Length == 0 || _matches(row, Query));

    private void Rebuild()
    {
        Rows.Replace(_source == null ? Array.Empty<T>() : _source.Where(Includes).ToList());
        Refreshed?.Invoke();
    }

    private void Changed(object sender, NotifyCollectionChangedEventArgs e)
    {
        if (_disposed || !ReferenceEquals(sender, _source)) return;
        if (e.Action == NotifyCollectionChangedAction.Add && e.NewItems != null &&
            e.NewStartingIndex == _source.Count - e.NewItems.Count)
        {
            foreach (var row in e.NewItems.OfType<T>()) if (Includes(row)) Rows.Add(row);
            return;
        }
        Rebuild();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Refreshed = null;
        if (_source != null) _source.CollectionChanged -= Changed;
        _source = null;
        Rows.Clear();
    }
}
