using System;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;

namespace HyPlayer.Classes
{
    public class UserDisplay
    {
        private NCUser user;
        public UserDisplay(NCUser user)
        {
            this.user = user ?? new NCUser();
        }
        public string UserName => user.name;
        public string Signature => user.signature;
        private Uri avatarUri => !Common.Setting.noImage && Uri.TryCreate(user.avatar, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            ? uri : new Uri("ms-appx:///Assets/icon.png");
        public ImageSource AvatarSource => new BitmapImage(avatarUri);
    }
}
