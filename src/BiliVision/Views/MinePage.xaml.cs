using System.Collections.ObjectModel;
using BiliVision.Core;
using BiliVision.Core.Models;
using BiliVision.Models;
using BiliVision.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using QRCoder;
using Windows.Storage.Streams;

namespace BiliVision.Views;

public sealed partial class MinePage : Page, IRefreshablePage, IVideoCardHostPage
{
    private readonly ObservableCollection<VideoCardDisplay> _items = [];
    private readonly ObservableCollection<FavFolderItem> _folders = [];
    private string _activeTag = "history";
    private bool _loading;
    private long _historyMax;
    private long _historyViewAt;
    private bool _historyHasMore;
    private int _favPage = 1;
    private bool _favHasMore;
    private long _activeFavId;
    private ScrollViewer? _sv;
    private double _savedScrollOffset;
    private string? _lastFocusedBvid;

    public MinePage()
    {
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Required;
        BiliVision.Controls.AdaptiveCardGrid.Attach(ContentGrid);
        ContentGrid.ItemsSource = _items;
        FavFolderCombo.ItemsSource = _folders;
        ContentGrid.Loaded += (_, _) =>
        {
            if (_sv is not null) return;
            _sv = HomePage.FindScrollViewer(ContentGrid);
            if (_sv is not null)
            {
                _sv.ViewChanged += (_, _) =>
                {
                    if (!_loading && _sv.VerticalOffset >= _sv.ScrollableHeight - 300)
                    {
                        if (_activeTag == "history" && _historyHasMore)
                            _ = LoadActiveTabAsync(reset: false);
                        else if (_activeTag == "fav" && _favHasMore && _activeFavId > 0)
                            _ = LoadFavMediaAsync(_activeFavId, reset: false);
                    }
                };
            }
        };
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        AppServices.UserChanged += OnUserChanged;
        UpdateProfileHeader(AppServices.CurrentUser);
        if (e.NavigationMode == NavigationMode.Back && _items.Count > 0)
        {
            VideoGridFocusHelper.RestoreFocus(this, ContentGrid, _sv, _items, _savedScrollOffset, _lastFocusedBvid);
            return;
        }
        _ = LoadActiveTabAsync(reset: true);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        AppServices.UserChanged -= OnUserChanged;
        if (_sv is not null)
            _savedScrollOffset = _sv.VerticalOffset;
    }

    public void RecordFocusedCard(VideoCardDisplay card) => _lastFocusedBvid = card.Source.Bvid;
    public void RefreshFromGamepad() => _ = LoadActiveTabAsync(reset: true);

    private void OnUserChanged(UserNavInfo user)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            UpdateProfileHeader(user);
            _ = LoadActiveTabAsync(reset: true);
        });
    }

    private void UpdateProfileHeader(UserNavInfo user)
    {
        if (user.IsLogin || AppServices.Api.IsLoggedIn)
        {
            string uname = user.IsLogin ? user.Uname : $"UID {AppServices.Api.CurrentMid}";
            long mid = user.IsLogin ? user.Mid : (AppServices.Api.CurrentMid ?? 0);
            ProfileName.Text = uname;
            ProfileSub.Text = user.IsLogin ? $"UID: {mid} · LV{user.Level}" : $"UID: {mid}";
            ProfileAvatar.DisplayName = uname;
            if (Uri.TryCreate(user.FaceUrl, UriKind.Absolute, out var faceUri))
                ProfileAvatar.ProfilePicture = new BitmapImage(faceUri) { DecodePixelWidth = 128 };
            if (user.VipStatus > 0 && !string.IsNullOrWhiteSpace(user.VipLabel))
            {
                VipLabelText.Text = user.VipLabel;
                VipBadge.Visibility = Visibility.Visible;
            }
            else
            {
                VipBadge.Visibility = Visibility.Collapsed;
            }
            LoginBtn.Visibility = Visibility.Collapsed;
            LogoutBtn.Visibility = Visibility.Visible;
        }
        else
        {
            ProfileName.Text = "未登录";
            ProfileSub.Text = "扫码登录后可解锁 4K / HDR 真彩 / 杜比视界 / 杜比全景声片源";
            ProfileAvatar.DisplayName = "B";
            ProfileAvatar.ProfilePicture = null;
            VipBadge.Visibility = Visibility.Collapsed;
            LoginBtn.Visibility = Visibility.Visible;
            LogoutBtn.Visibility = Visibility.Collapsed;
        }
    }

    private void TabSelector_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (sender.SelectedItem?.Tag is string tag)
        {
            _activeTag = tag;
            if (FavFolderCombo is not null)
                FavFolderCombo.Visibility = tag == "fav" ? Visibility.Visible : Visibility.Collapsed;
            _ = LoadActiveTabAsync(reset: true);
        }
    }

    private void RefreshBtn_Click(object sender, RoutedEventArgs e) => _ = LoadActiveTabAsync(reset: true);

    private async Task LoadActiveTabAsync(bool reset)
    {
        if (!AppServices.Api.IsLoggedIn)
        {
            _items.Clear();
            EmptyStateText.Text = "请先点击右上角「哔哩哔哩扫码登录」";
            EmptyStateText.Visibility = Visibility.Visible;
            return;
        }

        if (_loading) return;
        _loading = true;
        ErrorBar.IsOpen = false;
        EmptyStateText.Visibility = Visibility.Collapsed;
        LoadingRing.IsActive = true;
        LoadingRing.Visibility = Visibility.Visible;

        try
        {
            long mid = AppServices.Api.CurrentMid ?? AppServices.CurrentUser.Mid;

            switch (_activeTag)
            {
                case "history":
                {
                    if (reset)
                    {
                        _historyMax = 0;
                        _historyViewAt = 0;
                        _historyHasMore = false;
                        _items.Clear();
                    }
                    var (list, nextMax, nextViewAt) = await AppServices.Api.GetHistoryAsync(_historyMax, _historyViewAt);
                    foreach (var h in list)
                    {
                        string progressBadge = h.EpId.HasValue
                            ? "番剧"
                            : (h.ProgressSec > 0 ? $"看到 {FormatUtils.FormatDuration(h.ProgressSec)}" : string.Empty);
                        _items.Add(new VideoCardDisplay(new VideoCardItem
                        {
                            Bvid = h.Bvid,
                            Aid = h.Aid,
                            Cid = h.Cid,
                            Title = h.Title,
                            CoverUrl = h.CoverUrl,
                            AuthorName = h.AuthorName,
                            AuthorMid = h.AuthorMid,
                            DurationSec = h.DurationSec,
                            BadgeText = string.IsNullOrEmpty(progressBadge) ? null : progressBadge,
                            IsBangumi = h.EpId.HasValue,
                            EpId = h.EpId
                        }));
                    }
                    _historyMax = nextMax;
                    _historyViewAt = nextViewAt;
                    _historyHasMore = list.Count > 0 && nextMax > 0;
                    AppLog.Info("MinePage", $"Loaded history items={list.Count} total={_items.Count} hasMore={_historyHasMore}");
                    break;
                }
                case "toview":
                {
                    _items.Clear();
                    var list = await AppServices.Api.GetToViewAsync();
                    foreach (var v in list) _items.Add(new VideoCardDisplay(v));
                    AppLog.Info("MinePage", $"Loaded toview items={list.Count}");
                    break;
                }
                case "fav":
                {
                    if (mid <= 0) break;
                    var folders = await AppServices.Api.GetFavFoldersAsync(mid);
                    _folders.Clear();
                    foreach (var f in folders) _folders.Add(f);
                    if (_folders.Count > 0)
                    {
                        FavFolderCombo.SelectedIndex = 0;
                    }
                    else
                    {
                        _items.Clear();
                    }
                    AppLog.Info("MinePage", $"Loaded fav folders={folders.Count}");
                    break;
                }
                case "bangumi":
                {
                    _items.Clear();
                    if (mid > 0)
                    {
                        var list = await AppServices.Api.GetBangumiFollowAsync(mid);
                        foreach (var b in list)
                        {
                            _items.Add(new VideoCardDisplay(new VideoCardItem
                            {
                                Title = b.Title,
                                CoverUrl = b.CoverUrl,
                                AuthorName = string.IsNullOrWhiteSpace(b.ProgressDisplay) ? b.NewEpDisplay : b.ProgressDisplay,
                                BadgeText = b.NewEpDisplay,
                                IsBangumi = true,
                                EpId = b.EpId,
                                SeasonId = b.SeasonId
                            }));
                        }
                        AppLog.Info("MinePage", $"Loaded bangumi items={list.Count}");
                    }
                    break;
                }
            }

            if (_items.Count == 0 && _activeTag != "fav")
            {
                EmptyStateText.Text = "暂无记录";
                EmptyStateText.Visibility = Visibility.Visible;
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("MinePage", $"LoadActiveTab({_activeTag}) failed", ex);
            ErrorBar.Message = ex.Message;
            ErrorBar.IsOpen = true;
        }
        finally
        {
            _loading = false;
            LoadingRing.IsActive = false;
            LoadingRing.Visibility = Visibility.Collapsed;
        }
    }

    private void FavFolderCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FavFolderCombo.SelectedItem is FavFolderItem folder)
        {
            _activeFavId = folder.Id;
            _ = LoadFavMediaAsync(folder.Id, reset: true);
        }
    }

    private async Task LoadFavMediaAsync(long folderId, bool reset)
    {
        if (_loading) return;
        _loading = true;
        ErrorBar.IsOpen = false;
        LoadingRing.IsActive = true;
        LoadingRing.Visibility = Visibility.Visible;
        try
        {
            if (reset) { _favPage = 1; _favHasMore = false; _items.Clear(); }
            var items = await AppServices.Api.GetFavFolderMediaAsync(folderId, _favPage);
            foreach (var v in items) _items.Add(new VideoCardDisplay(v));
            _favHasMore = items.Count >= 20;
            _favPage++;
        }
        catch (Exception ex)
        {
            AppLog.Error("MinePage", $"LoadFavMediaAsync({folderId}) failed", ex);
            ErrorBar.Message = ex.Message;
            ErrorBar.IsOpen = true;
        }
        finally
        {
            _loading = false;
            LoadingRing.IsActive = false;
            LoadingRing.Visibility = Visibility.Collapsed;
        }
    }

    private void ContentGrid_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not VideoCardDisplay card) return;
        _lastFocusedBvid = card.Source.Bvid;
        if (card.Source.IsBangumi && card.Source.EpId is > 0)
        {
            App.MainWin?.NavigateToPlayer(new PlayerNavigationArgs
            {
                Bvid = card.Source.Bvid,
                Aid = card.Source.Aid,
                Cid = card.Source.Cid,
                Title = card.Source.Title,
                IsBangumi = true,
                EpId = card.Source.EpId
            });
            return;
        }
        if (!string.IsNullOrWhiteSpace(card.Source.Bvid))
        {
            App.MainWin?.NavigateToPlayer(new PlayerNavigationArgs
            {
                Bvid = card.Source.Bvid,
                Aid = card.Source.Aid,
                Cid = card.Source.Cid,
                Title = card.Source.Title
            });
        }
    }

    private async void LoginBtn_Click(object sender, RoutedEventArgs e)
    {
        using var cts = new CancellationTokenSource();
        var qrImage = new Image { Width = 220, Height = 220, HorizontalAlignment = HorizontalAlignment.Center };
        var statusText = new TextBlock { Text = "正在获取登录二维码...", HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap };

        var panel = new StackPanel { Spacing = 14, HorizontalAlignment = HorizontalAlignment.Center };
        panel.Children.Add(new Border
        {
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.White),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(12),
            Child = qrImage
        });
        panel.Children.Add(statusText);

        var dialog = new ContentDialog
        {
            Title = "哔哩哔哩 App 扫码登录",
            Content = panel,
            CloseButtonText = "取消",
            XamlRoot = XamlRoot
        };

        _ = Task.Run(async () =>
        {
            try
            {
                var session = await AppServices.Api.GenerateQrCodeAsync(cts.Token);
                using var gen = new QRCodeGenerator();
                using var data = gen.CreateQrCode(session.Url, QRCodeGenerator.ECCLevel.Q);
                var qrCode = new PngByteQRCode(data);
                byte[] png = qrCode.GetGraphic(8);

                DispatcherQueue.TryEnqueue(async () =>
                {
                    using var stream = new InMemoryRandomAccessStream();
                    using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
                    {
                        writer.WriteBytes(png);
                        await writer.StoreAsync();
                    }
                    stream.Seek(0);
                    var bmp = new BitmapImage();
                    await bmp.SetSourceAsync(stream);
                    qrImage.Source = bmp;
                    statusText.Text = "请使用手机哔哩哔哩 App 扫描二维码";
                });

                while (!cts.Token.IsCancellationRequested)
                {
                    await Task.Delay(2000, cts.Token);
                    var poll = await AppServices.Api.PollQrCodeAsync(session.QrCodeKey, cts.Token);
                    if (poll.IsSuccess)
                    {
                        await AppServices.RefreshUserAsync();
                        DispatcherQueue.TryEnqueue(() =>
                        {
                            statusText.Text = "登录成功！";
                            dialog.Hide();
                            UpdateProfileHeader(AppServices.CurrentUser);
                            _ = LoadActiveTabAsync(reset: true);
                        });
                        break;
                    }
                    if (poll.IsExpired)
                    {
                        DispatcherQueue.TryEnqueue(() => statusText.Text = "二维码已过期，请关闭重试");
                        break;
                    }
                    if (poll.IsScanned)
                    {
                        DispatcherQueue.TryEnqueue(() => statusText.Text = "已扫码，请在手机上点击确认登录");
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                AppLog.Error("MinePage", "QR Login failed", ex);
                DispatcherQueue.TryEnqueue(() => statusText.Text = $"登录出错：{ex.Message}");
            }
        });

        await dialog.ShowAsync();
        cts.Cancel();
    }

    private async void LogoutBtn_Click(object sender, RoutedEventArgs e)
    {
        AppServices.Api.Logout();
        await AppServices.RefreshUserAsync();
        UpdateProfileHeader(AppServices.CurrentUser);
        _ = LoadActiveTabAsync(reset: true);
    }
}
