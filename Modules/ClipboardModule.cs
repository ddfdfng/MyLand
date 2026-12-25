using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Data;
using System.Windows.Interop;

namespace Snowland.Modules;

public sealed class ClipboardItem : INotifyPropertyChanged
{
    public string Text { get; init; } = "";
    public string Preview { get; init; } = "";
    public string Kind { get; init; } = "Текст";

    /// <summary>Links are drawn in the accent colour; plain text needs no label at all.</summary>
    public bool IsUrl => Kind == "Посилання";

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

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    readonly ObservableCollection<ClipboardItem> _items = [];
    IntPtr _hookedHwnd = IntPtr.Zero;
    bool _filterAdded;
    bool _suppressNextCapture;
    string _filter = "";
    double _lastTimeRefresh;

    public string Name => "Clipboard";
    public bool IsEnabled { get; set; } = true;
    public ReadOnlyObservableCollection<ClipboardItem> Items { get; }

    /// <summary>The list the UI binds to: the same items, filtered by <see cref="Filter"/>.</summary>
    public ICollectionView View { get; }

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
            (_filter.Length == 0 || it.Text.Contains(_filter, StringComparison.CurrentCultureIgnoreCase));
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
        CaptureCurrentClipboardText();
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

        if (_suppressNextCapture)
        {
            _suppressNextCapture = false;
            return;
        }

        CaptureCurrentClipboardText();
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

    public void CaptureCurrentClipboardText()
    {
        try
        {
            if (!Clipboard.ContainsText(TextDataFormat.UnicodeText) && !Clipboard.ContainsText())
                return;

            if (IsMarkedPrivate())
                return;

            string? raw = Clipboard.GetText(TextDataFormat.UnicodeText);
            if (string.IsNullOrWhiteSpace(raw))
                raw = Clipboard.GetText();

            if (string.IsNullOrWhiteSpace(raw))
                return;

            string trimmed = raw.Trim();
            if (trimmed.Length > 4000)
                trimmed = trimmed[..4000];

            AddOrPromote(trimmed);
        }
        catch
        {
            // Буфер може бути тимчасово зайнятий іншим процесом
        }
    }

    int PinnedCount() => _items.Count(i => i.IsPinned);

    static string MakePreview(string text)
    {
        string flat = Regex.Replace(text, @"\s+", " ").Trim();
        return flat.Length > 140 ? flat[..140].TrimEnd() + "…" : flat;
    }

    void AddOrPromote(string text)
    {
        for (int i = 0; i < _items.Count; i++)
        {
            if (!string.Equals(_items[i].Text, text, StringComparison.Ordinal))
                continue;

            var existing = _items[i];
            existing.CopiedAt = DateTime.Now;

            // an unpinned entry goes right under the pinned ones; a pinned one stays where it is
            if (!existing.IsPinned)
            {
                int target = PinnedCount();
                if (i != target)
                    _items.Move(i, target);
            }

            return;
        }

        var item = new ClipboardItem
        {
            Text = text,
            Preview = MakePreview(text),
            Kind = IsUrl(text) ? "Посилання" : "Текст",
            CopiedAt = DateTime.Now
        };

        _items.Insert(PinnedCount(), item);

        while (_items.Count(i => !i.IsPinned) > MaxItems)
        {
            for (int j = _items.Count - 1; j >= 0; j--)
            {
                if (_items[j].IsPinned)
                    continue;

                _items.RemoveAt(j);
                break;
            }
        }
    }

    static bool IsUrl(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri))
            return false;

        return uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps;
    }

    public void CopyToClipboard(ClipboardItem? item)
    {
        if (item == null || string.IsNullOrEmpty(item.Text))
            return;

        try
        {
            _suppressNextCapture = true;
            Clipboard.SetDataObject(item.Text, copy: true);
            AddOrPromote(item.Text);
        }
        catch
        {
            _suppressNextCapture = false;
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

        if (IsEnabled)
            CaptureCurrentClipboardText();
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
