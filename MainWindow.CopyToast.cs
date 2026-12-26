using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Snowland.Modules;

namespace Snowland;

/// <summary>
/// When something is copied, the small island shows it for a moment: the clock and battery scroll up and out,
/// the copied text (or a preview of a screenshot) scrolls up into their place, and a few seconds later the
/// clock scrolls up back again. It never shows while the island is open or in a game or video.
/// </summary>
public partial class MainWindow
{
    /// <summary>How far the two layers travel (a bit more than the island's half height).</summary>
    const double ToastTravel = 36;

    bool _copyToastActive;

    readonly DispatcherTimer _copyToastTimer = new();

    /// <summary>The island widens a little while the strip is showing, to leave room for the text.</summary>
    double ToastWidth =>
        Math.Clamp((_headphonesConnected ? HeadphonesCompactW : CompactW) + 64, 232, 290);

    void InitCopyToast()
    {
        _copyToastTimer.Tick += (_, _) => HideCopyToast();
    }

    void OnClipboardCaptured(ClipboardItem item)
    {
        // while the island is open you can see the clipboard tab; in a game or video nothing may appear
        if (!_settings.CopyToast || _open || _fullscreenActive || !IsLoaded)
            return;

        ShowCopyToast(item);
    }

    // ---------------------------------------------------------------- what the strip says

    static string OneLine(string text) => string.Join(" ", text.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)).Trim();

    /// <summary>
    /// A single "word" that mixes letters, digits and symbols looks like a password. It is kept in the history
    /// like everything else, but it is not read out loud on the screen: the strip shows dots instead.
    /// </summary>
    static bool LooksSensitive(string text)
    {
        if (text.Length < 8 || text.Length > 80)
            return false;

        if (text.Any(char.IsWhiteSpace) || text.Contains('\\') || text.Contains('/'))
            return false;   // sentences, paths and links are shown

        int classes = 0;
        if (text.Any(char.IsLower)) classes++;
        if (text.Any(char.IsUpper)) classes++;
        if (text.Any(char.IsDigit)) classes++;
        if (text.Any(c => !char.IsLetterOrDigit(c))) classes++;

        return classes >= 3;
    }

    void FillCopyToast(ClipboardItem item)
    {
        if (item.IsImage)
        {
            ToastImage.Source = item.Thumbnail;
            ToastImage.Visibility = Visibility.Visible;
            ToastGlyph.Visibility = Visibility.Collapsed;
            ToastIconHost.Width = 42;
            ToastTitle.Text = "Скопійовано · зображення";
            ToastText.Text = $"{item.PixelWidth}×{item.PixelHeight}";
            return;
        }

        ToastImage.Source = null;
        ToastImage.Visibility = Visibility.Collapsed;
        ToastGlyph.Visibility = Visibility.Visible;
        ToastIconHost.Width = 26;

        if (LooksSensitive(item.Text))
        {
            ToastTitle.Text = "Скопійовано · приховано";
            ToastText.Text = "••••••••";
        }
        else
        {
            ToastTitle.Text = item.IsUrl ? "Скопійовано · посилання" : "Скопійовано";
            ToastText.Text = OneLine(item.Preview);
        }
    }

    // ---------------------------------------------------------------- show

    void ShowCopyToast(ClipboardItem item)
    {
        FillCopyToast(item);

        _copyToastTimer.Stop();
        _copyToastTimer.Interval = TimeSpan.FromMilliseconds(item.IsImage ? 3200 : 2600);
        _copyToastTimer.Start();

        if (_copyToastActive)
        {
            // another copy while the strip is still up: the new text just fades in over the old one
            CopyToastContent.BeginAnimation(OpacityProperty, new DoubleAnimation(0.2, 1, Dur(200)));
            return;
        }

        _copyToastActive = true;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var dur = Dur(360);

        CopyToastContent.Visibility = Visibility.Visible;

        // everything moves up: the clock leaves through the top, the copied text rises from below
        CompactSlide.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(0, -ToastTravel, dur) { EasingFunction = ease });
        CompactContent.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, dur));

        ToastSlide.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(ToastTravel, 0, dur) { EasingFunction = ease });
        CopyToastContent.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, dur));

        Island.BeginAnimation(WidthProperty,
            new DoubleAnimation(ToastWidth, dur) { EasingFunction = ease });
    }

    // ---------------------------------------------------------------- hide

    /// <summary>The strip leaves through the top and the clock rises back into place from below.</summary>
    void HideCopyToast()
    {
        _copyToastTimer.Stop();

        if (!_copyToastActive)
            return;

        _copyToastActive = false;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var dur = Dur(360);

        ToastSlide.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(0, -ToastTravel, dur) { EasingFunction = ease });

        var fadeOut = new DoubleAnimation(1, 0, dur);
        fadeOut.Completed += (_, _) =>
        {
            // a new copy may have started meanwhile: then the strip stays
            if (!_copyToastActive)
                ResetCopyToastVisuals();
        };
        CopyToastContent.BeginAnimation(OpacityProperty, fadeOut);

        CompactSlide.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(ToastTravel, 0, dur) { EasingFunction = ease });
        CompactContent.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, dur));

        if (!_open && !_fullscreenActive)
        {
            Island.BeginAnimation(WidthProperty,
                new DoubleAnimation(_headphonesConnected ? HeadphonesCompactW : CompactW, dur) { EasingFunction = ease });
        }
    }

    /// <summary>At once, without animation: the island is opening or a game started. The width is left to the caller.</summary>
    void CancelCopyToast()
    {
        _copyToastTimer.Stop();
        _copyToastActive = false;

        CompactSlide.BeginAnimation(TranslateTransform.YProperty, null);
        CompactSlide.Y = 0;
        CompactContent.BeginAnimation(OpacityProperty, null);
        CompactContent.Opacity = 1;

        ResetCopyToastVisuals();
    }

    void ResetCopyToastVisuals()
    {
        ToastSlide.BeginAnimation(TranslateTransform.YProperty, null);
        ToastSlide.Y = ToastTravel;
        CopyToastContent.BeginAnimation(OpacityProperty, null);
        CopyToastContent.Opacity = 0;
        CopyToastContent.Visibility = Visibility.Collapsed;
    }
}
