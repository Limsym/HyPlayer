using HyPlayer.Classes;
using HyPlayer.HyPlayControl;
using HyPlayer.NeteaseApi.ApiContracts;
using HyPlayer.NeteaseApi.ApiContracts.Recommend;
using HyPlayer.NeteaseApi.Bases;
using HyPlayer.NeteaseApi.Models;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace HyPlayer.Pages;

public sealed partial class Search : Page, IDisposable
{
    public static readonly DependencyProperty HasNextPageProperty = DependencyProperty.Register(
        nameof(HasNextPage), typeof(bool), typeof(Search), new PropertyMetadata(false));
    public static readonly DependencyProperty HasPreviousPageProperty = DependencyProperty.Register(
        nameof(HasPreviousPage), typeof(bool), typeof(Search), new PropertyMetadata(false));

    public bool HasNextPage
    {
        get => (bool)GetValue(HasNextPageProperty);
        set => SetValue(HasNextPageProperty, value);
    }

    public bool HasPreviousPage
    {
        get => (bool)GetValue(HasPreviousPageProperty);
        set => SetValue(HasPreviousPageProperty, value);
    }

    private readonly PlaybackRows<NCSong> _songs = new();
    private ObservableCollection<NCSong> SongResults => _songs;
    private readonly SearchCursor _cursor = new();
    private readonly SearchHints _hints = new();
    private bool _disposed;
    private int _retryPage;

    public Search()
    {
        InitializeComponent();
        NavigationViewSelector.SelectedItem = NavigationViewSelector.MenuItems[0];
        ReloadHistory();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is string query) Submit(query);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        Dispose();
        base.OnNavigatedFrom(e);
    }

    private void ReloadHistory()
    {
        HistoryComboBox.SelectedIndex = -1;
        try { HistoryComboBox.ItemsSource = HistoryManagement.GetSearchHistory(); }
        catch (Exception) { HistoryComboBox.ItemsSource = null; }
    }

    internal void OnAccountChanged()
    {
        if (_disposed) return;
        Reset("", _cursor.Kind);
        SearchKeywordBox.Text = "";
        ReloadHistory();
    }

    private void Reset(string term, string kind)
    {
        _hints.Clear();
        SearchKeywordBox.ItemsSource = null;
        _cursor.Reset(term, kind);
        _songs.Clear();
        SearchResultContainer.ListItems.Clear();
        SongsSearchResultContainer.Visibility = kind == "1" ? Visibility.Visible : Visibility.Collapsed;
        SearchResultContainer.Visibility = kind == "1" ? Visibility.Collapsed : Visibility.Visible;
        SearchNotice.Visibility = Visibility.Collapsed;
        ShowPaging(false);
    }

    private void Submit(string term)
    {
        if (_disposed) return;
        Reset(term, _cursor.Kind);
        SearchKeywordBox.Text = _cursor.Keyword;
        if (_cursor.Keyword.Length == 0) return;
        if (Convert.ToBase64String(_cursor.Keyword.ToByteArrayUtf8()) == "6Ieq5p2A")
        {
            _ = Launcher.LaunchUriAsync(new Uri(@"http://music.163.com/m/topic/18926801"));
            _cursor.Reset("", _cursor.Kind);
            return;
        }
        HistoryManagement.AddSearchHistory(_cursor.Keyword);
        ReloadHistory();
        _ = LoadAsync(0);
    }

    private void ShowPaging(bool loading)
    {
        SearchProgress.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        SearchProgress.IsIndeterminate = loading;
        HasNextPage = !loading && _cursor.More;
        HasPreviousPage = !loading && _cursor.Page > 0;
    }

    private async Task LoadAsync(int page)
    {
        if (_disposed || _cursor.Keyword.Length == 0) return;
        var query = _cursor.Begin(page, Common.AccountVersion);
        ShowPaging(true);
        SearchNotice.Visibility = Visibility.Collapsed;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(query.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            var batch = await FetchAsync(query, timeout.Token);
            if (!_cursor.Current(query, Common.AccountVersion)) return;
            timeout.Token.ThrowIfCancellationRequested();
            var count = batch.Songs.Count + batch.Other.Count;
            if (_cursor.Complete(query, Common.AccountVersion, batch.Total, count))
            {
                _songs.Replace(batch.Songs);
                SearchResultContainer.ListItems = new ObservableCollection<SimpleListItem>(batch.Other);
                if (count == 0)
                {
                    NoticeText.Text = "没有搜索到相关内容";
                    SearchNotice.Visibility = Visibility.Visible;
                    RetrySearch.Visibility = Visibility.Collapsed;
                }
                else if (query.Kind == "1") SongsSearchResultContainer.ScrollToStart();
                else SearchResultContainer.ScrollToStart();
            }
            else if (count == 0) Common.AddToTeachingTipLists("没有更多结果，已保留当前页。");
            ShowPaging(false);
        }
        catch (Exception)
        {
            if (!_cursor.Current(query, Common.AccountVersion)) return;
            _cursor.Cancel();
            _retryPage = page;
            ShowPaging(false);
            if (_songs.Count == 0 && SearchResultContainer.ListItems.Count == 0)
            {
                NoticeText.Text = "搜索失败，请检查网络后重试";
                SearchNotice.Visibility = RetrySearch.Visibility = Visibility.Visible;
            }
            else Common.AddToTeachingTipLists("翻页未成功，已保留当前页，请重试。");
        }
    }

    private sealed class Batch
    {
        internal int Total;
        internal readonly List<NCSong> Songs = new();
        internal readonly List<SimpleListItem> Other = new();
    }

    private static async Task<T> RequestAsync<T>(SearchCursor.Query query, NeteaseResourceType type,
        CancellationToken token) where T : CodedResponseBase, new()
    {
        var response = await Common.NeteaseAPI.RequestAsync<T, SearchRequest, SearchResponse, ErrorResultBase, SearchActualRequest>(
            NeteaseApis.SearchApi, new SearchRequest
            {
                Keyword = query.Keyword, Type = type, Offset = query.Offset, Limit = SearchCursor.Limit
            }, token);
        token.ThrowIfCancellationRequested();
        if (response.IsError || response.Value?.Code != 200) throw new InvalidOperationException();
        return response.Value;
    }

    private static async Task<Batch> FetchAsync(SearchCursor.Query query, CancellationToken token)
    {
        var batch = new Batch();
        var i = query.Offset;
        switch (query.Kind)
        {
            case "1":
            {
                var result = (await RequestAsync<SearchSongResponse>(query, NeteaseResourceType.Song, token)).Result;
                batch.Total = result?.Count ?? 0;
                foreach (var songJs in result?.Items ?? [])
                {
                    if (songJs == null) continue;
                    if (!MusicAtlasId.IsValid(songJs.Id)) continue;
                    var song = songJs.MapNcSong();
                    song.Order = i++;
                    batch.Songs.Add(song);
                }
                break;
            }
            case "10":
            {
                var result = (await RequestAsync<SearchAlbumResponse>(query, NeteaseResourceType.Album, token)).Result;
                batch.Total = result?.Count ?? 0;
                foreach (var albumJs in result?.Items ?? [])
                {
                    if (albumJs == null) continue;
                    if (string.IsNullOrWhiteSpace(albumJs.Id)) continue;
                    batch.Other.Add(new SimpleListItem
                    {
                        Title = albumJs.Name,
                        LineOne = string.Join(" / ", albumJs.Artists?.Select(t => t?.Name) ?? []),
                        LineTwo = string.Join(" / ", albumJs.Alias ?? []),
                        LineThree = $"歌曲数 {albumJs.Size}",
                        ResourceId = "al" + albumJs.Id,
                        CoverLink = albumJs.PictureUrl,
                        Order = i++,
                        CanPlay = true
                    });
                }
                break;
            }
            case "100":
            {
                var result = (await RequestAsync<SearchArtistResponse>(query, NeteaseResourceType.Artist, token)).Result;
                batch.Total = result?.Count ?? 0;
                foreach (var singerjson in result?.Items ?? [])
                {
                    if (singerjson == null) continue;
                    if (string.IsNullOrWhiteSpace(singerjson.Id)) continue;
                    batch.Other.Add(new SimpleListItem
                    {
                        Title = singerjson.Name,
                        LineOne = singerjson.Translation,
                        LineTwo = string.Join("/", singerjson.Alias ?? []),
                        LineThree = $"专辑数 {singerjson.AlbumSize} | MV 数 {singerjson.MvSize}",
                        ResourceId = "ar" + singerjson.Id,
                        CoverLink = singerjson.Img1v1Url,
                        Order = i++,
                        CanPlay = true
                    });
                }
                break;
            }
            case "1000":
            {
                var result = (await RequestAsync<SearchPlaylistResponse>(query, NeteaseResourceType.Playlist, token)).Result;
                batch.Total = result?.Count ?? 0;
                foreach (var playlistJs in result?.Items ?? [])
                {
                    if (playlistJs == null) continue;
                    if (string.IsNullOrWhiteSpace(playlistJs.Id)) continue;
                    batch.Other.Add(new SimpleListItem
                    {
                        Title = playlistJs.Name,
                        LineOne = playlistJs.Creator?.Nickname,
                        LineTwo = playlistJs.Description,
                        LineThree = $"歌曲数 {playlistJs.TrackCount}",
                        ResourceId = "pl" + playlistJs.Id,
                        CoverLink = playlistJs.CoverUrl,
                        Order = i++,
                        CanPlay = true
                    });
                }
                break;
            }
            case "1002":
            {
                var result = (await RequestAsync<SearchUserResponse>(query, NeteaseResourceType.User, token)).Result;
                batch.Total = result?.Count ?? 0;
                foreach (var userJs in result?.Items ?? [])
                {
                    if (userJs == null) continue;
                    if (string.IsNullOrWhiteSpace(userJs.UserId)) continue;
                    batch.Other.Add(new SimpleListItem
                    {
                        Title = userJs.Nickname,
                        LineOne = userJs.Signature,
                        ResourceId = "us" + userJs.UserId,
                        CoverLink = userJs.AvatarUrl,
                        Order = i++
                    });
                }
                break;
            }
            case "1009":
            {
                var result = (await RequestAsync<SearchRadioResponse>(query, NeteaseResourceType.RadioChannel, token)).Result;
                batch.Total = result?.Count ?? 0;
                foreach (var radioJs in result?.Items ?? [])
                {
                    if (radioJs == null) continue;
                    if (string.IsNullOrWhiteSpace(radioJs.Id)) continue;
                    batch.Other.Add(new SimpleListItem
                    {
                        Title = radioJs.Name,
                        LineOne = radioJs.DjData?.Nickname,
                        LineTwo = radioJs.Description,
                        LineThree = $"节目数 {radioJs.ProgramCount}",
                        ResourceId = "rd" + radioJs.Id,
                        CoverLink = radioJs.CoverUrl,
                        Order = i++,
                        CanPlay = true
                    });
                }
                break;
            }
            case "1004":
            {
                var result = (await RequestAsync<SearchMVResponse>(query, NeteaseResourceType.MV, token)).Result;
                batch.Total = result?.Count ?? 0;
                foreach (var item in result?.Items ?? [])
                {
                    if (item == null) continue;
                    if (string.IsNullOrWhiteSpace(item.Id)) continue;
                    batch.Other.Add(new SimpleListItem
                    {
                        Title = item.Name,
                        LineOne = item.ArtistName,
                        LineTwo = item.Description,
                        LineThree = string.Join(" / ", item.TransNames ?? []),
                        ResourceId = "ml" + item.Id,
                        CoverLink = item.Cover,
                        Order = i++
                    });
                }
                break;
            }
            case "1014":
            {
                var result = (await RequestAsync<SearchVideoResponse>(query, NeteaseResourceType.Video, token)).Result;
                batch.Total = result?.Count ?? 0;
                foreach (var item in result?.Items ?? [])
                {
                    if (item == null) continue;
                    if (string.IsNullOrWhiteSpace(item.Id)) continue;
                    batch.Other.Add(new SimpleListItem
                    {
                        Title = item.Title,
                        LineOne = string.Join(" / ", item.Artists?.Select(t => t?.UserName) ?? []),
                        LineTwo = null,
                        LineThree = null,
                        ResourceId = "ml" + item.Id,
                        CoverLink = item.CoverUrl,
                        Order = i++
                    });
                }
                break;
            }
            case "1006":
            {
                var result = (await RequestAsync<SearchLyricResponse>(query, NeteaseResourceType.Lyric, token)).Result;
                batch.Total = result?.Count ?? 0;
                foreach (var songJs in result?.Items ?? [])
                {
                    if (songJs == null) continue;
                    if (string.IsNullOrWhiteSpace(songJs.Id)) continue;
                    batch.Other.Add(new SimpleListItem
                    {
                        Title = songJs.Name,
                        LineOne = string.Join(" / ", songJs.Artists?.Select(t => t?.Name) ?? []),
                        LineTwo = songJs.Lyrics?.FirstOrDefault(t => t?.Contains("</b>") == true),
                        LineThree = string.Join("   ", songJs.Lyrics ?? []),
                        ResourceId = "ns" + songJs.Id,
                        CoverLink = songJs.Album?.PictureUrl,
                        Order = i++
                    });
                }
                break;
            }
            default: throw new InvalidOperationException();
        }
        return batch;
    }

    private void PrevPage_OnClick(object sender, RoutedEventArgs e)
    {
        if (HasPreviousPage) _ = LoadAsync(_cursor.Page - 1);
    }

    private void NextPage_OnClick(object sender, RoutedEventArgs e)
    {
        if (HasNextPage) _ = LoadAsync(_cursor.Page + 1);
    }

    private void RetrySearch_Click(object sender, RoutedEventArgs e) => _ = LoadAsync(_retryPage);

    private void NavigationView_OnSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (_disposed || args.SelectedItem is not NavigationViewItem item ||
            item.Tag is not string kind || kind == _cursor.Kind) return;
        Reset(_cursor.Keyword, kind);
        _ = LoadAsync(0);
    }

    private void SearchKeywordBox_LostFocus(object sender, RoutedEventArgs e)
    {
        _hints.Clear();
        ((AutoSuggestBox)sender).ItemsSource = null;
    }

    private void SearchKeywordBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args) =>
        Submit(args.ChosenSuggestion as string ?? args.QueryText);

    private void HistoryComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (HistoryComboBox.SelectedItem is string term) Submit(term);
    }

    private void SearchKeywordBox_OnSuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        _hints.Clear();
        if (args.SelectedItem is string selected) sender.Text = selected;
    }

    private async void SearchKeywordBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (!_disposed) await UpdateHintsAsync(sender, args, _hints);
    }

    internal static async Task UpdateHintsAsync(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args, SearchHints hints)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        var text = sender.Text;
        var session = Common.AccountVersion;
        sender.ItemsSource = null;
        var rows = await hints.ReadAsync(text, async (term, token) =>
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            if (session != Common.AccountVersion) return null;
            var json = await Common.NeteaseAPI.RequestAsync(NeteaseApis.SearchSuggestionApi,
                new SearchSuggestionRequest { Keyword = term }, timeout.Token);
            if (json.IsError || timeout.IsCancellationRequested) return null;
            return json.Value?.Result?.AllMatch?.Select(t => t?.Keyword);
        });
        if (rows?.Length > 0 && session == Common.AccountVersion && sender.Text == text)
            sender.ItemsSource = rows;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cursor.Cancel();
        _hints.Clear();
        SongsSearchResultContainer.Dispose();
        _songs.Clear();
        SearchResultContainer.ListItems.Clear();
    }
}
