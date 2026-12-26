using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Snowland;

/// <summary>
/// The "Settings" tab: four small pages (look, winter, island, system) instead of one long list.
/// Every change is applied at once and saved a moment later.
/// </summary>
public partial class MainWindow
{
    sealed record ThemePreset(string Name, string Bg, string Accent);

    static readonly ThemePreset[] ThemePresets =
    [
        new("Північ",     "#0C0E12", "#7CC8FF"),
        new("Лід",        "#0F2233", "#8FE3FF"),
        new("Сяйво",      "#0A1F1D", "#4ADE9A"),
        new("Фіалка",     "#171028", "#B197FC"),
        new("Журавлина",  "#240E16", "#FF6B8A"),
        new("Бурштин",    "#211708", "#FFB547"),
        new("Графіт",     "#17191E", "#E6EDF3"),
    ];

    static readonly (string Name, string Hex)[] AccentColors =
    [
        ("Блакитний", "#7CC8FF"),
        ("М’ятний",   "#4ADE9A"),
        ("Фіалковий", "#B197FC"),
        ("Рожевий",   "#FF6B8A"),
        ("Бурштин",   "#FFB547"),
        ("Корал",     "#FF7A59"),
        ("Лимонний",  "#E8F36B"),
        ("Білий",     "#F0F6FC"),
    ];

    bool _uiLoading;
    string _settingsPage = "Look";

    readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    readonly DispatcherTimer _openDelayTimer = new();

    /// <summary>A duration in ms, shortened or stretched by the "animation speed" setting.</summary>
    TimeSpan Dur(double ms) => TimeSpan.FromMilliseconds(ms / Math.Clamp(_settings.AnimSpeed, 0.4, 3.0));

    static Color ParseColorOr(string? hex, Color fallback)
    {
        try { return (Color)ColorConverter.ConvertFromString(hex ?? ""); }
        catch { return fallback; }
    }

    static bool SameHex(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    void ScheduleSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    // ---------------------------------------------------------------- start

    void InitSettingsUi()
    {
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            _settings.Save();
        };

        _openDelayTimer.Tick += (_, _) =>
        {
            _openDelayTimer.Stop();
            if (Island.IsMouseOver)
                SetOpen(true);
        };

        BuildSwatches();
        SyncSettingsUi();
        SelectSettingsPage("Look");
    }

    // ---------------------------------------------------------------- applying the look

    /// <summary>Background, accent and border colours, from the saved settings.</summary>
    void ApplyAppearance()
    {
        var bg = ParseColorOr(_settings.IslandThemeHex, Color.FromRgb(0x0C, 0x0E, 0x12));
        var accent = ParseColorOr(_settings.AccentHex, Color.FromRgb(0x7C, 0xC8, 0xFF));

        IslandBgBrush.Color = bg;
        IslandBgBrush.Opacity = Math.Clamp(_settings.IslandOpacity, 0.4, 1.0);

        var accentBrush = new SolidColorBrush(accent);
        accentBrush.Freeze();
        Resources["AccentBrush"] = accentBrush;

        // a thin ring in the accent colour instead of the old grey one
        var ring = new SolidColorBrush(Color.FromArgb(0x4A, accent.R, accent.G, accent.B));
        ring.Freeze();
        Island.BorderBrush = ring;

        WavePlayed.Stroke = accentBrush;

        ApplyIslandShape();
    }

    /// <summary>Corner radius follows the setting but never exceeds half the current height (a pill when small).</summary>
    void ApplyIslandShape()
    {
        double radius = Math.Min(_settings.CornerRadius, Math.Max(2, Island.ActualHeight / 2));

        if (Math.Abs(Island.CornerRadius.TopLeft - radius) > 0.01)
            Island.CornerRadius = new CornerRadius(radius);

        Island.Clip = new RectangleGeometry(
            new Rect(0, 0, Island.ActualWidth, Island.ActualHeight),
            radius,
            radius
        );
    }

    void ApplyPosition()
    {
        Left = (SystemParameters.PrimaryScreenWidth - Width) / 2;

        if (!_fullscreenActive)
            Top = _settings.TopOffset;
    }

    void ApplyCompactWidth()
    {
        if (!_open && !_fullscreenActive && !_copyToastActive)
        {
            Island.BeginAnimation(WidthProperty, null);
            Island.Width = _headphonesConnected ? HeadphonesCompactW : CompactW;
        }

        ApplyClockPosition(animate: false);
    }

    void ApplyCompactDate() =>
        CompactDate.Visibility = _settings.ShowCompactDate ? Visibility.Visible : Visibility.Collapsed;

    // ---------------------------------------------------------------- swatches

    Button MakeSwatch(Color fill, Color? dot, string tip)
    {
        var btn = new Button
        {
            Style = (Style)FindResource("SwatchBtn"),
            Background = new SolidColorBrush(fill),
            ToolTip = tip,
        };

        if (dot is Color d)
            btn.Content = new Ellipse { Width = 8, Height = 8, Fill = new SolidColorBrush(d) };

        return btn;
    }

    void BuildSwatches()
    {
        ThemeSwatchPanel.Children.Clear();
        AccentSwatchPanel.Children.Clear();

        foreach (var preset in ThemePresets)
        {
            var btn = MakeSwatch(
                ParseColorOr(preset.Bg, Colors.Black),
                ParseColorOr(preset.Accent, Colors.White),
                preset.Name
            );
            btn.Tag = preset;
            btn.Click += (_, _) => ApplyPreset(preset);
            ThemeSwatchPanel.Children.Add(btn);
        }

        foreach (var (name, hex) in AccentColors)
        {
            var btn = MakeSwatch(ParseColorOr(hex, Colors.White), null, name);
            btn.Tag = hex;
            btn.Click += (_, _) => ApplyAccent(hex);
            AccentSwatchPanel.Children.Add(btn);
        }

        UpdateSwatchSelection();
    }

    void ApplyPreset(ThemePreset preset)
    {
        _settings.IslandThemeHex = preset.Bg;
        _settings.AccentHex = preset.Accent;
        ApplyAppearance();
        UpdateSwatchSelection();
        ScheduleSave();
    }

    void ApplyAccent(string hex)
    {
        _settings.AccentHex = hex;
        ApplyAppearance();
        UpdateSwatchSelection();
        ScheduleSave();
    }

    void UpdateSwatchSelection()
    {
        var on = new SolidColorBrush(Color.FromRgb(0xF0, 0xF6, 0xFC));
        var off = new SolidColorBrush(Color.FromRgb(0x3A, 0x46, 0x54));

        foreach (var b in ThemeSwatchPanel.Children.OfType<Button>())
        {
            bool selected = b.Tag is ThemePreset t
                && SameHex(t.Bg, _settings.IslandThemeHex)
                && SameHex(t.Accent, _settings.AccentHex);
            b.BorderBrush = selected ? on : off;
        }

        foreach (var b in AccentSwatchPanel.Children.OfType<Button>())
            b.BorderBrush = b.Tag is string hex && SameHex(hex, _settings.AccentHex) ? on : off;
    }

    // ---------------------------------------------------------------- pages

    void SettingsNav_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string page)
            SelectSettingsPage(page);
    }

    void SelectSettingsPage(string page)
    {
        _settingsPage = page is "Winter" or "Island" or "System" ? page : "Look";

        SetPageLook.Visibility = _settingsPage == "Look" ? Visibility.Visible : Visibility.Collapsed;
        SetPageWinter.Visibility = _settingsPage == "Winter" ? Visibility.Visible : Visibility.Collapsed;
        SetPageIsland.Visibility = _settingsPage == "Island" ? Visibility.Visible : Visibility.Collapsed;
        SetPageSystem.Visibility = _settingsPage == "System" ? Visibility.Visible : Visibility.Collapsed;

        MarkNav(SetNavLook, "Look");
        MarkNav(SetNavWinter, "Winter");
        MarkNav(SetNavIsland, "Island");
        MarkNav(SetNavSystem, "System");
    }

    void MarkNav(Button btn, string page)
    {
        bool active = _settingsPage == page;
        btn.Background = active
            ? new SolidColorBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF))
            : Brushes.Transparent;
        btn.Foreground = new SolidColorBrush(
            active ? Color.FromRgb(0xF0, 0xF6, 0xFC) : Color.FromRgb(0x9B, 0xA7, 0xB4)
        );
    }

    // ---------------------------------------------------------------- controls -> settings

    /// <summary>Puts the saved values into every slider and switch (without reacting to the change).</summary>
    void SyncSettingsUi()
    {
        _uiLoading = true;
        try
        {
            SwSnow.IsChecked = _settings.SnowEnabled;
            SwSnowCompact.IsChecked = _settings.SnowOnCompact;
            SwBlizzard.IsChecked = _settings.Blizzard;
            SwGarland.IsChecked = _settings.HolidayMode;

            SwAutostart.IsChecked = StartupHelper.IsEnabled();
            SwTaskbar.IsChecked = _settings.HideTaskbar;
            SwStats.IsChecked = _settings.ShowSystemStats;
            SwDate.IsChecked = _settings.ShowCompactDate;
            SwFullscreen.IsChecked = _settings.FullscreenStrip;
            SwCopyToast.IsChecked = _settings.CopyToast;

            SlOpacity.Value = _settings.IslandOpacity;
            SlRadius.Value = _settings.CornerRadius;
            SlSnowCount.Value = _settings.SnowDensity;
            SlSnowSpeed.Value = _settings.SnowSpeed;
            SlSnowSize.Value = _settings.SnowSize;
            SlCompactWidth.Value = _settings.CompactWidth;
            SlTopOffset.Value = _settings.TopOffset;
            SlOpenDelay.Value = _settings.OpenDelayMs;
            SlAnimSpeed.Value = _settings.AnimSpeed;

            UpdateSliderTexts();
        }
        finally
        {
            _uiLoading = false;
        }
    }

    void UpdateSliderTexts()
    {
        ValOpacity.Text = $"{(int)Math.Round(_settings.IslandOpacity * 100)}%";
        ValRadius.Text = $"{(int)Math.Round(_settings.CornerRadius)} px";
        ValSnowCount.Text = $"{_settings.SnowDensity}";
        ValSnowSpeed.Text = $"{_settings.SnowSpeed:0.0}×";
        ValSnowSize.Text = $"{_settings.SnowSize:0.0}×";
        ValCompactWidth.Text = $"{(int)Math.Round(_settings.CompactWidth)} px";
        ValTopOffset.Text = $"{(int)Math.Round(_settings.TopOffset)} px";
        ValOpenDelay.Text = _settings.OpenDelayMs <= 0 ? "миттєво" : $"{_settings.OpenDelayMs} мс";
        ValAnimSpeed.Text = $"{_settings.AnimSpeed:0.0}×";
    }

    void SettingsSlider_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_uiLoading || !IsLoaded)
            return;

        if (sender is not Slider slider || slider.Tag is not string key)
            return;

        double v = e.NewValue;

        switch (key)
        {
            case "Opacity":
                _settings.IslandOpacity = Math.Round(v, 2);
                IslandBgBrush.Opacity = _settings.IslandOpacity;
                break;

            case "Radius":
                _settings.CornerRadius = Math.Round(v);
                ApplyIslandShape();
                break;

            case "SnowCount":
                _settings.SnowDensity = (int)Math.Round(v);
                ApplyDecorState();
                break;

            case "SnowSpeed":
                _settings.SnowSpeed = Math.Round(v, 1);
                break;

            case "SnowSize":
                _settings.SnowSize = Math.Round(v, 1);
                ApplyDecorState();
                break;

            case "CompactWidth":
                _settings.CompactWidth = Math.Round(v);
                ApplyCompactWidth();
                break;

            case "TopOffset":
                _settings.TopOffset = Math.Round(v);
                ApplyPosition();
                break;

            case "OpenDelay":
                _settings.OpenDelayMs = (int)Math.Round(v / 10) * 10;
                break;

            case "AnimSpeed":
                _settings.AnimSpeed = Math.Round(v, 1);
                break;
        }

        UpdateSliderTexts();
        ScheduleSave();
    }

    void SettingsSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton toggle || toggle.Tag is not string key)
            return;

        bool on = toggle.IsChecked == true;

        switch (key)
        {
            case "Snow":
                _settings.SnowEnabled = on;
                ApplyDecorState();
                break;

            case "SnowCompact":
                _settings.SnowOnCompact = on;
                ApplyDecorState();
                break;

            case "Blizzard":
                _settings.Blizzard = on;
                break;

            case "Date":
                _settings.ShowCompactDate = on;
                ApplyCompactDate();
                break;

            case "Fullscreen":
                _settings.FullscreenStrip = on;
                break;

            case "CopyToast":
                _settings.CopyToast = on;
                if (!on)
                    HideCopyToast();
                break;

            // these four already save themselves and refresh the tray menu
            case "Garland":
                SetHolidayMode(on);
                return;

            case "Stats":
                SetSystemStatsMode(on);
                return;

            case "Taskbar":
                SetTaskbarHidden(on);
                return;

            case "Autostart":
                StartupHelper.SetEnabled(on);
                SyncTray();
                return;
        }

        ScheduleSave();
    }

    void ResetAppearance_Click(object sender, RoutedEventArgs e)
    {
        _settings.ResetAppearance();

        ApplyAppearance();
        ApplyPosition();
        ApplyCompactWidth();
        ApplyCompactDate();
        ApplyDecorState();
        ApplySystemStatsMode();

        SyncTray();
        UpdateSwatchSelection();
        _settings.Save();
    }

    void ExitApp_Click(object sender, RoutedEventArgs e) => Close();
}
