using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.Data.Json;
using Windows.Storage;

namespace HyPlayer.Pages;

// Public song metadata has its own client. Never forward a player's cookies or follow a redirect.
internal sealed class MusicAtlasGenres : IDisposable
{
    internal const string CacheName = "music-atlas-genres-v1.json";
    private const int CacheLimit = 16 * 1024 * 1024;
    private const int EntryLimit = 30000;
    private static readonly SemaphoreSlim CacheGate = new(1, 1);
    private static readonly string[] MoodAllowlist = { "放松", "治愈", "悲伤", "平静", "活力", "思念", "浪漫", "孤独", "欢快", "苦情", "狂欢", "热血励志", "自信", "抑郁", "甜蜜" };
    private readonly HttpClient _http;
    private readonly StorageFolder _folder;
    private readonly Func<Task<string>> _seed;
    private readonly Dictionary<string, Entry> _cache = new(StringComparer.Ordinal);
    private readonly object _sync = new();
    private int _version;
    private int _saved;

    // Absence of the emotions field means an older, styles-only cache. It still needs a refresh.
    private sealed class Entry
    {
        public string[] Styles;
        public string[] Emotions;
        public DateTimeOffset Checked;
    }

    public MusicAtlasGenres() : this(ApplicationData.Current.LocalFolder,
        new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false },
        async () => await MusicAtlasFiles.ReadTextAsync(
            await Package.Current.InstalledLocation.GetFileAsync("Assets\\MusicAtlas\\genres.json"), CacheLimit)) { }

    internal MusicAtlasGenres(StorageFolder folder, HttpMessageHandler handler, Func<Task<string>> seed)
    {
        _folder = folder;
        _seed = seed;
        _http = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(12),
            MaxResponseContentBufferSize = 2 * 1024 * 1024
        };
    }

    private static void Add(List<string> tags, string value, bool mood)
    {
        var title = (value ?? "").Trim();
        if (title.Length == 0 || title.Length > 120 || title.Any(char.IsControl) ||
            (mood && !MoodAllowlist.Contains(title)) || tags.Count >= 64 || tags.Contains(title)) return;
        tags.Add(title);
    }

    private static string[] ReadTags(JsonArray data, bool mood)
    {
        var tags = new List<string>();
        foreach (var tag in data) Add(tags, tag.GetString(), mood);
        return tags.ToArray();
    }

    private static JsonArray ArrayOf(string[] tags)
    {
        var result = new JsonArray();
        if (tags != null) foreach (var tag in tags) result.Add(JsonValue.CreateStringValue(tag));
        return result;
    }

    private static Dictionary<string, Entry> Parse(string text)
    {
        var result = new Dictionary<string, Entry>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(text) || !JsonObject.TryParse(text, out var source)) return result;
        var now = DateTimeOffset.UtcNow;
        // Use Keys for projected WinRT objects. A corrupt entry must not discard its neighbours.
        foreach (var id in source.Keys)
        {
            if (!MusicAtlasId.IsValid(id)) continue;
            try
            {
                var item = source.GetNamedObject(id);
                if (!DateTimeOffset.TryParse(item.GetNamedString("checkedAt", ""), CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out var at) || at > now) at = DateTimeOffset.MinValue;
                result[id] = new Entry
                {
                    Styles = ReadTags(item.GetNamedArray("styles"), false),
                    Emotions = item.ContainsKey("emotions") ? ReadTags(item.GetNamedArray("emotions"), true) : null,
                    Checked = at
                };
            }
            catch (Exception) { /* Refetch just this ID. */ }
        }
        return result;
    }

    private static string Encode(Dictionary<string, Entry> data)
    {
        var root = new JsonObject();
        foreach (var pair in data.OrderByDescending(x => x.Value.Checked).Take(EntryLimit))
        {
            var row = pair.Value;
            var item = new JsonObject
            {
                ["styles"] = ArrayOf(row.Styles),
                ["checkedAt"] = JsonValue.CreateStringValue(row.Checked.ToString("O", CultureInfo.InvariantCulture))
            };
            if (row.Emotions != null) item["emotions"] = ArrayOf(row.Emotions);
            root[pair.Key] = item;
        }
        return root.Stringify();
    }

    private async Task<Dictionary<string, Entry>> ReadDiskAsync()
    {
        var item = await _folder.TryGetItemAsync(CacheName);
        if (item == null) return new Dictionary<string, Entry>();
        if (!(item is StorageFile file)) throw new InvalidOperationException("无法访问标签缓存。");
        var text = await MusicAtlasFiles.ReadTextAsync(file, CacheLimit);
        return await Task.Run(() => Parse(text));
    }

    private void Merge(Dictionary<string, Entry> incoming)
    {
        lock (_sync)
        {
            foreach (var pair in incoming)
                if (!_cache.TryGetValue(pair.Key, out var old) || pair.Value.Checked > old.Checked ||
                    (pair.Value.Checked == old.Checked && old.Emotions == null && pair.Value.Emotions != null))
                    _cache[pair.Key] = pair.Value;
        }
    }

    public async Task InitializeAsync()
    {
        try
        {
            var text = await _seed();
            Merge(await Task.Run(() => Parse(text)));
        }
        catch { /* The bundled seed is optional. */ }
        try { Merge(await ReadDiskAsync()); }
        catch { /* A damaged optional cache cannot block opening a playlist. */ }
    }

    private Entry Get(string id)
    {
        lock (_sync) return id != null && _cache.TryGetValue(id, out var entry) ? entry : null;
    }

    public bool Has(string id) => Get(id) != null;
    public bool HasEmotions(string id) => Get(id)?.Emotions != null;
    public bool IsFresh(string id)
    {
        var row = Get(id);
        if (row?.Emotions == null) return false;
        var age = DateTimeOffset.UtcNow - row.Checked;
        return age >= TimeSpan.Zero && age < TimeSpan.FromDays(30);
    }
    public JsonArray Styles(string id) => ArrayOf(Get(id)?.Styles);
    public JsonArray Emotions(string id) => ArrayOf(Get(id)?.Emotions);

    private static Entry DecodeResponse(byte[] bytes)
    {
        var body = JsonObject.Parse(new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF'));
        if (body.GetNamedNumber("code", 0) != 200) return null;
        // A missing or malformed blocks field is not evidence that a song has no tags.
        var blocks = body.GetNamedObject("data").GetNamedArray("blocks");
        var styles = new List<string>();
        var emotions = new List<string>();
        foreach (var b in blocks)
        {
            var block = b.GetObject();
            if (block.GetNamedString("code", "") != "SONG_PLAY_ABOUT_SONG_BASIC") continue;
            foreach (var c in block.GetNamedArray("creatives", new JsonArray()))
            {
                var creative = c.GetObject();
                var kind = creative.GetNamedString("creativeType", "");
                if (kind != "songTag" && kind != "songBizTag") continue;
                foreach (var r in creative.GetNamedArray("resources", new JsonArray()))
                {
                    var title = r.GetObject().GetNamedObject("uiElement", new JsonObject())
                        .GetNamedObject("mainTitle", new JsonObject()).GetNamedString("title", "");
                    Add(kind == "songTag" ? styles : emotions, title, kind == "songBizTag");
                }
            }
        }
        return new Entry { Styles = styles.ToArray(), Emotions = emotions.ToArray(), Checked = DateTimeOffset.UtcNow };
    }

    public async Task<bool> FetchAsync(string id, CancellationToken cancellation)
    {
        if (!MusicAtlasId.IsValid(id)) return false;
        cancellation.ThrowIfCancellationRequested();
        try
        {
            using var response = await _http.GetAsync("https://music.163.com/api/song/play/about/block/page?songId=" + id,
                HttpCompletionOption.ResponseContentRead, cancellation);
            response.EnsureSuccessStatusCode();
            var bytes = await response.Content.ReadAsByteArrayAsync();
            var fresh = await Task.Run(() => DecodeResponse(bytes), cancellation);
            cancellation.ThrowIfCancellationRequested();
            if (fresh == null) return false;
            lock (_sync)
            {
                _cache[id] = fresh;
                _version++;
            }
            return true;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { throw; }
        catch { return false; }
    }

    public async Task<bool> SaveAsync()
    {
        await CacheGate.WaitAsync();
        try
        {
            lock (_sync) if (_version == _saved) return true;
            // Map and individual editor may run at the same time. Take the newest entry per ID.
            Merge(await ReadDiskAsync());
            int writing;
            Dictionary<string, Entry> snapshot;
            lock (_sync)
            {
                writing = _version;
                snapshot = new Dictionary<string, Entry>(_cache, StringComparer.Ordinal);
            }
            var json = await Task.Run(() => Encode(snapshot));
            await MusicAtlasFiles.ReplaceAsync(_folder, CacheName, json, CacheLimit);
            // Fetches arriving during the write remain dirty for the next flush.
            lock (_sync) _saved = writing;
            return true;
        }
        catch { return false; }
        finally { CacheGate.Release(); }
    }

    public void Dispose() => _http.Dispose();
}
