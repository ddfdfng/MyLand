using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Snowland.Modules;

public sealed class ClipboardItem : INotifyPropertyChanged
{
    public string Text { get; init; } = "";
    public string Preview { get; init; } = "";
    public string Kind { get; init; } = "Текст";

    /// <summary>Links are drawn in the accent colour; plain text needs no label at all.</summary>
    public bool IsUrl => Kind == "Посилання";

    // ---- pictures (a screenshot, "copy image"): kept as a compressed PNG, shown as a small preview
    public bool IsImage { get; init; }
    public byte[]? ImageBytes { get; init; }
    public string ImageHash { get; init; } = "";
    public BitmapSource? Thumbnail { get; init; }
    public int PixelWidth { get; init; }
    public int PixelHeight { get; init; }

    DateTime _copiedAt;
    public DateTime CopiedAt
    {
        get => _copiedAt;
        set
        {
            _copiedAt = value;
            Raise(nameof(CopiedAt));
            Raise(nameof(TimeText));
        }
    }

    bool _isPinned;
    public bool IsPinned
    {
        get => _isPinned;
        set
        {
            if (_isPinned == value)
                return;

            _isPinned = value;
            Raise(nameof(IsPinned));
        }
    }

    public string TimeText
    {
        get
        {
            var age = DateTime.Now - CopiedAt;
            if (age.TotalSeconds < 45) return "щойно";
            if (age.TotalMinutes < 60) return $"{(int)age.TotalMinutes} хв";
            if (CopiedAt.Date == DateTime.Today) return CopiedAt.ToString("HH:mm");
            return CopiedAt.ToString("dd.MM");
        }
    }

    public void RefreshTime() => Raise(nameof(TimeText));

    public event PropertyChangedEventHandler? PropertyChanged;

    void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class ClipboardModule : IIslandModule
{
    const int WmClipboardupdate = 0x031D;

    /// <summary>How many unpinned entries are kept. Pinned ones never count and are never dropped.</summary>
    const int MaxItems = 30;

    /// <summary>Pictures are heavy: at most this many unpinned ones, and at most this many bytes of PNG in total.</summary>
    const int MaxImages = 8;
    const long MaxImageBytes = 64L * 1024 * 1024;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    /// <summary>Changes every time anything is put on the clipboard: lets us skip what we have already seen.</summary>
    [DllImport("user32.dll")]
    static extern uint GetClipboardSequenceNumber();

    readonly ObservableCollection<ClipboardItem> _items = [];
    IntPtr _hookedHwnd = IntPtr.Zero;
    bool _filterAdded;
    DateTime _suppressUntilUtc = DateTime.MinValue;
    uint _handledSeq;
    string _filter = "";
    double _lastTimeRefresh;

    public string Name => "Clipboard";
    public bool IsEnabled { get; set; } = true;
    public ReadOnlyObservableCollection<ClipboardItem> Items { get; }

    /// <summary>The list the UI binds to: the same items, filtered by <see cref="Filter"/>.</summary>
    public ICollectionView View { get; }

    /// <summary>
    /// Raised (on the UI thread) when something was copied in another program: a new entry, or an old one copied
    /// again. Never raised for what the island itself puts on the clipboard, nor for what was there at start.
    /// </summary>
    public event Action<ClipboardItem>? Captured;

    /// <summary>Search text. Empty shows everything.</summary>
    public string Filter
    {
        get => _filter;
        set
        {
            string v = value?.Trim() ?? "";
            if (v == _filter)
                return;

            _filter = v;
            View.Refresh();
        }
    }

    public ClipboardModule()
    {
        Items = new ReadOnlyObservableCollection<ClipboardItem>(_items);
        View = CollectionViewSource.GetDefaultView(_items);
        View.Filter = o =>
            o is ClipboardItem it &&
            (_filter.Length == 0 ||
             (it.IsImage ? it.Preview : it.Text).Contains(_filter, StringComparison.CurrentCultureIgnoreCase));
    }

    public void AttachToWindow(Window window)
    {
        if (_hookedHwnd != IntPtr.Zero)
            return;

        if (window.IsLoaded)
        {
            HookHwnd(window);
        }
        else
        {
            window.Loaded += (_, _) => HookHwnd(window);
        }
    }

    void HookHwnd(Window window)
    {
        if (_hookedHwnd != IntPtr.Zero)
            return;

        var helper = new WindowInteropHelper(window);
        IntPtr handle = helper.EnsureHandle();
        if (handle == IntPtr.Zero)
            return;

        _hookedHwnd = handle;

        if (!_filterAdded)
        {
            ComponentDispatcher.ThreadFilterMessage += OnThreadFilterMessage;
            _filterAdded = true;
        }

        AddClipboardFormatListener(_hookedHwnd);

        // what was already there when we started goes into the history quietly
        CaptureCurrentClipboard(notify: false);
    }

    void OnThreadFilterMessage(ref MSG msg, ref bool handled)
    {
        if (msg.message == WmClipboardupdate && msg.hwnd == _hookedHwnd)
            OnClipboardUpdated();
    }

    void OnClipboardUpdated()
    {
        if (!IsEnabled)
            return;

        // the island's own copy (a click on a row) makes Windows report one or two updates: ignore them all
        if (DateTime.UtcNow < _suppressUntilUtc)
        {
            _handledSeq = GetClipboardSequenceNumber();
            return;
        }

        CaptureCurrentClipboard(notify: true);
    }

    /// <summary>
    /// Password managers (Bitwarden, KeePass, 1Password...) and Windows itself mark what must not be kept
    /// in a history with these clipboard formats. Such content is never recorded.
    /// </summary>
    static bool IsMarkedPrivate()
    {
        try
        {
            if (Clipboard.ContainsData("ExcludeClipboardContentFromMonitorProcessing"))
                return true;

            if (Clipboard.GetData("CanIncludeInClipboardHistory") is MemoryStream ms && ms.Length >= 4)
            {
                ms.Position = 0;
                using var reader = new BinaryReader(ms, System.Text.Encoding.UTF8, leaveOpen: true);
                return reader.ReadInt32() == 0;
            }
        }
        catch
        {
            // the clipboard is busy: treat it as not private, the next update will try again
        }

        return false;
    }

    /// <summary>Text first (a copied table cell also carries a picture, and you want the text), then a picture.</summary>
    public void CaptureCurrentClipboard(bool notify)
    {
        uint seq = GetClipboardSequenceNumber();

        // the same content as last time (the island was only opened): nothing to do, and no heavy work
        if (seq != 0 && seq == _handledSeq)
            return;

        try
        {
            if (IsMarkedPrivate())
            {
                _handledSeq = seq;
                return;
            }

            string? raw = null;
            if (Clipboard.ContainsText(TextDataFormat.UnicodeText) || Clipboard.ContainsText())
            {
                raw = Clipboard.GetText(TextDataFormat.UnicodeText);
                if (string.IsNullOrWhiteSpace(raw))
                    raw = Clipboard.GetText();
            }

            if (!string.IsNullOrWhiteSpace(raw))
            {
                string trimmed = raw!.Trim();
                if (trimmed.Length > 4000)
                    trimmed = trimmed[..4000];

                var item = AddOrPromote(trimmed);
                _handledSeq = seq;

                if (notify)
                    Captured?.Invoke(item);

                return;
            }

            if (Clipboard.ContainsImage())
            {
                _handledSeq = seq;
                _ = CaptureImageAsync(notify);
                return;
            }

            // files, nothing at all, something we do not keep
            _handledSeq = seq;
        }
        catch
        {
            // Буфер може бути тимчасово зайнятий іншим процесом: наступне оновлення спробує знову
        }
    }

    // ---------------------------------------------------------------- pictures

    static BitmapSource ToFrozen(BitmapSource src)
    {
        if (src.IsFrozen)
            return src;

        try
        {
            if (src.CanFreeze)
            {
                src.Freeze();
                return src;
            }
        }
        catch
        {
            // fall through to a copy
        }

        var copy = new CachedBitmap(src, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        copy.Freeze();
        return copy;
    }

    /// <summary>
    /// A screenshot tool may still be filling the clipboard when the update arrives, so the picture is asked for
    /// up to three times. The heavy part (PNG, fingerprint, preview) runs off the UI thread: no hitch on a 4K screenshot.
    /// </summary>
    async Task CaptureImageAsync(bool notify)
    {
        try
        {
            BitmapSource? source = null;

            for (int attempt = 0; attempt < 3 && source == null; attempt++)
            {
                try
                {
                    if (Clipboard.ContainsImage())
                    {
                        var raw = Clipboard.GetImage();
                        if (raw != null)
                            source = ToFrozen(raw);
                    }
                }
                catch
                {
                    // busy: try again in a moment
                }

                if (source == null)
                    await Task.Delay(120);
            }

            if (source == null)
                return;

            var frozen = source;

            var data = await Task.Run(() =>
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(frozen));
                using var ms = new MemoryStream();
                encoder.Save(ms);

                byte[] bytes = ms.ToArray();
                string hash = Convert.ToHexString(SHA1.HashData(bytes));

                double scale = Math.Min(1.0, Math.Min(320.0 / frozen.PixelWidth, 200.0 / frozen.PixelHeight));
                var thumb = new TransformedBitmap(frozen, new ScaleTransform(scale, scale));
                thumb.Freeze();

                return (bytes, hash, thumb, w: frozen.PixelWidth, h: frozen.PixelHeight);
            });

            var item = AddOrPromoteImage(data.bytes, data.hash, data.thumb, data.w, data.h);

            if (notify)
                Captured?.Invoke(item);
        }
        catch
        {
            // a picture we cannot read is simply not recorded
        }
    }

    ClipboardItem AddOrPromoteImage(byte[] bytes, string hash, BitmapSource thumb, int width, int height)
    {
        var existing = _items.FirstOrDefault(i => i.IsImage && i.ImageHash == hash);
        if (existing != null)
        {
            existing.CopiedAt = DateTime.Now;
            MoveBelowPins(existing);
            return existing;
        }

        var item = new ClipboardItem
        {
            IsImage = true,
            ImageBytes = bytes,
            ImageHash = hash,
            Thumbnail = thumb,
            PixelWidth = width,
            PixelHeight = height,
            Kind = "Зображення",
            Preview = $"Зображення {width}×{height}",
            CopiedAt = DateTime.Now
        };

        _items.Insert(PinnedCount(), item);
        TrimItems();
        return item;
    }

    void MoveBelowPins(ClipboardItem item)
    {
        if (item.IsPinned)
            return;

        int i = _items.IndexOf(item);
        int target = PinnedCount();
        if (i >= 0 && i != target)
            _items.Move(i, target);
    }

    // ---------------------------------------------------------------- list

    int PinnedCount() => _items.Count(i => i.IsPinned);

    static string MakePreview(string text)
    {
        string flat = Regex.Replace(text, @"\s+", " ").Trim();
        return flat.Length > 140 ? flat[..140].TrimEnd() + "…" : flat;
    }

    ClipboardItem AddOrPromote(string text)
    {
        for (int i = 0; i < _items.Count; i++)
        {
            if (_items[i].IsImage || !string.Equals(_items[i].Text, text, StringComparison.Ordinal))
                continue;

            var existing = _items[i];
            existing.CopiedAt = DateTime.Now;

            // an unpinned entry goes right under the pinned ones; a pinned one stays where it is
            MoveBelowPins(existing);
            return existing;
        }

        var item = new ClipboardItem
        {
            Text = text,
            Preview = MakePreview(text),
            Kind = IsUrl(text) ? "Посилання" : "Текст",
            CopiedAt = DateTime.Now
        };

        _items.Insert(PinnedCount(), item);
        TrimItems();
        return item;
    }

    /// <summary>Old unpinned entries leave: first by count, then pictures by number and by weight.</summary>
    void TrimItems()
    {
        while (_items.Count(i => !i.IsPinned) > MaxItems)
        {
            if (!RemoveOldest(i => !i.IsPinned))
                break;
        }

        while (_items.Count(i => i.IsImage && !i.IsPinned) > MaxImages)
        {
            if (!RemoveOldest(i => i.IsImage && !i.IsPinned))
                break;
        }

        while (_items.Where(i => i.IsImage && !i.IsPinned).Sum(i => (long)(i.ImageBytes?.Length ?? 0)) > MaxImageBytes)
        {
            if (!RemoveOldest(i => i.IsImage && !i.IsPinned))
                break;
        }
    }

    bool RemoveOldest(Func<ClipboardItem, bool> match)
    {
        for (int j = _items.Count - 1; j >= 0; j--)
        {
            if (!match(_items[j]))
                continue;

            _items.RemoveAt(j);
            return true;
        }

        return false;
    }

    static bool IsUrl(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri))
            return false;

        return uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps;
    }

    /// <summary>Puts an entry back on the system clipboard (text or picture). The island does not record this as a new copy.</summary>
    public void CopyToClipboard(ClipboardItem? item)
    {
        if (item == null)
            return;

        try
        {
            _suppressUntilUtc = DateTime.UtcNow.AddMilliseconds(600);

            if (item.IsImage)
            {
                if (item.ImageBytes == null)
                    return;

                var decoder = BitmapFrame.Create(
                    new MemoryStream(item.ImageBytes),
                    BitmapCreateOptions.None,
                    BitmapCacheOption.OnLoad
                );
                decoder.Freeze();
                Clipboard.SetImage(decoder);
                item.CopiedAt = DateTime.Now;
                MoveBelowPins(item);
                return;
            }

            if (string.IsNullOrEmpty(item.Text))
                return;

            Clipboard.SetDataObject(item.Text, copy: true);
            AddOrPromote(item.Text);
        }
        catch
        {
            _suppressUntilUtc = DateTime.MinValue;
        }
    }

    /// <summary>Pinned entries sit at the top, survive "Clear" and are never pushed out by new ones.</summary>
    public void TogglePin(ClipboardItem? item)
    {
        if (item == null)
            return;

        int old = _items.IndexOf(item);
        if (old < 0)
            return;

        item.IsPinned = !item.IsPinned;

        // newly pinned: to the very top; unpinned: right under the entries that are still pinned
        int target = item.IsPinned ? 0 : PinnedCount();
        if (target != old)
            _items.Move(old, target);
    }

    public void Remove(ClipboardItem? item)
    {
        if (item != null)
            _items.Remove(item);
    }

    /// <summary>Forgets everything except the pinned entries. The system clipboard itself is left alone.</summary>
    public void ClearUnpinned()
    {
        for (int i = _items.Count - 1; i >= 0; i--)
        {
            if (!_items[i].IsPinned)
                _items.RemoveAt(i);
        }
    }

    public void RefreshTimes()
    {
        foreach (var item in _items)
            item.RefreshTime();
    }

    public void OnIslandOpened()
    {
        RefreshTimes();

        // cheap: it does nothing unless the clipboard really changed since the last look
        if (IsEnabled)
            CaptureCurrentClipboard(notify: false);
    }

    public void OnIslandClosed() { }

    public void Tick(double nowSeconds)
    {
        // "2 min" becomes "3 min" without redrawing the list every frame
        if (nowSeconds - _lastTimeRefresh < 20)
            return;

        _lastTimeRefresh = nowSeconds;
        RefreshTimes();
    }

    public void Dispose()
    {
        if (_filterAdded)
        {
            ComponentDispatcher.ThreadFilterMessage -= OnThreadFilterMessage;
            _filterAdded = false;
        }

        if (_hookedHwnd != IntPtr.Zero)
        {
            RemoveClipboardFormatListener(_hookedHwnd);
            _hookedHwnd = IntPtr.Zero;
        }
    }
}
