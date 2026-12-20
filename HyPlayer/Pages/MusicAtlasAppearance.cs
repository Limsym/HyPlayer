using System;
using Windows.Data.Json;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Microsoft.Web.WebView2.Core;

namespace HyPlayer.Pages;

// Appearance only. This bridge never reads account, playlist or classification state.
internal sealed class MusicAtlasAppearance : IDisposable
{
    private readonly FrameworkElement _owner;
    private readonly Func<CoreWebView2> _core;
    private readonly UISettings _settings = new();
    private bool _disposed;

    public MusicAtlasAppearance(FrameworkElement owner, Func<CoreWebView2> core)
    {
        _owner = owner;
        _core = core;
        _owner.ActualThemeChanged += ThemeChanged;
        _settings.ColorValuesChanged += ColorsChanged;
    }

    public void Send()
    {
        if (_disposed || _core() == null) return;
        var dark = _owner.ActualTheme == ElementTheme.Dark;
        var accent = _settings.GetColorValue(dark ? UIColorType.AccentLight2 : UIColorType.AccentDark1);
        _core().PostWebMessageAsJson(new JsonObject
        {
            ["type"] = JsonValue.CreateStringValue("appearance"),
            ["theme"] = JsonValue.CreateStringValue(dark ? "dark" : "light"),
            ["accent"] = JsonValue.CreateStringValue($"#{accent.R:x2}{accent.G:x2}{accent.B:x2}"),
            ["accentInk"] = JsonValue.CreateStringValue(dark ? "#202020" : "#ffffff")
        }.Stringify());
    }

    private void ThemeChanged(FrameworkElement sender, object args) => Send();
    private async void ColorsChanged(UISettings sender, object args)
    {
        // Windows raises this event off the UI thread. A queued update may outlive the page.
        await _owner.Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => { if (!_disposed) Send(); });
    }

    public void Dispose()
    {
        _disposed = true;
        _owner.ActualThemeChanged -= ThemeChanged;
        _settings.ColorValuesChanged -= ColorsChanged;
    }
}
