using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using BiliVision.Core;
using BiliVision.Core.Models;
using BiliVision.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace BiliVision.Models;

public sealed class CommentDisplayItem : INotifyPropertyChanged
{
    public UiScaleService Scale => UiScaleService.Current;
    public CommentItem Source { get; }
    public long Rpid => Source.Rpid;
    public string AuthorName => Source.AuthorName;
    public string LevelText => Source.Level > 0 ? $"LV{Source.Level}" : string.Empty;
    public Visibility LevelVisibility => Source.Level > 0 ? Visibility.Visible : Visibility.Collapsed;
    public string Message => Source.Message;
    public string LikeText => Source.LikeCount > 0 ? FormatUtils.FormatCount(Source.LikeCount) : "赞";
    public string MetaText => string.IsNullOrWhiteSpace(Source.Location)
        ? Source.TimeDesc
        : $"{Source.TimeDesc} · {Source.Location}";
    public Visibility PinnedVisibility => Source.IsPinned ? Visibility.Visible : Visibility.Collapsed;
    public Visibility UpLikedVisibility => Source.UpLiked ? Visibility.Visible : Visibility.Collapsed;
    public ImageSource? AvatarImage { get; }

    public ObservableCollection<SubCommentDisplayItem> SubReplies { get; } = [];
    public Visibility SubRepliesVisibility => SubReplies.Count > 0 || Source.SubReplyCount > 0
        ? Visibility.Visible
        : Visibility.Collapsed;

    private bool _expanded;
    private bool _loadingSubs;
    private int _loadedSubPage;
    private bool _hasMoreSubs;

    public bool IsExpanded => _expanded;
    public bool IsLoadingSubs => _loadingSubs;
    public bool HasMoreSubs => _hasMoreSubs;
    public int LoadedSubPage => _loadedSubPage;

    public Visibility ExpandButtonVisibility =>
        Source.SubReplyCount > SubReplies.Count || _hasMoreSubs
            ? Visibility.Visible
            : Visibility.Collapsed;

    public string ExpandButtonText
    {
        get
        {
            if (_loadingSubs) return "加载回复中...";
            if (!_expanded) return $"展开全部 {Source.SubReplyCount} 条回复";
            return $"加载更多回复 ({SubReplies.Count}/{Source.SubReplyCount})";
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public CommentDisplayItem(CommentItem source)
    {
        Source = source;
        if (!string.IsNullOrWhiteSpace(source.AvatarUrl) &&
            Uri.TryCreate(source.AvatarUrl, UriKind.Absolute, out var uri))
        {
            AvatarImage = new BitmapImage(uri) { DecodePixelWidth = 64 };
        }

        foreach (var sub in source.SubReplies)
            SubReplies.Add(new SubCommentDisplayItem(sub));

        _hasMoreSubs = source.SubReplyCount > SubReplies.Count;
    }

    public void SetLoadingSubs(bool loading)
    {
        _loadingSubs = loading;
        OnPropertyChanged(nameof(ExpandButtonText));
    }

    public void ApplyLoadedSubReplies(IReadOnlyList<CommentItem> items, int page, bool hasMore)
    {
        if (page == 1) SubReplies.Clear();
        var existing = new HashSet<long>(SubReplies.Select(s => s.Rpid));
        foreach (var item in items)
        {
            if (existing.Add(item.Rpid))
                SubReplies.Add(new SubCommentDisplayItem(item));
        }
        _expanded = true;
        _loadedSubPage = page;
        _hasMoreSubs = hasMore;
        _loadingSubs = false;
        OnPropertyChanged(nameof(SubRepliesVisibility));
        OnPropertyChanged(nameof(ExpandButtonVisibility));
        OnPropertyChanged(nameof(ExpandButtonText));
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class SubCommentDisplayItem
{
    public UiScaleService Scale => UiScaleService.Current;
    public long Rpid { get; }
    public string HeaderText { get; }
    public string Message { get; }
    public string MetaText { get; }

    public SubCommentDisplayItem(CommentItem src)
    {
        Rpid = src.Rpid;
        string like = src.LikeCount > 0 ? $" · 👍 {FormatUtils.FormatCount(src.LikeCount)}" : string.Empty;
        HeaderText = src.AuthorName;
        Message = src.Message;
        MetaText = $"{src.TimeDesc}{like}";
    }
}
