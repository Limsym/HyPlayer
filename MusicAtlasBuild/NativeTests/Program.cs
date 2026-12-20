using HyPlayer.HyPlayControl;
using HyPlayer.Pages;
using Windows.Data.Json;

if (args.Length == 1 && args[0] is "--lifetime" or "--natural-lifetime")
{
    await PlayerLifetimeTests.RunAsync(args[0] == "--natural-lifetime");
    return;
}

if (args.Length == 1 && args[0].StartsWith("--continuity=", StringComparison.Ordinal))
{
    if (!int.TryParse(args[0].Substring("--continuity=".Length), out var seconds) || seconds is < 1 or > 43200)
        throw new ArgumentException("Choose 1 to 43200 seconds.");
    await PlayerContinuityTests.RunAsync(seconds);
    return;
}

// Optional interoperability check. Always write a separate new file, never replace the supplied export.
if (args.Length == 2)
{
    var imported = MusicAtlasDocument.Parse(File.ReadAllText(args[0]), true);
    var parsed = MusicAtlasDocument.Parse(imported.Text);
    if (parsed.Songs != imported.Songs || parsed.Cleared != imported.Cleared)
        throw new InvalidDataException("Classification round-trip mismatch.");
    using var output = new StreamWriter(new FileStream(args[1], FileMode.CreateNew, FileAccess.Write));
    output.Write(parsed.Text);
    Console.WriteLine($"Interop schema 4: {parsed.Songs} songs, {parsed.Cleared} cleared dimensions");
}
var checks = 0;
void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException("FAIL " + message);
    checks++;
}
void Reject(Action action, string label)
{
    try { action(); }
    catch (InvalidOperationException) { checks++; return; }
    throw new InvalidOperationException("Accepted invalid " + label);
}

var random = new Random(42);
foreach (var size in new[] { 0, 1, 2, 16, 200, 2240, 5000 })
{
    for (var round = 0; round < 50; round++)
    {
        var pinned = size > 0 && round % 2 == 1 ? random.Next(size) : -1;
        var order = PlaybackOrder.Shuffle(size, pinned, random);
        Check(order.Length == size && order.Distinct().Count() == size &&
            order.All(i => i >= 0 && i < size), "shuffle permutation");
        if (pinned != -1) Check(order[0] == pinned, "pin playing track");
        for (var i = 0; i < order.Length; i++)
            Check(PlaybackOrder.ResolveRow(i, size, order) == order[i], "mapped selection");
    }
}
Check(PlaybackOrder.ResolveRow(1, 3, new[] { 2, 1, 0 }) == 1, "fixed point in shuffle");
Check(PlaybackOrder.ResolveRow(-1, 3, null) == -1, "negative row");
Check(PlaybackOrder.ResolveRow(1, 2, new[] { 1 }) == -1, "stale order");
Check(PlaybackOrder.AfterRemoval(2, 2, 3) == 0, "last item removal wraps to first");
Check(PlaybackOrder.AfterRemoval(0, 0, 1) == -1, "only item");
Check(PlaybackOrder.AfterRemoval(2, 1, 3) == 1 && PlaybackOrder.AfterRemoval(1, 1, 3) == 1, "preserve or advance slot");
Check(PlaybackOrder.ClampSeek(TimeSpan.FromSeconds(-3), TimeSpan.FromSeconds(2)) == TimeSpan.Zero, "negative seek");
Check(PlaybackOrder.ClampSeek(TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(2)) == TimeSpan.FromMilliseconds(1999), "tail seek");
Check(PlaybackOrder.MediaAddress("http://m8.music.126.net/one?x=1%2B2", false) == "https://m8.music.126.net/one?x=1%2B2", "TLS upgrade");
Reject(() => PlaybackOrder.MediaAddress("http://m8.music.126.net.example.invalid/a", false), "suffix");
Reject(() => PlaybackOrder.MediaAddress("https://name:pw@example.invalid/a", false), "credentials");
Reject(() => PlaybackOrder.MediaAddress("", false), "empty source");
var failure = new PlaybackFailures(3);
Check(failure.MayAdvance(0, 1, 3) && failure.MayAdvance(1, 2, 3) && !failure.MayAdvance(2, 0, 3), "no skip cycle");
failure.Reset();
Check(!failure.MayAdvance(0, 0, 1), "no single-item retry");
failure.Reset();
Check(Enumerable.Range(0, 3).All(i => failure.MayAdvance(i, i + 1, 7)) && !failure.MayAdvance(3, 4, 7), "bounded failures");
var ids = Enumerable.Range(1, 2240).Select(i => i.ToString()).ToList();
var index = new MusicAtlasIndex<string>(ids, 2240, Array.Empty<string>(), false, null, x => x);
foreach (var batch in ids.Chunk(500))
    index.Merge(batch, batch.AsEnumerable().Reverse().Where(x => x != "46").Concat(new[] { "999999", batch[0] }));
Check(index.Known == 2239 && index.Pending.SequenceEqual(new[] { "46" }), "sparse details");
index.Merge(index.Pending, new[] { "46" });
Check(index.Ordered.SequenceEqual(ids) && index.Missing == 0, "retry in original order");
var cache = new MusicAtlasIndex<string>(ids, ids.Count, ids, true, new[] { "2" }, x => x);
Check(cache.Known == 2240 && cache.Missing == 1 && cache.Pending[0] == "2", "retain stale data and retry one");
Reject(() => new MusicAtlasIndex<string>(ids, 2241, ids, true, null, x => x), "partial directory");
Reject(() => new MusicAtlasIndex<string>(new[] { "0", "2" }, 2, ids, true, null, x => x), "invalid ID");
var known = new HashSet<string> { "A", "B", "C", "D" };
MusicAtlasSelection.Validate("now", "now", new[] { "D", "B" }, "B", known);
Reject(() => MusicAtlasSelection.Validate("now", "old", new[] { "D", "B" }, "B", known), "stale source");
Reject(() => MusicAtlasSelection.Validate("now", "now", new[] { "D", "B" }, "C", known), "bad start");
Reject(() => MusicAtlasSelection.Validate("now", "now", new[] { "D", "D" }, "D", known), "duplicate");
Reject(() => MusicAtlasSelection.Validate("now", "now", new[] { "D", "X" }, "D", known), "foreign track");

var seed = MusicAtlasDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "classifications.json")));
Check(seed.Songs == 53 && seed.Cleared == 2, "existing classifications including empty manual tags");
Check(seed.Value.GetNamedArray("home").Any(x => x.GetString() == "m-epic"), "legacy pin");
Check(seed.Reply("saved", "q").GetNamedString("revision") == seed.Revision, "ack revision");
Check(!seed.Reply("saved").ContainsKey("state") && seed.Reply("conflict").ContainsKey("state"), "ack / conflict");
var v3 = seed.Value;
v3["schema"] = JsonValue.CreateNumberValue(3);
v3["tracks"] = JsonArray.Parse("[{\"temporaryUrl\":\"removed\"}]");
v3["account"] = JsonValue.CreateStringValue("removed");
v3.GetNamedArray("categories")[0].GetObject()["injected"] = JsonValue.CreateStringValue("removed");
var clean = MusicAtlasDocument.FromJson(v3, true);
Check(!clean.Text.Contains("removed") && clean.Value.GetNamedNumber("schema") == 4, "schema 3 import allowlist");
Reject(() => MusicAtlasDocument.FromJson(v3), "schema 3 native save");
var edits = clean.Value;
edits.GetNamedObject("overrides")["ncm-song-99999999999"] = JsonObject.Parse("{\"genre\":[]}");
edits.GetNamedObject("overrides").GetNamedObject("ncm-song-863849628")["mood"] = JsonArray.Parse("[\"mood:浪漫\"]");
var combined = seed.Merge(MusicAtlasDocument.FromJson(edits), out int added, out int conflicts);
Check(combined.Songs == 54 && combined.Cleared == 3 && added == 1 && conflicts == 1, "merge keeps explicit empty");
Check(combined.Value.GetNamedObject("overrides").GetNamedObject("ncm-song-863849628").GetNamedArray("mood").Count == 0, "local clear retained");
edits.GetNamedObject("overrides")["ncm-song-99999999999"] = JsonObject.Parse("{\"genre\":[\"mood:浪漫\"]}");
Reject(() => MusicAtlasDocument.FromJson(edits), "wrong dimension");
var bad = seed.Value;
bad.GetNamedObject("overrides")["ncm-song-01"] = new JsonObject();
Reject(() => MusicAtlasDocument.FromJson(bad), "leading zero");
bad = seed.Value;
bad.GetNamedArray("categories")[0].GetObject()["parent"] = bad.GetNamedArray("categories")[0].GetObject()["id"];
Reject(() => MusicAtlasDocument.FromJson(bad), "category cycle");
Reject(() => MusicAtlasDocument.ReadMessage("{\"v\":2}"), "unknown bridge version");
Reject(() => MusicAtlasDocument.Parse(new string('a', MusicAtlasDocument.Limit + 1)), "oversized document");
await StorageTests.RunAsync(seed, Check);
await GenreTests.RunAsync(Check);
await PlaylistTests.RunAsync(Check);
await PlaybackJournalTests.RunAsync(Check);
Check(PlaybackTimeline.Clock(TimeSpan.FromSeconds(61)) == "1:01" &&
      PlaybackTimeline.Clock(TimeSpan.FromHours(25.5)) == "25:30:00" &&
      PlaybackTimeline.Clock(TimeSpan.FromTicks(-1)) == "0:00", "short and long playback clocks");
foreach (var invalid in new[] { double.NaN, double.NegativeInfinity, double.PositiveInfinity, -5d, 0d })
    Check(PlaybackTimeline.Duration(invalid) == TimeSpan.Zero &&
          PlaybackTimeline.Percent(TimeSpan.FromSeconds(60), invalid) == 0, "unknown length");
Check(PlaybackTimeline.Percent(TimeSpan.FromSeconds(1), 500) == 100 &&
      PlaybackTimeline.Percent(TimeSpan.FromSeconds(-1), 500) == 0, "bounded timeline");
await PlaybackRequestTests.RunAsync(Check);
await PlaybackLikeTests.RunAsync(Check);
await PlaybackCatalogTests.RunAsync(Check);
await PlaylistDirectoryTests.RunAsync(Check);
AccountSessionTests.Run(Check);
PlaylistAddressTests.Run(Check);
await SearchTests.RunAsync(Check).WaitAsync(TimeSpan.FromSeconds(5));
await LocalAudioCatalogTests.RunAsync(Check).WaitAsync(TimeSpan.FromSeconds(25));
await PlaybackFadeTests.RunAsync(Check).WaitAsync(TimeSpan.FromSeconds(3));
await MediaTests.RunAsync(Check).WaitAsync(TimeSpan.FromSeconds(45));
if (args.Contains("--player")) await PlayerDeviceTests.RunAsync(Check).WaitAsync(TimeSpan.FromSeconds(35));
QueueEditTests.Run(Check);
FeedTests.Run(Check);
await PlaybackHistoryTests.RunAsync(Check);
TimelineTests.Run(Check);
Console.WriteLine($"PASS {checks:N0} assertions, queue, selection, recovery, sparse batches, classification migration and conflict handling");
