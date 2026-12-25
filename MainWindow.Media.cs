using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NAudio.CoreAudioApi;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace Snowland;

public partial class MainWindow
{
    static readonly Geometry PlayGeo =
        Frozen("M6,3.5 L16.5,10 L6,16.5 Z");

    static readonly Geometry PauseGeo =
        Frozen("M5,4 H8.5 V16 H5 Z M11.5,4 H15 V16 H11.5 Z");

    static readonly Brush CoverFallbackBrush =
        FrozenBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));

    static Geometry Frozen(string data)
    {
        var g = Geometry.Parse(data);
        g.Freeze();
        return g;
    }

    static Brush FrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    GlobalSystemMediaTransportControlsSessionManager? _mediaManager;
    GlobalSystemMediaTransportControlsSession? _mediaSession;

    readonly DispatcherTimer _mediaTimer =
        new() { Interval = TimeSpan.FromMilliseconds(33) };

    MMDeviceEnumerator? _mmEnumerator;
    AudioMeterInformation? _audioMeter;

    string _mediaKey = "";

    double _smoothLevel = 0.15;
    double _phase;

    bool _isPlaying;

    double _lastKnownDuration;
    double _estimatedPos;

    double _lastManualSeekPos = -1;
    DateTime _manualSeekLockUntilUtc = DateTime.MinValue;

    DateTime _lastTickUtc = DateTime.UtcNow;
    DateTime _ignoreTimelineUntilUtc = DateTime.MinValue;

    bool _isScrubbing;
    double _scrubRatio;

    protected override void OnInitialized(EventArgs e)
    {
        base.OnInitialized(e);

        Loaded += async (_, _) =>
        {
            InitAudioMeter();
            _lastTickUtc = DateTime.UtcNow;

            _mediaTimer.Tick += (_, _) => UpdateTimelineAndWave();

            OpenContent.IsVisibleChanged += (_, _) =>
            {
                if (OpenContent.IsVisible)
                {
                    _lastTickUtc = DateTime.UtcNow;
                    InitAudioMeter();
                    _mediaTimer.Start();
                    Dispatcher.BeginInvoke(
                        new Action(UpdateTimelineAndWave),
                        DispatcherPriority.Render
                    );
                }
                else
                {
                    _mediaTimer.Stop();
                }
            };

            ShowNoMedia();
            await StartMediaAsync();
        };

        Closed += (_, _) =>
        {
            _mediaTimer.Stop();
            DetachSession();
            _audioMeter = null;
            _mmEnumerator?.Dispose();
            _mmEnumerator = null;
        };
    }

    void InitAudioMeter()
    {
        try
        {
            _mmEnumerator ??= new MMDeviceEnumerator();
            var device = _mmEnumerator.GetDefaultAudioEndpoint(
                DataFlow.Render,
                Role.Multimedia
            );
            _audioMeter = device.AudioMeterInformation;
        }
        catch
        {
            _audioMeter = null;
        }
    }

    double ReadAudioLevel()
    {
        if (!_isPlaying)
            return 0.0;

        try
        {
            if (_audioMeter == null)
                InitAudioMeter();

            float peak = _audioMeter?.MasterPeakValue ?? 0f;
            return Math.Clamp(peak, 0.0, 1.0);
        }
        catch
        {
            _audioMeter = null;
            return 0.2;
        }
    }

    async Task StartMediaAsync()
    {
        try
        {
            _mediaManager =
                await GlobalSystemMediaTransportControlsSessionManager
                    .RequestAsync();

            _mediaManager.CurrentSessionChanged += (_, _) =>
            {
                Dispatcher.BeginInvoke(new Action(AttachSession));
            };

            AttachSession();
        }
        catch
        {
            ShowNoMedia();
        }
    }

    void AttachSession()
    {
        DetachSession();

        _mediaSession = _mediaManager?.GetCurrentSession();

        if (_mediaSession != null)
        {
            _mediaSession.MediaPropertiesChanged += OnMediaPropsChanged;
            _mediaSession.PlaybackInfoChanged += OnMediaPlaybackChanged;
            _mediaSession.TimelinePropertiesChanged += OnMediaTimelineChanged;
        }

        _mediaKey = "";
        _estimatedPos = 0;
        _lastKnownDuration = 0;
        _lastManualSeekPos = -1;
        _manualSeekLockUntilUtc = DateTime.MinValue;
        _ignoreTimelineUntilUtc = DateTime.MinValue;
        _lastTickUtc = DateTime.UtcNow;

        _ = RefreshMediaAsync();
    }

    void DetachSession()
    {
        if (_mediaSession == null)
            return;

        try
        {
            _mediaSession.MediaPropertiesChanged -= OnMediaPropsChanged;
            _mediaSession.PlaybackInfoChanged -= OnMediaPlaybackChanged;
            _mediaSession.TimelinePropertiesChanged -= OnMediaTimelineChanged;
        }
        catch
        {
        }

        _mediaSession = null;
    }

    void OnMediaPropsChanged(
        GlobalSystemMediaTransportControlsSession session,
        MediaPropertiesChangedEventArgs args)
    {
        Dispatcher.BeginInvoke(new Action(() => _ = RefreshMediaAsync()));
    }

    void OnMediaPlaybackChanged(
        GlobalSystemMediaTransportControlsSession session,
        PlaybackInfoChangedEventArgs args)
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _lastTickUtc = DateTime.UtcNow;
            SyncTimelineFromSession();
            UpdateTimelineAndWave();
            _ = RefreshMediaAsync();
        }));
    }

    void OnMediaTimelineChanged(
        GlobalSystemMediaTransportControlsSession session,
        TimelinePropertiesChangedEventArgs args)
    {
        Dispatcher.BeginInvoke(new Action(SyncTimelineFromSession));
    }

    async Task RefreshMediaAsync()
    {
        var session = _mediaSession;

        if (session == null)
        {
            ShowNoMedia();
            return;
        }

        try
        {
            var props = await session.TryGetMediaPropertiesAsync();

            if (session != _mediaSession)
                return;

            var info = session.GetPlaybackInfo();

            string title = props.Title ?? "";
            string artist = props.Artist ?? "";

            MediaTitle.Text =
                string.IsNullOrWhiteSpace(title)
                    ? "Unknown track"
                    : title;

            MediaArtist.Text =
                string.IsNullOrWhiteSpace(artist)
                    ? "—"
                    : artist;

            string key =
                title + "|" + artist + "|" + props.AlbumTitle;

            if (key != _mediaKey)
            {
                _mediaKey = key;
                _lastKnownDuration = 0;
                _estimatedPos = 0;
                _lastManualSeekPos = -1;
                _manualSeekLockUntilUtc = DateTime.MinValue;
                _ignoreTimelineUntilUtc = DateTime.MinValue;

                MediaPos.Text = "0:00";
                MediaDur.Text = "0:00";

                await LoadCoverAsync(props.Thumbnail);

                if (session != _mediaSession)
                    return;
            }

            _isPlaying =
                info?.PlaybackStatus ==
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

            MediaPlayIcon.Data = _isPlaying ? PauseGeo : PlayGeo;
            SetMediaControls(true);

            SyncTimelineFromSession();
            UpdateTimelineAndWave();
        }
        catch
        {
            if (session == _mediaSession)
                ShowNoMedia();
        }
    }

    async Task LoadCoverAsync(IRandomAccessStreamReference? thumbnail)
    {
        if (thumbnail == null)
        {
            SetCover(null);
            return;
        }

        try
        {
            using var ras = await thumbnail.OpenReadAsync();
            using var ms = new MemoryStream();
            await ras.AsStreamForRead().CopyToAsync(ms);
            ms.Position = 0;

            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 120;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();

            SetCover(bmp);
        }
        catch
        {
            SetCover(null);
        }
    }

    void SetCover(BitmapSource? bitmap)
    {
        if (bitmap == null)
        {
            CoverArt.Background = CoverFallbackBrush;
            CoverGlyph.Visibility = Visibility.Visible;
        }
        else
        {
            CoverArt.Background = new ImageBrush(bitmap)
            {
                Stretch = Stretch.UniformToFill
            };
            CoverGlyph.Visibility = Visibility.Collapsed;
        }
    }

    void ShowNoMedia()
    {
        _mediaKey = "";
        _isPlaying = false;
        _smoothLevel = 0;
        _phase = 0;
        _lastKnownDuration = 0;
        _estimatedPos = 0;
        _lastManualSeekPos = -1;
        _manualSeekLockUntilUtc = DateTime.MinValue;
        _isScrubbing = false;

        MediaTitle.Text = "Nothing playing";
        MediaArtist.Text = "Start a track and it shows up here";
        SetCover(null);

        MediaPlayIcon.Data = PlayGeo;
        SetMediaControls(false);

        MediaPos.Text = "0:00";
        MediaDur.Text = "0:00";

        RenderEqualizerWave(0, 0);
    }

    void SetMediaControls(bool enabled)
    {
        MediaPrevBtn.IsEnabled = enabled;
        MediaPlayBtn.IsEnabled = enabled;
        MediaNextBtn.IsEnabled = enabled;
    }

    (double Position, double Duration) GetTimelineValues(
        GlobalSystemMediaTransportControlsSession session)
    {
        var timeline = session.GetTimelineProperties();

        double start = timeline.StartTime.TotalSeconds;
        double end = timeline.EndTime.TotalSeconds;

        double duration = Math.Max(0, end - start);
        double position = Math.Max(0, timeline.Position.TotalSeconds - start);

        if (duration > 0)
            position = Math.Clamp(position, 0, duration);

        return (position, duration);
    }

    bool ShouldIgnoreReportedPosition(double reported, bool playing, DateTime nowUtc)
    {
        if (nowUtc < _ignoreTimelineUntilUtc)
            return true;

        if (_estimatedPos > 3.0 && reported < 0.5)
            return true;

        if (nowUtc < _manualSeekLockUntilUtc && _lastManualSeekPos >= 0)
        {
            // Якщо плеєр вже підтвердив позицію близько до точки перемотування — знімаємо блок
            if (Math.Abs(reported - _lastManualSeekPos) <= 2.5)
                _manualSeekLockUntilUtc = DateTime.MinValue;
            else if (reported < _estimatedPos - 2.0)
                return true;
        }

        return false;
    }

    void SyncTimelineFromSession()
    {
        var session = _mediaSession;

        if (session == null)
            return;

        try
        {
            var nowUtc = DateTime.UtcNow;
            var info = session.GetPlaybackInfo();
            var timeline = session.GetTimelineProperties();

            bool playing =
                info?.PlaybackStatus ==
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

            var (reported, duration) = GetTimelineValues(session);

            if (duration >= 1)
                _lastKnownDuration = duration;

            if (!_isScrubbing && !ShouldIgnoreReportedPosition(reported, playing, nowUtc))
            {
                if (playing && timeline.LastUpdatedTime.Year > 1970)
                {
                    double delta =
                        (DateTimeOffset.Now - timeline.LastUpdatedTime)
                        .TotalSeconds;

                    if (delta is > 0 and < 60)
                    {
                        reported += delta * (info?.PlaybackRate ?? 1.0);
                    }
                }

                if (_lastKnownDuration >= 1)
                    reported = Math.Clamp(reported, 0, _lastKnownDuration);

                if (reported > 0.05 || !playing)
                    _estimatedPos = reported;
            }
        }
        catch
        {
        }
    }

    void UpdateTimelineAndWave()
    {
        if (!OpenContent.IsVisible)
            return;

        var nowUtc = DateTime.UtcNow;

        double frameDt = Math.Clamp(
            (nowUtc - _lastTickUtc).TotalSeconds,
            0.0,
            0.2
        );

        _lastTickUtc = nowUtc;

        double ratio = 0;
        var session = _mediaSession;

        if (session != null)
        {
            try
            {
                var info = session.GetPlaybackInfo();
                _isPlaying =
                    info?.PlaybackStatus ==
                    GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

                MediaPlayIcon.Data = _isPlaying ? PauseGeo : PlayGeo;

                var timeline = session.GetTimelineProperties();
                var (reported, duration) = GetTimelineValues(session);

                if (duration >= 1)
                    _lastKnownDuration = duration;

                if (!_isScrubbing && !ShouldIgnoreReportedPosition(reported, _isPlaying, nowUtc))
                {
                    if (_isPlaying && timeline.LastUpdatedTime.Year > 1970)
                    {
                        double delta =
                            (DateTimeOffset.Now -
                             timeline.LastUpdatedTime).TotalSeconds;

                        if (delta is > 0 and < 60)
                        {
                            reported +=
                                delta * (info?.PlaybackRate ?? 1.0);
                        }
                    }

                    if (_lastKnownDuration >= 1)
                        reported = Math.Clamp(reported, 0, _lastKnownDuration);

                    if (Math.Abs(reported - _estimatedPos) > 1.5 || (!_isPlaying && reported > 0.05))
                        _estimatedPos = reported;
                }

                if (_isPlaying && !_isScrubbing)
                {
                    _estimatedPos += frameDt * (info?.PlaybackRate ?? 1.0);
                }

                double effectiveDuration = _lastKnownDuration >= 1
                    ? _lastKnownDuration
                    : Math.Max(180.0, _estimatedPos + 20.0);

                _estimatedPos = Math.Clamp(_estimatedPos, 0, effectiveDuration);
                ratio = effectiveDuration > 0 ? _estimatedPos / effectiveDuration : 0;

                if (!_isScrubbing)
                {
                    MediaPos.Text = FormatTime(_estimatedPos);
                    MediaDur.Text = _lastKnownDuration >= 1
                        ? FormatTime(_lastKnownDuration)
                        : "--:--";
                }
            }
            catch
            {
            }
        }

        double targetLevel = ReadAudioLevel();
        double smoothing = targetLevel > _smoothLevel ? 0.28 : 0.10;
        _smoothLevel += (targetLevel - _smoothLevel) * smoothing;

        if (_isPlaying)
            _phase += 0.14 + _smoothLevel * 0.22;

        RenderEqualizerWave(
            _isScrubbing ? _scrubRatio : ratio,
            _smoothLevel
        );
    }

    void RenderEqualizerWave(double ratio, double level)
    {
        double width = WaveContainer.ActualWidth;
        double height = WaveContainer.ActualHeight;

        if (width <= 2 || height <= 2)
            return;

        ratio = Math.Clamp(ratio, 0, 1);
        level = Math.Clamp(level, 0, 1);

        double midY = height / 2.0;

        double amp = _isPlaying
            ? 1.5 + level * Math.Min(5.2, height * 0.38)
            : 0.6;

        double splitX = width * ratio;

        WaveRemaining.Data = BuildEqGeometry(0, width, midY, amp, _phase, level);
        WavePlayed.Data = splitX > 1.0
            ? BuildEqGeometry(0, splitX, midY, amp, _phase, level)
            : Geometry.Empty;
    }

    static Geometry BuildEqGeometry(
        double startX,
        double endX,
        double midY,
        double amp,
        double phase,
        double level)
    {
        if (endX <= startX + 0.5)
            return Geometry.Empty;

        const double step = 3.0;
        double f1 = 0.16;
        double f2 = 0.37;
        double mod = 0.65 + 0.35 * level;

        double EvalY(double x)
        {
            double envelope = 0.7 + 0.3 * Math.Sin(x * 0.045 - phase * 0.5);
            double wave =
                Math.Sin(x * f1 - phase) * 0.72 +
                Math.Sin(x * f2 + phase * 1.3) * 0.28 * mod;

            return midY + wave * envelope * amp;
        }

        var figure = new PathFigure
        {
            StartPoint = new Point(startX, EvalY(startX)),
            IsClosed = false,
            IsFilled = false
        };

        for (double x = startX + step; x <= endX; x += step)
        {
            figure.Segments.Add(new LineSegment(new Point(x, EvalY(x)), true));
        }

        figure.Segments.Add(new LineSegment(new Point(endX, EvalY(endX)), true));

        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        return geometry;
    }

    static string FormatTime(double seconds)
    {
        var time = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return time.TotalHours >= 1
            ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}"
            : $"{time.Minutes}:{time.Seconds:00}";
    }

    void WaveContainer_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width > 1)
            UpdateTimelineAndWave();
    }

    void WaveContainer_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_mediaSession == null || WaveContainer.ActualWidth <= 1)
            return;

        _isScrubbing = true;
        WaveContainer.CaptureMouse();
        _scrubRatio = CalcRatioFromMouse(e);
        UpdateScrubPreview();
    }

    void WaveContainer_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isScrubbing || WaveContainer.ActualWidth <= 1)
            return;

        _scrubRatio = CalcRatioFromMouse(e);
        UpdateScrubPreview();
    }

    async void WaveContainer_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isScrubbing)
            return;

        _isScrubbing = false;
        _scrubRatio = CalcRatioFromMouse(e);
        WaveContainer.ReleaseMouseCapture();

        double total = _lastKnownDuration > 1
            ? _lastKnownDuration
            : Math.Max(180.0, _estimatedPos + 20.0);

        var session = _mediaSession;

        if (total <= 1 || session == null)
            return;

        double targetSec = _scrubRatio * total;
        _estimatedPos = targetSec;
        _lastManualSeekPos = targetSec;
        _ignoreTimelineUntilUtc = DateTime.UtcNow.AddMilliseconds(2000);
        _manualSeekLockUntilUtc = DateTime.UtcNow.AddSeconds(6);

        MediaPos.Text = FormatTime(_estimatedPos);
        RenderEqualizerWave(_scrubRatio, _smoothLevel);

        try
        {
            var timeline = session.GetTimelineProperties();
            long ticks = (long)(
                (targetSec + timeline.StartTime.TotalSeconds) *
                TimeSpan.TicksPerSecond
            );

            await session.TryChangePlaybackPositionAsync(ticks);
        }
        catch
        {
        }
    }

    double CalcRatioFromMouse(MouseEventArgs e)
    {
        double x = e.GetPosition(WaveContainer).X;
        return Math.Clamp(
            x / Math.Max(1.0, WaveContainer.ActualWidth),
            0.0,
            1.0
        );
    }

    void UpdateScrubPreview()
    {
        double total = _lastKnownDuration > 1
            ? _lastKnownDuration
            : Math.Max(180.0, _estimatedPos + 20.0);

        MediaPos.Text = FormatTime(_scrubRatio * total);
        RenderEqualizerWave(_scrubRatio, _smoothLevel);
    }

    async void MediaPrev_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_mediaSession != null)
                await _mediaSession.TrySkipPreviousAsync();
        }
        catch
        {
        }
    }

    async void MediaPlay_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_mediaSession != null)
                await _mediaSession.TryTogglePlayPauseAsync();
        }
        catch
        {
        }
    }

    async void MediaNext_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_mediaSession != null)
                await _mediaSession.TrySkipNextAsync();
        }
        catch
        {
        }
    }
}