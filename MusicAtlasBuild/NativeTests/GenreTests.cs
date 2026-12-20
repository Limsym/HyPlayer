using HyPlayer.Pages;
using System.Net;
using System.Text;
using Windows.Data.Json;
using Windows.Storage;

internal static class GenreTests
{
    private sealed class Endpoint : HttpMessageHandler
    {
        internal int Requests;
        internal bool PrivateRequest;
        internal string Reply = """{"code":200,"data":{"blocks":[]}}""";
        internal bool Wait;
        internal HttpStatusCode Status = HttpStatusCode.OK;
        internal readonly TaskCompletionSource<bool> Waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests++;
            var url = request.RequestUri;
            if (request.Method != HttpMethod.Get || url?.Host != "music.163.com" || url.Scheme != "https" ||
                !url.Query.StartsWith("?songId=") || request.Headers.Contains("Cookie") || request.Headers.Authorization != null)
                PrivateRequest = true;
            if (Wait)
            {
                Waiting.TrySetResult(true);
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            return new HttpResponseMessage(Status) { Content = new StringContent(Reply, Encoding.UTF8, "application/json") };
        }
    }

    private static string Style(string style) => """
        {"code":200,"data":{"blocks":[{"code":"NOT_BASIC","creatives":[{"creativeType":"songTag",
          "resources":[{"uiElement":{"mainTitle":{"title":"ignored"}}}]}]},
        {"code":"SONG_PLAY_ABOUT_SONG_BASIC","creatives":[
          {"creativeType":"songTag","resources":[{"uiElement":{"mainTitle":{"title":" @style "}}},
            {"uiElement":{"mainTitle":{"title":"@style"}}},{"uiElement":{"mainTitle":{"title":"\t\t"}}}]},
          {"creativeType":"songBizTag","resources":[{"uiElement":{"mainTitle":{"title":"自信"}}},
            {"uiElement":{"mainTitle":{"title":"ignored"}}},{"uiElement":{"mainTitle":{"title":"自信"}}}]}]}]}}
        """.Replace("@style", style);

    public static async Task RunAsync(Action<bool, string> check)
    {
        var temp = Directory.CreateTempSubdirectory("HyPlayer-tags-");
        var target = Path.Combine(temp.FullName, MusicAtlasGenres.CacheName);
        try
        {
            var folder = await StorageFolder.GetFolderFromPathAsync(temp.FullName);
            var first = new Endpoint();
            var yesterday = DateTimeOffset.UtcNow.AddDays(-1).ToString("O");
            var expired = DateTimeOffset.UtcNow.AddDays(-31).ToString("O");
            var tomorrow = DateTimeOffset.UtcNow.AddDays(1).ToString("O");
            var seed = """{"1":{"styles":["挽歌"],"checkedAt":"@past"},"5":{"styles":["民谣"],"emotions":[],"checkedAt":"@fresh"}}"""
                .Replace("@past", expired).Replace("@fresh", yesterday);
            using var map = new MusicAtlasGenres(folder, first, () => Task.FromResult(seed));
            await map.InitializeAsync();
            check(map.Has("1") && !map.HasEmotions("1") && !map.IsFresh("1"), "keep old style cache visible");
            check(map.IsFresh("5") && map.Emotions("5").Count == 0, "fresh empty emotions");
            check(await map.SaveAsync() && !File.Exists(target), "seed-only reads do not rewrite disk");
            var cache = """
                {"1":{"styles":[" 流行 ","流行"],"emotions":["放松","放松","推广"],"checkedAt":"@fresh","private":"x"},
                 "2":null,"3":{"styles":[1]},"00":{"styles":["非法"]},
                 "4":{"styles":["摇滚"],"emotions":[],"checkedAt":"@future"},
                 "5":{"styles":["蓝调"],"emotions":[],"checkedAt":"@past"},
                 "6":{"styles":[],"emotions":[],"checkedAt":"@past"},"7":{"styles":["电音"],"checkedAt":"@fresh"}}
                """.Replace("@fresh", yesterday).Replace("@future", tomorrow).Replace("@past", expired);
            await File.WriteAllTextAsync(target, cache);
            await map.InitializeAsync();
            check(map.IsFresh("1") && map.Styles("1").Count == 1 && map.Styles("1")[0].GetString() == "流行" &&
                map.Emotions("1").Count == 1 && map.Emotions("1")[0].GetString() == "放松", "clean disk overrides old seed");
            check(!map.Has("2") && !map.Has("3") && !map.Has("00") && map.Has("7"), "skip malformed rows independently");
            check(map.Has("4") && !map.IsFresh("4") && !map.IsFresh("6") && !map.IsFresh("7"), "future, expired and legacy");
            check(map.Styles("5")[0].GetString() == "民谣", "newer seed wins");
            foreach (var id in new[] { null, "0", "-1", "01", " 1", "1 ", "1&x=3", "999999999999999999999" })
                check(!await map.FetchAsync(id, default), "ID validated before request");
            check(first.Requests == 0, "no request issued for invalid IDs");
            foreach (var bad in new[] { "", "null", "{}", """{"code":401}""", """{"code":200,"data":{}}""",
                """{"code":200,"data":{"blocks":null}}""", new string(' ', 2 * 1024 * 1024) + Style("超限") })
            {
                first.Reply = bad;
                check(!await map.FetchAsync("4", default) && map.Styles("4")[0].GetString() == "摇滚" &&
                    !map.IsFresh("4"), "invalid response retains cached data");
            }
            first.Reply = Style("电子");
            first.Status = HttpStatusCode.Redirect;
            check(!await map.FetchAsync("4", default) && !map.IsFresh("4"), "reject redirect");
            first.Status = HttpStatusCode.OK;
            check(await map.FetchAsync("4", default) && map.IsFresh("4") && map.Styles("4").Count == 1 &&
                map.Styles("4")[0].GetString() == "电子" && map.Emotions("4")[0].GetString() == "自信", "filtered response");
            check(!first.PrivateRequest, "public endpoint and no authentication headers");
            var second = new Endpoint();
            using var editor = new MusicAtlasGenres(folder, second, () => Task.FromResult("{}"));
            await editor.InitializeAsync();
            check(await editor.FetchAsync("10", default) && editor.IsFresh("10") && editor.Styles("10").Count == 0,
                "confirmed empty tags cached");
            await Task.Delay(10);
            second.Reply = Style("后摇");
            check(await editor.FetchAsync("4", default), "newer result from editor");
            check((await Task.WhenAll(editor.SaveAsync(), map.SaveAsync())).All(x => x), "concurrent editor and map writes");
            var stored = await File.ReadAllTextAsync(target);
            check(!stored.Contains("ignored") && !stored.Contains("private") && !stored.Contains("推广"), "disk field allowlist");
            using var restart = new MusicAtlasGenres(folder, new Endpoint(), () => Task.FromResult("{}"));
            await restart.InitializeAsync();
            check(restart.IsFresh("4") && restart.Styles("4")[0].GetString() == "后摇" && restart.IsFresh("10") &&
                restart.Has("7") && !restart.IsFresh("7"), "concurrent writes keep newest, legacy and disjoint entries");
            second.Wait = true;
            using var cancel = new CancellationTokenSource();
            var fetch = editor.FetchAsync("11", cancel.Token);
            await second.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(3));
            cancel.Cancel();
            var cancelled = false;
            try { await fetch; } catch (OperationCanceledException) { cancelled = true; }
            check(cancelled && !editor.Has("11"), "user cancellation distinct from failed request");
            check(await editor.SaveAsync() && await File.ReadAllTextAsync(target) == stored, "cancelled read has no side effects");

            File.Delete(target);
            Directory.CreateDirectory(target);
            check(await map.FetchAsync("12", default) && !await map.SaveAsync(), "cache write fault reported");
            Directory.Delete(target);
            check(await map.SaveAsync() && JsonObject.Parse(await File.ReadAllTextAsync(target)).ContainsKey("12"),
                "retry persists dirty entry without another network lookup");
        }
        finally { temp.Delete(true); }
    }
}
