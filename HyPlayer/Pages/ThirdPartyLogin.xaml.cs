#region

using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;
#endregion

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace HyPlayer.Pages;

/// <summary>
///     可用于自身或导航至 Frame 内部的空白页。
/// </summary>
public sealed partial class ThirdPartyLogin : Page, IDisposable
{
    private string LoginType = "5";

    public bool Navigated;
    private bool disposedValue;
    private bool _confirming;

    public ThirdPartyLogin()
    {
        InitializeComponent();
    }


    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        Dispose();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        switch (e.Parameter as string)
        {
            case "QQ":
                LoginType = "5";
                break;
            case "WX":
                LoginType = "10";
                break;
            case "WB":
                LoginType = "2";
                break;
        }

        Navigated = false;
    }
    private void ThirdPartyLoginWebview_Loaded(object sender, RoutedEventArgs e)
    {
        // 10 - 微信    5 - QQ     2 - 微博
        if (!disposedValue && !Navigated)
        {
            ThirdPartyLoginWebview.Source = new Uri("https://music.163.com/api/sns/authorize?snsType=" + LoginType + "&clientType=mobile&callbackType=Login");
            Navigated = true;
            LoadingRingContainer.Visibility = Visibility.Collapsed;
        }
    }

    private async void ThirdPartyLoginWebview_NavigationCompleted(WebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        if (_confirming || disposedValue || !args.IsSuccess || !AccountSession.IsCallback(sender.Source)) return;
        var page = Common.PageBase;
        var session = Common.AccountVersion;
        bool Current() => !disposedValue && page == Common.PageBase && Common.BaseFrame?.Content == this &&
                          session == Common.AccountVersion && AccountSession.IsCallback(sender.Source);
        if (page == null || !Current()) return;
        _confirming = true;
        LoadingRingContainer.Visibility = Visibility.Visible;
        try
        {
            var cookies = await sender.CoreWebView2.CookieManager.GetCookiesAsync("https://music.163.com");
            if (!Current()) return;
            var candidate = Common.CreateSessionApi();
            foreach (var cookie in cookies) candidate.Option.Cookies[cookie.Name] = cookie.Value;
            if (!await page.ConfirmExternalAsync(candidate, Current) && Current())
                Common.AddToTeachingTipLists("未能确认账号，请返回后重试。");
        }
        catch (Exception)
        {
            if (Current()) Common.AddToTeachingTipLists("未能完成授权，请返回后重试。");
        }
        finally
        {
            _confirming = false;
            if (!disposedValue) LoadingRingContainer.Visibility = Visibility.Collapsed;
        }
    }

    private void Dispose(bool disposing)
    {
        if (!disposedValue)
        {
            disposedValue = true;
            if (disposing)
            {
                ThirdPartyLoginWebview.Close();
            }
            ThirdPartyLoginWebview = null;
        }
    }

    ~ThirdPartyLogin()
    {

        Dispose(disposing: false);
    }

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }
}