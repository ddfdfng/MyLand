using System.Windows.Controls;

namespace Snowland.Modules;

public sealed class ClockModule(TextBlock targetText) : IIslandModule
{
    int _lastSecond = -1;

    public string Name => "Clock";
    public bool IsEnabled { get; set; } = true;

    public void OnIslandOpened()
    {
        _lastSecond = -1; // змусити оновити час одразу при відкритті
        UpdateIfNeeded();
    }

    public void OnIslandClosed() { }

    public void Tick(double elapsedSeconds)
    {
        if (!IsEnabled) return;
        UpdateIfNeeded();
    }

    void UpdateIfNeeded()
    {
        int sec = DateTime.Now.Second;
        if (sec == _lastSecond) return;

        _lastSecond = sec;
        targetText.Text = DateTime.Now.ToString("HH:mm:ss");
    }

    public void Dispose() { }
}