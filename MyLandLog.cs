using System.IO;

namespace Snowland;

/// <summary>
/// A quiet log in %AppData%\MyLand\log.txt. An island that starts with Windows must never greet you
/// with an error window: problems go here instead.
/// </summary>
internal static class MyLandLog
{
    static readonly object Gate = new();

    public static string Dir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MyLand");

    public static string FilePath => Path.Combine(Dir, "log.txt");

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Dir);

                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > 512 * 1024)
                    File.Move(FilePath, FilePath + ".old", overwrite: true);

                File.AppendAllText(
                    FilePath,
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}{Environment.NewLine}"
                );
            }
        }
        catch
        {
            // a log must never be the reason for a crash
        }
    }
}
