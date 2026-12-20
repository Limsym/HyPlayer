using System;
using Microsoft.Web.WebView2.Core;

namespace HyPlayer.Pages;

internal static class MusicAtlasBrowser
{
    private const string Host = "music-atlas.hyplayer.local";
    public const string Url = "https://" + Host + "/index.html";

    public static void Configure(CoreWebView2 core, string assets, Action navigating)
    {
        core.SetVirtualHostNameToFolderMapping(Host, assets, CoreWebView2HostResourceAccessKind.Deny);
        core.NavigationStarting += (_, args) =>
        {
            if (args.Uri != Url) args.Cancel = true;
            else navigating();
        };
        core.NewWindowRequested += (_, args) => args.Handled = true;

        // NavigationStarting cancellation may still raise WebResourceRequested. Only the
        // bundled page is needed. Replies to everything else must never leave the device.
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, args) =>
        {
            if (args.Request.Uri != Url)
                args.Response = core.Environment.CreateWebResourceResponse(null, 403, "Blocked", "");
        };
    }

    public static bool IsCanceled(CoreWebView2NavigationCompletedEventArgs args) =>
        !args.IsSuccess && args.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled;
}
