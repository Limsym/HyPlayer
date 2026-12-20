using System;
using System.Collections.Generic;
using System.Linq;

namespace HyPlayer.Pages;

// Only an independently verified identity can own a queue or private history.
// The sign-out marker is written first. A partial settings write must never restore the
// previous account or promote an incomplete replacement at the next launch.
internal static class AccountSession
{
    internal const string SignOutMarker = "hyplayer-signed-out-v1";

    internal static bool CanRestore(IDictionary<string, object> settings) =>
        !settings.TryGetValue(SignOutMarker, out var marker) || marker is false;

    internal static bool AcceptIdentity(int status, bool anonymous, string account, string profile)
        => status == 200 && !anonymous && MusicAtlasId.IsValid(account) &&
           (string.IsNullOrEmpty(profile) || profile == account);

    internal static bool TryAddress(string input, out string address, out string country, out bool phone)
    {
        address = input?.Trim() ?? "";
        country = null;
        phone = false;
        if (address.Length == 0 || address.Length > 254 || address.Any(char.IsControl)) return false;
        if (address[0] == '+')
        {
            var split = address.IndexOf(' ');
            if (split < 2 || split > 4) return false;
            country = address.Substring(1, split - 1);
            address = address.Substring(split + 1).Trim();
            if (country[0] == '0' || !Digits(country)) return false;
        }
        phone = Digits(address);
        if (phone) return address.Length <= 15;
        var at = address.IndexOf('@');
        return country == null && at > 0 && at < address.Length - 1 && at == address.LastIndexOf('@') &&
            !address.Any(char.IsWhiteSpace);
    }

    private static bool Digits(string value) => value.Length > 0 && value.All(c => c >= '0' && c <= '9');

    internal static bool Replace(IDictionary<string, object> settings, IDictionary<string, object> stored,
        IEnumerable<KeyValuePair<string, string>> confirmed)
    {
        settings[SignOutMarker] = true;
        stored.Clear();
        foreach (var field in confirmed)
        {
            if (string.IsNullOrWhiteSpace(field.Key) || string.IsNullOrEmpty(field.Value)) continue;
            stored[field.Key] = field.Value;
        }
        if (stored.Count == 0) return false;
        settings.Remove(SignOutMarker);
        return true;
    }

    internal static bool Read(IDictionary<string, object> settings, IDictionary<string, object> stored,
        IDictionary<string, string> destination)
    {
        if (!CanRestore(settings) || stored == null || stored.Count == 0) return false;
        var rows = stored.ToArray();
        if (rows.Any(x => string.IsNullOrWhiteSpace(x.Key) || x.Value is not string value || value.Length == 0))
            return false;
        foreach (var field in rows) destination[field.Key] = (string)field.Value;
        return true;
    }

    internal static bool IsCallback(Uri address)
        => address?.IsAbsoluteUri == true && address.Scheme == Uri.UriSchemeHttps && address.IsDefaultPort &&
           address.UserInfo.Length == 0 && address.Host.Equals("music.163.com", StringComparison.OrdinalIgnoreCase) &&
           (address.AbsolutePath == "/back/sns" || address.AbsolutePath.StartsWith("/back/sns/", StringComparison.Ordinal));
}
