using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Windows.Data.Json;

namespace HyPlayer.Pages;

// One portable schema. Keep classification data, never tracks, account fields or stream URLs.
// Reading WebView schema 3 also strips its obsolete track list and browser preferences.
internal sealed class MusicAtlasDocument
{
    public const int Limit = 4 * 1024 * 1024;
    private static readonly string[] Dimensions = { "genre", "mood", "source" };
    public string Text { get; }
    public string Revision { get; } = Guid.NewGuid().ToString("N");
    public int Songs { get; }
    public int Cleared { get; }
    public JsonObject Value => JsonObject.Parse(Text);

    private MusicAtlasDocument(JsonObject state, int cleared)
    {
        Text = state.Stringify();
        Require(Encoding.UTF8.GetByteCount(Text) <= Limit);
        Songs = state.GetNamedObject("overrides").Count;
        Cleared = cleared;
    }

    public static JsonObject Message(string type, string requestId = "") => new()
    {
        ["v"] = JsonValue.CreateNumberValue(1),
        ["type"] = Str(type),
        ["requestId"] = Str(requestId ?? "")
    };

    public JsonObject Reply(string type = "configuration", string requestId = "")
    {
        var value = Message(type, requestId);
        value["revision"] = Str(Revision);
        if (type == "configuration" || type == "conflict") value["state"] = Value;
        return value;
    }

    public static JsonObject ReadMessage(string raw)
    {
        Require(raw != null && raw.Length <= Limit + 4096);
        var message = JsonObject.Parse(raw);
        Require(message.GetNamedNumber("v", 0) == 1 && message.GetNamedString("requestId", "").Length <= 64);
        return message;
    }

    private static JsonValue Str(string value) => JsonValue.CreateStringValue(value);
    private static void Require(bool ok)
    {
        if (!ok) throw new InvalidOperationException("分类配置与当前版本不兼容，原数据未变更。");
    }

    private static string Label(string value, int max = 160)
    {
        Require(!string.IsNullOrWhiteSpace(value) && value.Length <= max && !value.Any(char.IsControl));
        return value;
    }

    private static string CategoryId(string value)
    {
        Label(value);
        Require(new[] { "nc:", "mood:", "custom-", "g-", "m-", "s-" }
            .Any(prefix => value.StartsWith(prefix, StringComparison.Ordinal) && value.Length > prefix.Length));
        return value;
    }

    public static MusicAtlasDocument Parse(string text, bool importing = false)
    {
        Require(!string.IsNullOrWhiteSpace(text) && Encoding.UTF8.GetByteCount(text) <= Limit);
        return FromJson(JsonObject.Parse(text.TrimStart('\uFEFF')), importing);
    }

    public static MusicAtlasDocument FromJson(JsonObject source, bool importing = false)
    {
        var schema = source.GetNamedNumber("schema", 0);
        Require(schema == 4 || importing && schema == 3);
        var categories = new JsonArray();
        var dimensions = new Dictionary<string, string>(StringComparer.Ordinal);
        var parents = new Dictionary<string, string>(StringComparer.Ordinal);
        var original = source.GetNamedArray("categories");
        Require(original.Count > 0 && original.Count <= 4096);
        foreach (var node in original)
        {
            var c = node.GetObject();
            var id = CategoryId(c.GetNamedString("id"));
            var dim = c.GetNamedString("dim");
            var color = c.GetNamedString("color");
            Require(Dimensions.Contains(dim) && !dimensions.ContainsKey(id));
            Require(color.Length == 7 && color[0] == '#' && color.Skip(1).All(Uri.IsHexDigit));
            Require(id.StartsWith("custom-", StringComparison.Ordinal) ||
                (id.StartsWith("nc:", StringComparison.Ordinal) || id.StartsWith("g-", StringComparison.Ordinal)
                    ? dim == "genre" : id.StartsWith("s-", StringComparison.Ordinal) ? dim == "source" : dim == "mood"));
            dimensions[id] = dim;
            var item = new JsonObject
            {
                ["id"] = Str(id), ["name"] = Str(Label(c.GetNamedString("name"))),
                ["dim"] = Str(dim), ["color"] = Str(color)
            };
            if (c.ContainsKey("defaultHome")) item["defaultHome"] = JsonValue.CreateBooleanValue(c.GetNamedBoolean("defaultHome"));
            if (c.ContainsKey("parent")) item["parent"] = Str(parents[id] = CategoryId(c.GetNamedString("parent")));
            categories.Add(item);
        }
        foreach (var id in parents.Keys)
        {
            var parent = parents[id];
            Require(dimensions.TryGetValue(parent, out var dim) && dimensions[id] == dim && !parents.ContainsKey(parent));
        }

        var overrides = new JsonObject();
        var manual = source.GetNamedObject("overrides");
        Require(manual.Count <= 30000);
        var cleared = 0;
        // .NET Native handles projected JSON keys more reliably than projected JSON pairs.
        // Windows.Data.Json may enumerate object keys in a different order after parsing. Insert
        // entries deterministically so an unchanged document stays identical after a save/reopen.
        foreach (var id in manual.Keys.OrderBy(x => x, StringComparer.Ordinal))
        {
            Require(id.StartsWith("ncm-song-", StringComparison.Ordinal) &&
                long.TryParse(id.Substring(9), NumberStyles.None, CultureInfo.InvariantCulture, out var numeric) &&
                numeric > 0 && id == "ncm-song-" + numeric.ToString(CultureInfo.InvariantCulture));
            var row = manual.GetNamedObject(id);
            var entry = new JsonObject();
            foreach (var dim in row.Keys.OrderBy(x => x, StringComparer.Ordinal))
            {
                Require(Dimensions.Contains(dim));
                var tags = new JsonArray();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var tag in row.GetNamedArray(dim))
                {
                    var key = tag.GetString();
                    Require(dimensions.TryGetValue(key, out var actual) && actual == dim);
                    if (seen.Add(key)) tags.Add(Str(key));
                }
                if (tags.Count == 0) cleared++;
                entry[dim] = tags;
            }
            if (entry.Count > 0) overrides[id] = entry;
        }
        var active = source.GetNamedString("activeDim", "genre");
        Require(Dimensions.Contains(active));
        var home = new JsonArray();
        var pins = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in source.GetNamedArray("home", new JsonArray()))
        {
            // Older catalogs kept dormant home pins, including m-epic and m-dark.
            var id = CategoryId(item.GetString());
            if (pins.Add(id)) home.Add(Str(id));
        }
        Require(home.Count <= 4096);
        var expansion = new JsonObject();
        var modes = source.GetNamedObject("expansion", new JsonObject());
        foreach (var dim in Dimensions)
        {
            var mode = modes.GetNamedString(dim, "auto");
            Require(mode == "auto" || mode == "custom");
            expansion[dim] = Str(mode);
        }
        return new MusicAtlasDocument(new JsonObject
        {
            ["schema"] = JsonValue.CreateNumberValue(4), ["categories"] = categories,
            ["home"] = home, ["overrides"] = overrides, ["activeDim"] = Str(active), ["expansion"] = expansion
        }, cleared);
    }

    // Import merges missing (song, dimension) pairs and retains all local values, including [].
    public MusicAtlasDocument Merge(MusicAtlasDocument incoming, out int added, out int conflicts)
    {
        var local = Value;
        var remote = incoming.Value;
        var categories = local.GetNamedArray("categories");
        var catalog = categories.Select(x => x.GetObject()).ToDictionary(x => x.GetNamedString("id"), StringComparer.Ordinal);
        foreach (var node in remote.GetNamedArray("categories"))
        {
            var c = node.GetObject();
            if (!catalog.TryGetValue(c.GetNamedString("id"), out var existing)) categories.Add(c);
            else Require(existing.GetNamedString("dim") == c.GetNamedString("dim") &&
                existing.GetNamedString("parent", "") == c.GetNamedString("parent", "") &&
                (!c.GetNamedString("id").StartsWith("custom-", StringComparison.Ordinal) ||
                 c.GetNamedString("name") == existing.GetNamedString("name")));
        }
        var target = local.GetNamedObject("overrides");
        var incomingRows = remote.GetNamedObject("overrides");
        added = conflicts = 0;
        foreach (var id in incomingRows.Keys)
        {
            var record = incomingRows.GetNamedObject(id);
            var row = target.GetNamedObject(id, new JsonObject());
            foreach (var key in record.Keys)
            {
                if (!row.ContainsKey(key)) { row[key] = record[key]; added++; }
                else if (row[key].Stringify() != record[key].Stringify()) conflicts++;
            }
            target[id] = row;
        }
        return FromJson(local);
    }
}
