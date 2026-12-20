using System.Diagnostics;
using System.IO;
using System.Net.Http;
using HyPlayer.Pages;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Windows.Data.Json;
using Windows.Storage;

// Integration smoke test against the real WebView2 runtime. This neither activates nor registers a
// HyPlayer package. Both WebView2 data and the WinRT classification store are disposable fixtures.
internal static class Program
{
    private const string Url = MusicAtlasBrowser.Url;
    private static int _passed;
    private static void Check(bool value, string label)
    {
        if (!value) throw new InvalidOperationException(label);
        Console.WriteLine("PASS " + label);
        _passed++;
    }

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 1 || !File.Exists(Path.Combine(args[0], "index.html")) ||
            !File.Exists(Path.Combine(args[0], "classifications.json")))
        {
            Console.Error.WriteLine("Usage: BridgeTests <directory with unpacked MusicAtlas assets>");
            return 2;
        }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        var temp = Directory.CreateTempSubdirectory("HyPlayer-webview2-");
        var status = 1;
        try
        {
            using var form = new Form
            {
                Text = "HyPlayer isolated rendering test", ShowInTaskbar = false, Opacity = 0,
                ClientSize = new Size(1160, 860), FormBorderStyle = FormBorderStyle.None
            };
            using var web = new WebView2
            {
                CreationProperties = new CoreWebView2CreationProperties
                {
                    UserDataFolder = Path.Combine(temp.FullName, "browser"),
                    AdditionalBrowserArguments = "--disable-background-networking --no-first-run --disable-sync --disable-component-update"
                },
                Dock = DockStyle.Fill
            };
            form.Controls.Add(web);
            form.Shown += async (_, _) =>
            {
                try
                {
                    await Test(web, Path.GetFullPath(args[0]), temp.FullName).WaitAsync(TimeSpan.FromSeconds(90));
                    Console.WriteLine($"PASS WebView2 integration: {_passed} checks");
                    status = 0;
                }
                catch (Exception e) { Console.Error.WriteLine(e); }
                finally { form.Close(); }
            };
            Application.Run(form);
        }
        finally
        {
            for (var i = 0; i < 40 && Directory.Exists(temp.FullName); i++)
            {
                try { Directory.Delete(temp.FullName, true); }
                catch (IOException) { Thread.Sleep(100); }
                catch (UnauthorizedAccessException) { Thread.Sleep(100); }
            }
            if (Directory.Exists(temp.FullName)) Console.Error.WriteLine("Temporary test folder still in use: " + temp.FullName);
        }
        return status;
    }

    private static async Task Test(WebView2 control, string assets, string root)
    {
        var data = Directory.CreateDirectory(Path.Combine(root, "state"));
        var folder = await StorageFolder.GetFolderFromPathAsync(data.FullName);
        var seed = MusicAtlasDocument.Parse(await File.ReadAllTextAsync(Path.Combine(assets, "classifications.json")));
        Check(seed.Songs == 53 && seed.Cleared == 2, "public seed and two explicit clears");
        MusicAtlasStore Open() => new(folder, () => Task.FromResult(MusicAtlasDocument.Parse(seed.Text)));
        var store = Open();
        using var genres = new MusicAtlasGenres(folder, new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false },
            () => Task.FromResult("{}"));
        var ids = Enumerable.Range(1, 2240).Select(i => (9007199254740993L + i).ToString()).ToArray();
        MusicAtlasTrack Track(string id) => new MusicAtlasTrack
        {
            Id = id, Name = "晨光 " + id, Album = "合成样本", Duration = 81000,
            Artists = new List<KeyValuePair<string,string>> { new("72", "本地测试") }
        };
        var index = new MusicAtlasIndex<MusicAtlasTrack>(ids, ids.Length, ids.Where(i => i != ids[45]).Select(Track),
            true, null, t => t.Id);
        var snapshot = new MusicAtlasSnapshot("34", "音乐地图离线回归", index, genres);
        await control.EnsureCoreWebView2Async();
        var core = control.CoreWebView2;
        Console.WriteLine("Microsoft Edge WebView2 " + core.Environment.BrowserVersionString);
        var navigations = 0;
        MusicAtlasBrowser.Configure(core, assets, () => navigations++);
        var external = 0;
        var denied = 0;
        var blocked = 0;
        var canceled = 0;
        core.NavigationCompleted += (_, e) =>
        {
            Console.WriteLine($"Navigation {e.NavigationId} status {e.WebErrorStatus}, success {e.IsSuccess} URL {core.Source}");
            if (MusicAtlasBrowser.IsCanceled(e)) canceled++;
        };
        var plays = new List<string[]>();
        var starts = new List<string>();
        var ready = 0;
        var pending = false;
        var saved = 0;
        var conflicts = 0;
        var pendingMessages = 0;
        Exception bridgeError = null;
        core.NavigationStarting += (_, e) => { if (e.Cancel && e.Uri != Url) blocked++; };
        core.WebResourceRequested += (_, e) =>
        {
            if (e.Request.Uri.StartsWith("https://music-atlas.hyplayer.local/", StringComparison.Ordinal)) return;
            external++;
            if (e.Response?.StatusCode == 403) denied++;
            else e.Response = core.Environment.CreateWebResourceResponse(null, 403, "Test safety net", "");
        };
        core.WebMessageReceived += async (_, e) =>
        {
            try
            {
                if (e.Source != Url) throw new InvalidOperationException("untrusted source");
                var message = MusicAtlasDocument.ReadMessage(e.WebMessageAsJson);
                var type = message.GetNamedString("type", "");
                if (type == "ready")
                {
                    core.PostWebMessageAsJson((await store.ReadAsync()).Reply().Stringify());
                    core.PostWebMessageAsJson(snapshot.Message().Stringify());
                    ready++;
                }
                else if (type == "play")
                {
                    plays.Add(snapshot.Select(message, out var first));
                    starts.Add(first);
                    var response = MusicAtlasDocument.Message("accepted", message.GetNamedString("requestId"));
                    response["title"] = JsonValue.CreateStringValue("已接收");
                    core.PostWebMessageAsJson(response.Stringify());
                }
                else if (type == "pending")
                {
                    pending = message.GetNamedBoolean("value");
                    pendingMessages++;
                }
                else if (type == "saveState")
                {
                    var reply = await store.SaveMessageAsync(message, control);
                    if (reply.GetNamedString("type") == "saved") saved++;
                    else if (reply.GetNamedString("type") == "conflict") conflicts++;
                    else throw new InvalidOperationException("saveState rejected");
                    core.PostWebMessageAsJson(reply.Stringify());
                }
            }
            catch (Exception error) { bridgeError = error; }
        };

        async Task Wait(Func<bool> predicate, string reason)
        {
            var timer = Stopwatch.StartNew();
            while (!predicate())
            {
                if (bridgeError != null) throw bridgeError;
                if (timer.ElapsedMilliseconds > 9000) throw new TimeoutException(reason);
                await Task.Delay(25);
            }
        }
        async Task Until(string script, string reason)
        {
            var timer = Stopwatch.StartNew();
            while (await core.ExecuteScriptAsync(script) != "true")
            {
                if (bridgeError != null) throw bridgeError;
                if (timer.ElapsedMilliseconds > 9000) throw new TimeoutException(reason);
                await Task.Delay(25);
            }
        }
        async Task Click(string selector)
        {
            var arg = System.Text.Json.JsonSerializer.Serialize(selector);
            if (await core.ExecuteScriptAsync("(()=>{const b=document.querySelector(" + arg + "); if(!b)return false; b.click();return true;})()") != "true")
                throw new InvalidOperationException("missing test control " + selector);
        }

        var timer = Stopwatch.StartNew();
        core.Navigate(Url);
        await Wait(() => ready == 1, "ready");
        await Until("document.querySelectorAll('.song').length===80", "initial playlist");
        Console.WriteLine($"WebView2 ready and first 2240 render: {timer.ElapsedMilliseconds} ms");
        await Click("#randomBtn");
        await Wait(() => plays.Count >= 1, "full queue");
        Check(plays[0].SequenceEqual(ids) && starts[0] == ids[0], "complete 2240 string IDs including pending details");
        var missing = ids[45];
        index.Merge(new[] { missing }, new[] { Track(missing) });
        snapshot.ApplyDetails(missing, index.Find(missing));
        core.PostWebMessageAsJson(snapshot.Message(new[] { missing }).Stringify());
        await Until("document.body.innerText.includes('晨光 " + missing + "')", "update one pending slot");
        await core.ExecuteScriptAsync($"(()=>{{const s=document.getElementById('search');s.value='{missing}';s.dispatchEvent(new Event('input'));}})()");
        await Until("document.querySelectorAll('.song').length===1", "search result");
        await Click("#randomBtn");
        await Wait(() => plays.Count == 2, "filtered queue");
        Check(plays[1].SequenceEqual(new[] { missing }) && starts[1] == missing && saved == 0, "delta, scoped search, no unsolicited saves");

        await Click(".song button");
        await Click("[data-editor-dim='mood']");
        await Click("[data-edit-category='mood:浪漫']");
        await Wait(() => saved == 1 && !pending, "revision acknowledgement");
        var key = "ncm-song-" + missing;
        var persisted = await Open().ReadAsync();
        var manual = persisted.Value.GetNamedObject("overrides").GetNamedObject(key);
        Check(persisted.Songs == 54 && manual.GetNamedArray("mood").Any(t => t.GetString() == "mood:浪漫") &&
            pendingMessages >= 2, "editor acknowledgement and cold WinRT store read");

        // Simulate a second editor saving another dimension just before this one submits.
        var other = Open();
        var externalBase = await other.ReadAsync();
        var externalValue = externalBase.Value;
        externalValue.GetNamedObject("overrides").GetNamedObject(key)["source"] = new JsonArray();
        var otherWrite = await other.CommitAsync(MusicAtlasDocument.FromJson(externalValue), externalBase.Revision, other, false);
        Check(otherWrite == null, "second editor writes explicit clear");
        await Click("[data-edit-category='mood:甜蜜']");
        await Wait(() => saved == 2 && !pending, "conflict rebase");
        var merged = (await Open().ReadAsync()).Value.GetNamedObject("overrides").GetNamedObject(key);
        Check(conflicts == 1 && merged.GetNamedArray("source").Count == 0 &&
            merged.GetNamedArray("mood").Any(t => t.GetString() == "mood:甜蜜"), "cross-window independent edits preserved");
        await Click("#closeDetails");
        store = Open();
        core.Reload();
        await Wait(() => ready == 2, "reloaded page");
        await Until("document.querySelectorAll('.song').length===80", "reloaded map");
        await Click("[data-track='" + key + "'] button");
        await Click("[data-editor-dim='mood']");
        await Until("document.querySelector('[data-edit-category=\"mood:甜蜜\"]').getAttribute('aria-pressed')==='true'", "cold editor after reload");
        Check(saved == 2 && plays.Count == 2, "reload restores editor without replaying or saving");
        await Click("#closeDetails");
        Check(external == 0, "no external requests from the local page");
        core.Navigate("https://invalid.example/denied");
        await Wait(() => blocked > 0, "navigation guard");
        await Wait(() => canceled > 0, "navigation canceled");
        await Until("location.href==='" + Url + "' && document.querySelectorAll('.song').length===80", "document preserved");
        Check(blocked == 1 && canceled == 1 && denied == external && core.Source == Url && navigations == 2,
            $"off-site navigation canceled, {denied}/{external} resource attempts rejected locally");
        await Click("#randomBtn");
        await Wait(() => plays.Count == 3, "play after blocked navigation");
        Check(plays[2].SequenceEqual(ids) && saved == 2, "map remains usable after canceled navigation");
        if (bridgeError != null) throw bridgeError;
    }
}
