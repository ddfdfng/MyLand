namespace Snowland.Modules;

public interface IIslandModule : IDisposable
{
    string Name { get; }
    bool IsEnabled { get; set; }
    void OnIslandOpened();
    void OnIslandClosed();
    void Tick(double elapsedSeconds);
}