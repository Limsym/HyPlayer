using HyPlayer.Pages;

internal static class PlaylistAddressTests
{
    internal static void Run(Action<bool, string> check)
    {
        // Same corpus as android/app/InputIdsTest. Pasted text is never navigated to.
        foreach (var text in new[]
        {
            " 3778678 ",
            "https://music.163.com/playlist?id=3778678",
            "https://music.163.com/#/playlist?id=3778678&userid=43",
            "分享歌单《测试》：https://y.music.163.com/m/playlist?id=3778678&uct=test（来自网易云音乐）",
            "https://music.163.com/playlist/detail?foo=5&id=3778678",
            "(https://music.163.com/#/playlist/detail?id=3778678)"
        })
            check(PlaylistAddress.Parse(text) == "3778678", "desktop and shared playlist links");
        foreach (var text in new[]
        {
            "001",
            "-5",
            "https://music.163.com.evil.example/playlist?id=1",
            "https://music.163.com/song?id=1",
            "https://music.163.com/playlist?id=1&id=2",
            "https://music.163.com/playlist?id=3.14",
            "https://music.163.com/playlist?userid=42",
            "https://music.163.com/playlist?name=id=12",
            "https://163cn.tv/test",
            "", null, "https://music.163.com/playlist?id=", "https://music.163.com/playlist?id&id=1",
            new string(' ', 10), new string('a', 2048) + " https://music.163.com/playlist?id=42"
        })
            check(PlaylistAddress.Parse(text) == null, "reject malformed and wrong-kind links");
        check(PlaylistAddress.Parse("9007199254740993") == "9007199254740993", "opaque large playlist ID");
    }
}
