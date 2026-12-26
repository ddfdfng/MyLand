using System.Collections.Specialized;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using NAudio.CoreAudioApi;
using Snowland.Modules;

namespace Snowland;

public partial class MainWindow : Window
{
    // the width of the small island is a setting; with headphones it grows by a fixed amount
    double CompactW => _settings.CompactWidth;
    double HeadphonesCompactW => _settings.CompactWidth + 64;
    const double CompactH = 42;

    const double FullscreenStripW = 140;
    const double FullscreenStripH = 5;

    double NormalTopOffset => _settings.TopOffset;
    const double FullscreenTopOffset = 0;

    const double OpenW = 400;
    const double OpenH = 192;
    const double ClipboardOpenH = 250;
    const double SettingsOpenH = 262;

    // рамка острівця (2) + відступи CompactContent (16 + 18)
    const double CompactChromeW = 36;

    const int GWL_EXSTYLE = -20;
    const int WS_EX_TOOLWINDOW = 0x00000080;
    const int WS_EX_APPWINDOW = 0x00040000;

    TimeSpan CompactAnimDuration => Dur(260);

    static readonly Brush ChargingBrush = new SolidColorBrush(Color.FromRgb(46, 213, 115));
    static readonly Brush HeadphonesGreenBrush = new SolidColorBrush(Color.FromRgb(46, 213, 115));
    static readonly Brush NormalBatteryBrush = new SolidColorBrush(Color.FromRgb(230, 237, 243));

    static readonly Color[] BulbColors =
    [
        Color.FromRgb(255, 95, 109),
        Color.FromRgb(255, 210, 90),
        Color.FromRgb(110, 235, 175),
        Color.FromRgb(120, 200, 255),
    ];

    readonly Settings _settings = Settings.Load();

    readonly List<Flake> _flakes = [];
    readonly List<Bulb> _bulbs = [];
    readonly List<IIslandModule> _modules = [];

    readonly BluetoothModule _bluetoothModule;
    readonly SystemModule _systemModule;
    readonly ClipboardModule _clipboardModule;
    readonly TrayHelper _tray = new();

    readonly Random _rnd = new();
    readonly Stopwatch _clock = Stopwatch.StartNew();

    readonly DispatcherTimer _idleTimer =
        new() { Interval = TimeSpan.FromSeconds(1) };

    // snow and garland on the small island: a gentle 25 fps timer instead of the full render loop
    readonly DispatcherTimer _decorTimer =
        new() { Interval = TimeSpan.FromMilliseconds(40) };

    double _last;
    double _lastBulbUpdate;
    double _lastBatteryUpdate = -10;

    int _lastCompactSecond = -1;

    bool _open;
    bool _headphonesConnected;
    int? _headphonesBatteryPercent;
    bool _fullscreenActive;
    bool _fullscreenPeekOpen;
    string _activeTab = "Player";

    /// <summary>Height of the open island for the tab that is showing now.</summary>
    double CurrentOpenH => _activeTab switch
    {
        "Clipboard" => ClipboardOpenH,
        "Settings" => SettingsOpenH,
        _ => OpenH,
    };

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr newStyle);

    sealed class Flake
    {
        public Ellipse El = null!;
        public double X, Y, Speed, Drift, Phase, BaseSize, BaseOpacity;
    }

    sealed class Bulb
    {
        public Ellipse Glow = null!;
        public Ellipse Body = null!;
        public Rectangle Socket = null!;
    }

    public MainWindow()
    {
        InitializeComponent();
        Title = "MyLand";

        _bluetoothModule = new BluetoothModule(SetHeadphonesStatus);
        _systemModule = new SystemModule(SystemInfo);
        _clipboardModule = new ClipboardModule();

        ClipboardListControl.ItemsSource = _clipboardModule.View;
        _clipboardModule.View.CollectionChanged += (_, _) => UpdateClipboardHeader();
        _clipboardModule.Captured += OnClipboardCaptured;
        SelectTab("Player");

        _modules.Add(new ClockModule(Clock));
        _modules.Add(_systemModule);
        _modules.Add(_clipboardModule);

        ApplyPosition();

        Island.Width = CompactW;
        Island.Height = CompactH;
        Island.MouseLeftButtonDown += Island_MouseLeftButtonDown;

        ApplyClockPosition(animate: false);

        Island.SizeChanged += (_, _) =>
        {
            ApplyIslandShape();

            if (GarlandCanvas.Visibility == Visibility.Visible)
                RebuildBulbs(Island.ActualWidth);
        };

        HookTrayEvents();

        AppDomain.CurrentDomain.ProcessExit += (_, _) => RestoreTaskbar();
        Application.Current.SessionEnding += (_, _) => RestoreTaskbar();

        _decorTimer.Tick += OnDecorTick;

        _idleTimer.Tick += (_, _) =>
        {
            UpdateCompactClock();
            UpdateBatteryIfNeeded(_clock.Elapsed.TotalSeconds, force: false);
            UpdateMicIndicator();
            UpdateFullscreenState();
        };

        Loaded += async (_, _) =>
        {
            try
            {
                HideFromAltTab();
                ApplyHolidayMode();
                ApplySystemStatsMode();

                if (_settings.HideTaskbar)
                    Taskbar.Hide();
                else
                    Taskbar.ShowWindowsOnly();

                // at Windows start the taskbar may not exist yet: keep checking for a minute, and follow Explorer restarts
                InitTaskbarGuard();

                SyncTray();

                ApplyAppearance();
                ApplyPosition();
                ApplyCompactDate();
                InitSettingsUi();
                InitCopyToast();

                ApplyClockPosition(animate: false);

                UpdateCompactClock();
                UpdateBatteryIfNeeded(_clock.Elapsed.TotalSeconds, force: true);
                UpdateMicIndicator();
                UpdateFullscreenState();
                _idleTimer.Start();

                _clipboardModule.AttachToWindow(this);
                UpdateClipboardHeader();

                await _bluetoothModule.StartAsync();
            }
            catch (Exception ex)
            {
                // Bluetooth, for example, may not be ready yet right after Windows starts: log it, no window
                MyLandLog.Write("start error: " + ex);
            }
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        HideFromAltTab();
    }

    void HideFromAltTab()
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero)
            return;

        long exStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
        exStyle |= WS_EX_TOOLWINDOW;
        exStyle &= ~WS_EX_APPWINDOW;
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(exStyle));
    }

    // ---------------------------------------------------------------- tray & startup

    void HookTrayEvents()
    {
        _tray.StartupToggled += () =>
        {
            bool next = !StartupHelper.IsEnabled();
            StartupHelper.SetEnabled(next);
            SyncTray();
        };

        _tray.HolidayToggled += () => SetHolidayMode(!_settings.HolidayMode);

        _tray.StatsToggled += () => SetSystemStatsMode(!_settings.ShowSystemStats);

        _tray.TaskbarToggled += () => SetTaskbarHidden(!_settings.HideTaskbar);

        _tray.ExitRequested += Close;
    }

    void SyncTray()
    {
        _tray.SyncStates(
            StartupHelper.IsEnabled(),
            _settings.HolidayMode,
            _settings.ShowSystemStats,
            _settings.HideTaskbar
        );

        SyncSettingsUi();
    }

    void SetHolidayMode(bool enabled)
    {
        _settings.HolidayMode = enabled;
        _settings.Save();
        ApplyHolidayMode();
        SyncTray();
    }

    void SetSystemStatsMode(bool show)
    {
        _settings.ShowSystemStats = show;
        _settings.Save();
        ApplySystemStatsMode();
        SyncTray();
    }

    void SetTaskbarHidden(bool hide)
    {
        if (hide)
        {
            if (!_settings.HideTaskbar)
                _settings.TaskbarWasAutoHide = Taskbar.IsAutoHide();

            Taskbar.Hide();
        }
        else
        {
            Taskbar.Show(_settings.TaskbarWasAutoHide);
        }

        _settings.HideTaskbar = hide;
        _settings.Save();
        SyncTray();
    }

    // ---------------------------------------------------------------- fullscreen strip

    void UpdateFullscreenState()
    {
        bool nowFullscreen = _settings.FullscreenStrip && FullscreenHelper.IsAnyFullscreenAppActive(this);
        if (nowFullscreen == _fullscreenActive)
            return;

        _fullscreenActive = nowFullscreen;
        _fullscreenPeekOpen = false;

        if (_fullscreenActive)
        {
            if (_open)
                SetOpen(false);
            Top = FullscreenTopOffset;
            ApplyFullscreenStrip();
        }
        else
        {
            Top = NormalTopOffset;
            CompactContent.Visibility = Visibility.Visible;
            ApplyDecorState();
            UpdateCompactWidth();
            Island.BeginAnimation(HeightProperty, null);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            Island.BeginAnimation(
                HeightProperty,
                new DoubleAnimation(CompactH, CompactAnimDuration) { EasingFunction = ease }
            );
            ApplyClockPosition(animate: false);
        }
    }

    void ApplyFullscreenStrip()
    {
        CancelCopyToast();

        CompactContent.Visibility = Visibility.Collapsed;
        OpenContent.Visibility = Visibility.Collapsed;
        ApplyDecorState();

        Island.BeginAnimation(WidthProperty, null);
        Island.BeginAnimation(HeightProperty, null);

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        Island.BeginAnimation(
            WidthProperty,
            new DoubleAnimation(FullscreenStripW, CompactAnimDuration) { EasingFunction = ease }
        );
        Island.BeginAnimation(
            HeightProperty,
            new DoubleAnimation(FullscreenStripH, CompactAnimDuration) { EasingFunction = ease }
        );
    }

    // ---------------------------------------------------------------- tabs, clipboard & settings

    void TabPlayer_Click(object sender, RoutedEventArgs e) => SelectTab("Player");

    void TabClipboard_Click(object sender, RoutedEventArgs e) => SelectTab("Clipboard");

    void TabSettings_Click(object sender, RoutedEventArgs e) => SelectTab("Settings");

    void SelectTab(string tab)
    {
        _activeTab = tab is "Clipboard" or "Settings" ? tab : "Player";

        PlayerTabPanel.Visibility = _activeTab == "Player" ? Visibility.Visible : Visibility.Collapsed;
        ClipboardTabPanel.Visibility = _activeTab == "Clipboard" ? Visibility.Visible : Visibility.Collapsed;
        SettingsTabPanel.Visibility = _activeTab == "Settings" ? Visibility.Visible : Visibility.Collapsed;

        TabPlayerIcon.Fill = new SolidColorBrush(
            _activeTab == "Player" ? Color.FromRgb(0xF0, 0xF6, 0xFC) : Color.FromRgb(0x9B, 0xA7, 0xB4)
        );
        TabClipboardIcon.Stroke = new SolidColorBrush(
            _activeTab == "Clipboard" ? Color.FromRgb(0xF0, 0xF6, 0xFC) : Color.FromRgb(0x9B, 0xA7, 0xB4)
        );
        TabSettingsIcon.Stroke = new SolidColorBrush(
            _activeTab == "Settings" ? Color.FromRgb(0xF0, 0xF6, 0xFC) : Color.FromRgb(0x9B, 0xA7, 0xB4)
        );

        UpdateClipboardHeader();

        if (_open)
        {
            Island.BeginAnimation(
                HeightProperty,
                new DoubleAnimation(CurrentOpenH, Dur(260))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                }
            );
        }
    }

    void UpdateClipboardHeader()
    {
        bool anyShown = !_clipboardModule.View.IsEmpty;
        bool anyStored = _clipboardModule.Items.Count > 0;

        ClipboardEmptyHint.Visibility = anyShown ? Visibility.Collapsed : Visibility.Visible;
        ClipboardEmptyHint.Text = anyStored
            ? "Нічого не знайдено"
            : "Скопіюй текст або посилання — і воно з’явиться тут";

        ClearClipboardBtn.IsEnabled = _clipboardModule.Items.Any(i => !i.IsPinned);
        ClearClipboardBtn.Opacity = ClearClipboardBtn.IsEnabled ? 1.0 : 0.4;
    }

    void ClipboardRow_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is ClipboardItem item)
        {
            _clipboardModule.CopyToClipboard(item);
            ShowClipToast("Скопійовано");
            UpdateClipboardHeader();
        }
    }

    void ClipPin_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is ClipboardItem item)
        {
            _clipboardModule.TogglePin(item);
            UpdateClipboardHeader();
        }
    }

    void ClipDelete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is ClipboardItem item)
        {
            _clipboardModule.Remove(item);
            UpdateClipboardHeader();
        }
    }

    void ClearClipboard_Click(object sender, RoutedEventArgs e)
    {
        _clipboardModule.ClearUnpinned();
        UpdateClipboardHeader();
        ShowClipToast("Очищено");
    }

    void ClipboardSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        _clipboardModule.Filter = ClipboardSearchBox.Text;
        UpdateClipboardHeader();
    }

    /// <summary>A small pill at the bottom of the list that fades in and out by itself.</summary>
    void ShowClipToast(string text)
    {
        ClipToastText.Text = text;

        var fade = new DoubleAnimationUsingKeyFrames();
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(120))));
        fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1000))));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1300))));
        ClipToast.BeginAnimation(OpacityProperty, fade);
    }

    void UpdateMicIndicator()
    {
        bool hasMic = false;
        bool isMuted = true;
        bool isSpeaking = false;

        try
        {
            using var enumerator = new MMDeviceEnumerator();
            MMDevice? mic = null;

            try
            {
                mic = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Multimedia);
            }
            catch
            {
                try
                {
                    mic = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console);
                }
                catch
                {
                    mic = null;
                }
            }

            if (mic != null)
            {
                hasMic = mic.State == DeviceState.Active;
                if (hasMic)
                {
                    isMuted = mic.AudioEndpointVolume.Mute;
                    float peak = mic.AudioMeterInformation?.MasterPeakValue ?? 0f;
                    isSpeaking = !isMuted && peak > 0.01f;
                }
            }
        }
        catch
        {
            hasMic = false;
            isMuted = true;
            isSpeaking = false;
        }

        if (!hasMic || isMuted)
        {
            MicIcon.Stroke = new SolidColorBrush(Color.FromRgb(255, 107, 107));
            MicBadge.Background = new SolidColorBrush(Color.FromArgb(0x24, 0xFF, 0x6B, 0x6B));
            MicBadge.ToolTip = !hasMic ? "Мікрофон не знайдено" : "Мікрофон вимкнено (Mute)";
        }
        else if (isSpeaking)
        {
            MicIcon.Stroke = new SolidColorBrush(Color.FromRgb(46, 213, 115));
            MicBadge.Background = new SolidColorBrush(Color.FromArgb(0x2E, 0x2E, 0xD5, 0x73));
            MicBadge.ToolTip = "Мікрофон увімкнено та ловить звук";
        }
        else
        {
            MicIcon.Stroke = new SolidColorBrush(Color.FromRgb(230, 237, 243));
            MicBadge.Background = new SolidColorBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
            MicBadge.ToolTip = "Мікрофон увімкнено";
        }
    }

    // ---------------------------------------------------------------- compact clock position

    double ClockOffsetWhenRight()
    {
        double clockW = CompactClock.ActualWidth;
        if (clockW <= 0)
        {
            CompactClock.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            clockW = CompactClock.DesiredSize.Width;
        }

        double contentW = CompactW - CompactChromeW;
        return Math.Max(0, (contentW - clockW) / 2);
    }

    void ApplyClockPosition(bool animate)
    {
        double target = _headphonesConnected ? 0 : ClockOffsetWhenRight();

        if (!animate)
        {
            ClockSlide.BeginAnimation(TranslateTransform.XProperty, null);
            ClockSlide.X = target;
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ClockSlide.BeginAnimation(
            TranslateTransform.XProperty,
            new DoubleAnimation(target, CompactAnimDuration) { EasingFunction = ease }
        );
    }

    void UpdateCompactClock()
    {
        int sec = DateTime.Now.Second;
        if (sec == _lastCompactSecond)
            return;

        _lastCompactSecond = sec;
        var now = DateTime.Now;
        CompactClock.Text = now.ToString("HH:mm");
        CompactDate.Text = now.ToString("dd.MM");
    }

    void UpdateBatteryIfNeeded(double now, bool force)
    {
        if (!force && now - _lastBatteryUpdate < 5.0)
            return;

        _lastBatteryUpdate = now;

        var (pct, charging, hasBattery) = BatteryHelper.Read();
        LaptopBatteryText.Text = hasBattery ? $"{pct}%" : "--";

        Brush batteryBrush = charging && hasBattery ? ChargingBrush : NormalBatteryBrush;

        LaptopBatteryText.Foreground = batteryBrush;
        LaptopIcon.Stroke = batteryBrush;
        LaptopBase.Fill = batteryBrush;

        OpenBattery.SetPercent(pct);
    }

    // ---------------------------------------------------------------- headphones

    public void SetHeadphonesStatus(bool connected, int? batteryPercent = null)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => SetHeadphonesStatus(connected, batteryPercent));
            return;
        }

        bool wasConnected = _headphonesConnected;
        bool changed = wasConnected != connected || _headphonesBatteryPercent != batteryPercent;
        HeadphonesIcon.Stroke = HeadphonesGreenBrush;
        _headphonesConnected = connected;
        _headphonesBatteryPercent = batteryPercent.HasValue
            ? Math.Clamp(batteryPercent.Value, 0, 100)
            : null;

        if (wasConnected != connected)
            ApplyClockPosition(animate: !_open && !_fullscreenActive);

        if (connected && _headphonesBatteryPercent.HasValue)
        {
            HeadphonesBatteryText.Text = $"{_headphonesBatteryPercent}%";
            HeadphonesBatteryText.Visibility = Visibility.Visible;
        }
        else
        {
            HeadphonesBatteryText.Text = "";
            HeadphonesBatteryText.Visibility = Visibility.Collapsed;
        }

        if (connected)
        {
            HeadphonesSlide.BeginAnimation(TranslateTransform.XProperty, null);
            HeadphonesSlide.X = 0;

            HeadphonesPanel.Visibility = Visibility.Visible;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var dur = TimeSpan.FromMilliseconds(280);
            HeadphonesPanel.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, dur) { EasingFunction = ease });
        }
        else if (changed)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
            var dur = TimeSpan.FromMilliseconds(180);
            var fade = new DoubleAnimation(0.0, dur) { EasingFunction = ease };
            fade.Completed += (_, _) =>
            {
                if (!_headphonesConnected)
                    HeadphonesPanel.Visibility = Visibility.Collapsed;
            };
            HeadphonesPanel.BeginAnimation(OpacityProperty, fade);
        }

        if (!_open && !_fullscreenActive)
            UpdateCompactWidth();
    }

    void UpdateCompactWidth()
    {
        double target = _copyToastActive
            ? ToastWidth
            : (_headphonesConnected ? HeadphonesCompactW : CompactW);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        Island.BeginAnimation(
            WidthProperty,
            new DoubleAnimation(target, CompactAnimDuration) { EasingFunction = ease }
        );
    }

    // ---------------------------------------------------------------- open / close

    void Island_MouseEnter(object sender, MouseEventArgs e)
    {
        if (_fullscreenActive && !_fullscreenPeekOpen)
            return;

        if (_settings.OpenDelayMs <= 0)
        {
            SetOpen(true);
            return;
        }

        // a short hover is ignored: the island opens only if the pointer stays
        _openDelayTimer.Interval = TimeSpan.FromMilliseconds(_settings.OpenDelayMs);
        _openDelayTimer.Start();
    }

    void Island_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_fullscreenActive && !_fullscreenPeekOpen)
        {
            _fullscreenPeekOpen = true;
            SetOpen(true);
        }
    }

    void Island_MouseLeave(object sender, MouseEventArgs e)
    {
        _openDelayTimer.Stop();
        _fullscreenPeekOpen = false;
        SetOpen(false);
    }

    void SetOpen(bool open)
    {
        if (_open == open)
            return;

        _open = open;

        // opening while "copied" is showing: the strip gives way at once
        if (open)
            CancelCopyToast();

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var dur = Dur(320);

        double targetWidth = open
            ? OpenW
            : (_fullscreenActive ? FullscreenStripW : (_headphonesConnected ? HeadphonesCompactW : CompactW));

        double targetHeight = open
            ? CurrentOpenH
            : (_fullscreenActive ? FullscreenStripH : CompactH);

        Island.BeginAnimation(
            WidthProperty,
            new DoubleAnimation(targetWidth, dur) { EasingFunction = ease }
        );

        Island.BeginAnimation(
            HeightProperty,
            new DoubleAnimation(targetHeight, dur) { EasingFunction = ease }
        );

        CompactContent.Visibility = !open && !_fullscreenActive ? Visibility.Visible : Visibility.Collapsed;
        OpenContent.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        ApplyDecorState();
        ScatterFlakes();

        if (open)
        {
            UpdateBatteryIfNeeded(_clock.Elapsed.TotalSeconds, force: true);
            UpdateMicIndicator();
            UpdateClipboardHeader();
            foreach (var m in _modules)
                m.OnIslandOpened();

            _last = _clock.Elapsed.TotalSeconds;
            CompositionTarget.Rendering += OnRender;
        }
        else
        {
            CompositionTarget.Rendering -= OnRender;
            foreach (var m in _modules)
                m.OnIslandClosed();

            // a half-typed search must not greet the next opening
            ClipboardSearchBox.Text = "";

            // and the island always opens on the player, not on the tab it was left on
            SelectTab("Player");
        }
    }

    // ---------------------------------------------------------------- decor: garland and snow

    /// <summary>
    /// One place decides what is shown. Open island: full snow and garland, driven by the render loop (60 fps).
    /// Small island: a few quiet flakes and the garland, driven by a 25 fps timer. In the full-screen strip
    /// (a game or a video) there is nothing and no timer at all.
    /// </summary>
    void ApplyDecorState()
    {
        bool strip = _fullscreenActive && !_open;
        bool snow = !strip && _settings.SnowEnabled && _settings.SnowDensity > 0 && (_open || _settings.SnowOnCompact);
        bool garland = !strip && _settings.HolidayMode;

        SnowCanvas.Visibility = snow ? Visibility.Visible : Visibility.Collapsed;
        GarlandCanvas.Visibility = garland ? Visibility.Visible : Visibility.Collapsed;

        if (snow)
        {
            EnsureFlakes(_settings.SnowDensity);
            StyleFlakes();
        }

        if (garland)
            RebuildBulbs(Island.ActualWidth > 0 ? Island.ActualWidth : (_open ? OpenW : CompactW));

        bool needTimer = !_open && !strip && (snow || garland);
        _decorTimer.Interval = TimeSpan.FromMilliseconds(snow ? 40 : 80);
        if (needTimer)
        {
            if (!_decorTimer.IsEnabled)
            {
                _last = _clock.Elapsed.TotalSeconds;
                _decorTimer.Start();
            }
        }
        else
        {
            _decorTimer.Stop();
        }
    }

    void ApplyHolidayMode() => ApplyDecorState();

    void ApplySystemStatsMode()
    {
        bool show = _settings.ShowSystemStats;
        _systemModule.IsEnabled = show;
        SystemInfo.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show && _open)
            _systemModule.OnIslandOpened();
    }

    // ---------------------------------------------------------------- garland

    // a bulb is a glass body (a gradient: hot centre, darker rim) and a soft halo of its own colour behind it.
    // The halo is a plain radial gradient, not a DropShadowEffect: effects are expensive, gradients are cheap.
    static RadialGradientBrush MakeBulbBody(Color c)
    {
        static Color Mix(Color a, Color b, double t) => Color.FromRgb(
            (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

        var brush = new RadialGradientBrush
        {
            Center = new Point(0.5, 0.5),
            GradientOrigin = new Point(0.42, 0.32),
            RadiusX = 0.62,
            RadiusY = 0.62,
        };
        brush.GradientStops.Add(new GradientStop(Mix(c, Colors.White, 0.75), 0.0));
        brush.GradientStops.Add(new GradientStop(c, 0.5));
        brush.GradientStops.Add(new GradientStop(Mix(c, Colors.Black, 0.45), 1.0));
        brush.Freeze();
        return brush;
    }

    static RadialGradientBrush MakeBulbGlow(Color c)
    {
        var brush = new RadialGradientBrush
        {
            Center = new Point(0.5, 0.5),
            GradientOrigin = new Point(0.5, 0.5),
            RadiusX = 0.5,
            RadiusY = 0.5,
        };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0xB0, c.R, c.G, c.B), 0.0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x48, c.R, c.G, c.B), 0.45));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, c.R, c.G, c.B), 1.0));
        brush.Freeze();
        return brush;
    }

    static readonly RadialGradientBrush[] BulbBodyBrushes = BulbColors.Select(MakeBulbBody).ToArray();
    static readonly RadialGradientBrush[] BulbGlowBrushes = BulbColors.Select(MakeBulbGlow).ToArray();

    static readonly Brush WireBrush = FrozenSolid(Color.FromRgb(0x4B, 0x5B, 0x53));
    static readonly Brush SocketBrush = FrozenSolid(Color.FromRgb(0x2A, 0x33, 0x2E));

    static Brush FrozenSolid(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    const double WireY = 1.0;

    System.Windows.Shapes.Path? _garlandWire;

    /// <summary>
    /// A thin wire that sags a little between the bulbs, and a bulb hanging from each fixing point.
    /// Everything is created once; when the island changes width the pieces are only moved, so resizing is cheap.
    /// </summary>
    void RebuildBulbs(double width)
    {
        double usableWidth = Math.Max(width - 36, 40);
        int count = Math.Clamp((int)(usableWidth / 22), 4, 18);
        double step = usableWidth / count;
        double startX = (width - usableWidth) / 2 + step / 2;

        if (_garlandWire == null)
        {
            _garlandWire = new System.Windows.Shapes.Path
            {
                Stroke = WireBrush,
                StrokeThickness = 0.9,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                IsHitTestVisible = false
            };
            GarlandCanvas.Children.Insert(0, _garlandWire);
        }

        // the wire: one gentle curve per gap, drooping by a pixel or three
        double sag = Math.Clamp(step * 0.12, 1.5, 3.2);
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(startX, WireY), false, false);
            for (int i = 1; i < count; i++)
            {
                double x0 = startX + (i - 1) * step;
                double x1 = startX + i * step;
                ctx.QuadraticBezierTo(new Point((x0 + x1) / 2, WireY + sag * 2), new Point(x1, WireY), true, false);
            }
        }
        geometry.Freeze();
        _garlandWire.Data = geometry;

        while (_bulbs.Count < count)
        {
            int i = _bulbs.Count;
            int c = i % BulbColors.Length;

            var glow = new Ellipse
            {
                Width = 15,
                Height = 15,
                Fill = BulbGlowBrushes[c],
                IsHitTestVisible = false
            };
            var socket = new Rectangle
            {
                Width = 2.2,
                Height = 2,
                Fill = SocketBrush,
                IsHitTestVisible = false
            };
            var body = new Ellipse
            {
                Width = 4.6,
                Height = 5.6,
                Fill = BulbBodyBrushes[c],
                IsHitTestVisible = false
            };

            // order matters: halo behind, then the glass, then the little socket on top
            GarlandCanvas.Children.Add(glow);
            GarlandCanvas.Children.Add(body);
            GarlandCanvas.Children.Add(socket);

            _bulbs.Add(new Bulb { Glow = glow, Body = body, Socket = socket });
        }

        for (int i = 0; i < _bulbs.Count; i++)
        {
            var b = _bulbs[i];
            var shown = i < count ? Visibility.Visible : Visibility.Collapsed;
            b.Glow.Visibility = shown;
            b.Body.Visibility = shown;
            b.Socket.Visibility = shown;

            if (i >= count)
                continue;

            double x = startX + i * step;
            Canvas.SetLeft(b.Socket, x - 1.1);
            Canvas.SetTop(b.Socket, WireY - 0.4);
            Canvas.SetLeft(b.Body, x - 2.3);
            Canvas.SetTop(b.Body, WireY + 1.4);
            Canvas.SetLeft(b.Glow, x - 7.5);
            Canvas.SetTop(b.Glow, WireY + 1.4 + 2.8 - 7.5);
        }
    }

    /// <summary>
    /// A slow wave runs along the string: each bulb lights up a moment after its neighbour, then fades.
    /// About 12 updates a second is plenty for something this slow, and costs next to nothing.
    /// </summary>
    void UpdateGarland(double now)
    {
        if (!_settings.HolidayMode || _bulbs.Count == 0 || GarlandCanvas.Visibility != Visibility.Visible)
            return;

        if (now - _lastBulbUpdate < 0.08)
            return;

        _lastBulbUpdate = now;

        for (int i = 0; i < _bulbs.Count; i++)
        {
            var b = _bulbs[i];
            if (b.Body.Visibility != Visibility.Visible)
                continue;

            double wave = 0.5 + 0.5 * Math.Sin(now * 1.3 - i * 0.8);
            double glow = wave * wave;

            b.Glow.Opacity = 0.12 + 0.88 * glow;
            b.Body.Opacity = 0.55 + 0.45 * glow;
        }
    }

    // ---------------------------------------------------------------- snow

    /// <summary>How many flakes fall now: all of them when open, a few quiet ones on the small island.</summary>
    int ActiveFlakeCount()
    {
        int density = Math.Clamp(_settings.SnowDensity, 0, 80);
        return _open ? density : Math.Clamp((int)Math.Round(density * 0.3), 4, 12);
    }

    void EnsureFlakes(int count)
    {
        count = Math.Clamp(count, 0, 80);

        while (_flakes.Count < count)
        {
            double size = 2 + _rnd.NextDouble() * 3;
            var el = new Ellipse
            {
                Width = size,
                Height = size,
                Fill = Brushes.White,
                IsHitTestVisible = false
            };

            SnowCanvas.Children.Add(el);

            _flakes.Add(new Flake
            {
                El = el,
                X = _rnd.NextDouble() * OpenW,
                Y = _rnd.NextDouble() * OpenH,
                Speed = 14 + _rnd.NextDouble() * 22,
                Drift = 4 + _rnd.NextDouble() * 8,
                Phase = _rnd.NextDouble() * 6.28,
                BaseSize = size,
                BaseOpacity = 0.5 + _rnd.NextDouble() * 0.5
            });
        }
    }

    /// <summary>Size, opacity and visibility of the flakes for the current mode (small flakes, softer, on the small island).</summary>
    void StyleFlakes()
    {
        bool compact = !_open;
        double sizeScale = _settings.SnowSize * (compact ? 0.65 : 1.0);
        double opacityScale = compact ? 0.55 : 1.0;
        int active = ActiveFlakeCount();

        for (int i = 0; i < _flakes.Count; i++)
        {
            var f = _flakes[i];
            f.El.Visibility = i < active ? Visibility.Visible : Visibility.Collapsed;

            double size = Math.Max(1.2, f.BaseSize * sizeScale);
            f.El.Width = size;
            f.El.Height = size;
            f.El.Opacity = f.BaseOpacity * opacityScale;
        }
    }

    /// <summary>Spreads the flakes over the whole area of the mode that has just started, so nothing "flies out" of the old size.</summary>
    void ScatterFlakes()
    {
        double w = _open ? OpenW : (_headphonesConnected ? HeadphonesCompactW : CompactW);
        double h = _open ? CurrentOpenH : CompactH;

        foreach (var f in _flakes)
        {
            f.X = _rnd.NextDouble() * w;
            f.Y = _rnd.NextDouble() * h;
        }
    }

    void StepSnow(double dt)
    {
        if (SnowCanvas.Visibility != Visibility.Visible)
            return;

        // open: the whole open area from the first frame (the island's clip reveals it as it grows);
        // small: the small island's own size
        double w = _open ? OpenW : Island.ActualWidth;
        double h = _open ? CurrentOpenH : Island.ActualHeight;
        if (w <= 0 || h <= 0)
            return;

        double speed = _settings.SnowSpeed * (_settings.Blizzard ? 1.8 : 1.0);
        double wind = _settings.Blizzard ? 42 : 0;
        int active = Math.Min(ActiveFlakeCount(), _flakes.Count);

        for (int i = 0; i < active; i++)
        {
            var f = _flakes[i];
            f.Y += f.Speed * speed * dt;
            f.X += wind * dt;
            f.Phase += dt;

            if (f.Y > h)
            {
                f.Y = -6;
                f.X = _rnd.NextDouble() * w;
            }

            if (f.X > w + 6)
                f.X = -6;

            Canvas.SetLeft(f.El, f.X + Math.Sin(f.Phase) * f.Drift);
            Canvas.SetTop(f.El, f.Y);
        }
    }

    /// <summary>Open island: every frame.</summary>
    void OnRender(object? sender, EventArgs e)
    {
        double now = _clock.Elapsed.TotalSeconds;
        double dt = Math.Min(now - _last, 0.1);
        _last = now;

        StepSnow(dt);
        UpdateGarland(now);

        foreach (var m in _modules)
            m.Tick(now);
    }

    /// <summary>Small island: 25 times a second, only while snow or the garland is on.</summary>
    void OnDecorTick(object? sender, EventArgs e)
    {
        double now = _clock.Elapsed.TotalSeconds;
        double dt = Math.Min(now - _last, 0.1);
        _last = now;

        StepSnow(dt);
        UpdateGarland(now);
    }

    void RestoreTaskbar()
    {
        try
        {
            if (_settings.HideTaskbar)
                Taskbar.Show(_settings.TaskbarWasAutoHide);
        }
        catch
        {
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _taskbarGuard.Stop();
        _idleTimer.Stop();
        _decorTimer.Stop();
        _openDelayTimer.Stop();
        _saveTimer.Stop();
        _settings.Save();
        CompositionTarget.Rendering -= OnRender;

        foreach (var m in _modules)
            m.Dispose();

        RestoreTaskbar();
        _bluetoothModule.Dispose();
        _tray.Dispose();

        base.OnClosed(e);
        Application.Current.Shutdown();
    }
}