using HyPlayer.Pages;
using Windows.Foundation.Collections;

internal static class AccountSessionTests
{
    internal static void Run(Action<bool, string> check)
    {
        foreach (var invalid in new[] { null, "", " ", "a", "a@", "@d", "+", "+1", "+0 1", "+12 hello",
                 "+1234 12", "+1 ", "a b@example.invalid", "abc@@example.invalid", "123\n42", new string('7', 260) })
            check(!AccountSession.TryAddress(invalid, out _, out _, out _), "reject malformed input");
        check(AccountSession.TryAddress(" 1234567 ", out var number, out var region, out var mobile) &&
              number == "1234567" && mobile && region == null, "domestic digits");
        check(AccountSession.TryAddress("+44   1234567", out number, out region, out mobile) &&
              mobile && number == "1234567" && region == "44", "international prefix");
        check(AccountSession.TryAddress("user@example.invalid", out _, out _, out mobile) && !mobile, "email");
        check(AccountSession.AcceptIdentity(200, false, "123", "123") &&
              AccountSession.AcceptIdentity(200, false, "123", null), "valid identity and optional profile");
        check(!AccountSession.AcceptIdentity(401, false, "123", "123") &&
              !AccountSession.AcceptIdentity(200, true, "123", "123") &&
              !AccountSession.AcceptIdentity(200, false, "123", "321") &&
              !AccountSession.AcceptIdentity(200, false, "0", null), "never accept unverified identity");

        // Use isolated, in-memory WinRT property sets. No installed package settings are touched.
        var settings = new PropertySet();
        var stored = new PropertySet();
        var current = new Dictionary<string, string>();
        check(!AccountSession.Read(settings, stored, current), "fresh install");
        check(AccountSession.Replace(settings, stored, new Dictionary<string, string> { ["synthetic"] = "a" }),
            "save first session");
        check(AccountSession.Read(settings, stored, current) && AccountSession.Read(settings, stored, current) &&
              current.Count == 1 && current["synthetic"] == "a", "restore is idempotent");
        current.Clear();
        stored["damaged"] = 123;
        check(!AccountSession.Read(settings, stored, current) && current.Count == 0, "mixed-type store never partly read");
        IEnumerable<KeyValuePair<string, string>> Interrupted()
        {
            yield return new KeyValuePair<string, string>("new", "test");
            throw new IOException("simulated storage failure");
        }
        try { AccountSession.Replace(settings, stored, Interrupted()); throw new InvalidOperationException(); }
        catch (IOException) { }
        check(!AccountSession.Read(settings, stored, current) && current.Count == 0 &&
              !AccountSession.CanRestore(settings), "interrupted write prevents reuse");
        check(AccountSession.Replace(settings, stored, new Dictionary<string, string> { ["synthetic"] = "b" }) &&
              AccountSession.Read(settings, stored, current) && current.Count == 1 && current["synthetic"] == "b",
              "explicit sign-in after interruption");
        settings[AccountSession.SignOutMarker] = true;
        check(!AccountSession.Read(settings, stored, current), "sign-out survives a missed container clear");
        check(!AccountSession.Replace(settings, stored, new Dictionary<string, string>()) &&
              !AccountSession.CanRestore(settings) && stored.Count == 0, "empty session cannot undo sign-out");
        check(AccountSession.IsCallback(new Uri("https://music.163.com/back/sns?test=1")) &&
              !AccountSession.IsCallback(null) && !AccountSession.IsCallback(new Uri("https://example.invalid/back/sns")) &&
              !AccountSession.IsCallback(new Uri("https://music.163.com/back/other")), "callback origin and path");
    }
}
