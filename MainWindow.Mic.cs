using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using NAudio.CoreAudioApi;

namespace Snowland;

public partial class MainWindow
{
    static readonly Brush MicMutedBg =
        FrozenBrush(Color.FromArgb(0x38, 0xFF, 0x5A, 0x6A));

    static readonly Brush MicNormalBg =
        FrozenBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));

    static readonly Brush MicMutedStroke =
        FrozenBrush(Color.FromRgb(0xFF, 0x7A, 0x88));

    static readonly Brush MicNormalStroke =
        FrozenBrush(Color.FromRgb(0x9B, 0xA7, 0xB4));

    void MicBadge_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        ToggleMicrophoneMute();
    }

    void ToggleMicrophoneMute()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var mic = enumerator.GetDefaultAudioEndpoint(
                DataFlow.Capture,
                Role.Communications
            );

            bool nextMuted = !mic.AudioEndpointVolume.Mute;
            mic.AudioEndpointVolume.Mute = nextMuted;
            UpdateMicBadgeVisual(nextMuted);
        }
        catch
        {
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                using var mic = enumerator.GetDefaultAudioEndpoint(
                    DataFlow.Capture,
                    Role.Multimedia
                );

                bool nextMuted = !mic.AudioEndpointVolume.Mute;
                mic.AudioEndpointVolume.Mute = nextMuted;
                UpdateMicBadgeVisual(nextMuted);
            }
            catch
            {
            }
        }
    }

    public void RefreshMicrophoneMuteState()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var mic = enumerator.GetDefaultAudioEndpoint(
                DataFlow.Capture,
                Role.Communications
            );

            UpdateMicBadgeVisual(mic.AudioEndpointVolume.Mute);
        }
        catch
        {
        }
    }

    void UpdateMicBadgeVisual(bool isMuted)
    {
        MicBadge.Background = isMuted ? MicMutedBg : MicNormalBg;
        MicIcon.Stroke = isMuted ? MicMutedStroke : MicNormalStroke;
        MicBadge.ToolTip = isMuted
            ? "Мікрофон вимкнено (клік — увімкнути)"
            : "Мікрофон увімкнено (клік — вимкнути)";
    }
}
