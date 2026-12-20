using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace HyPlayer.Pages;

public sealed partial class Welcome : Page
{
    public Welcome() => InitializeComponent();

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (!Common.Logined) return;
        LoginBtn.Content = "我的歌单";
        Tip.Text = "可以在“我的歌单”中选择自己创建或收藏的歌单。";
    }

    private void Shortcuts_SizeChanged(object sender, SizeChangedEventArgs e) =>
        Shortcuts.Orientation = e.NewSize.Width < 270 ? Orientation.Vertical : Orientation.Horizontal;

    private void Local_Click(object sender, RoutedEventArgs e) =>
        Common.NavigatePage(typeof(LocalMusicPage), "library");

    private void Search_Click(object sender, RoutedEventArgs e) => Common.NavigatePage(typeof(Search));

    private void LoginBtn_Click(object sender, RoutedEventArgs e)
    {
        if (Common.Logined) Common.NavigatePage(typeof(Me));
        else if (Common.PageBase != null) Common.PageBase.OpenLogin();
    }
}
