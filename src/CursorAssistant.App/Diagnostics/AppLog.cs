using System.IO;
using System.Diagnostics;
using System.Globalization;

namespace CursorAssistant.App.Diagnostics;

/// <summary>
/// Plain diagnostic log for troubleshooting. Security events go to the audit log instead. Never log
/// secrets, typed text, or file contents here.
/// </summary>
internal static class AppLog
{
    private const long MaxBytes = 2 * 1024 * 1024;
    private static readonly object Gate = new();
    private static string? s_path;

    public static void Initialize(string directory)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "app.log");
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length > MaxBytes)
            {
                File.Move(path, Path.Combine(directory, "app.previous.log"), overwrite: true);
            }
        }
        catch (IOException)
        {
        }

        s_path = path;
    }

    public static void Info(string message) => Write("INFO", message);

    public static void Warn(string message) => Write("WARN", message);

    public static void Error(string message, Exception? exception = null) =>
        Write("ERROR", exception is null ? message : $"{message}: {exception}");

    private static void Write(string level, string message)
    {
        string line = $"{DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture)} [{level}] {message}";
        Debug.WriteLine(line);
        if (s_path is null)
        {
            return;
        }

        lock (Gate)
        {
            try
            {
                File.AppendAllText(s_path, line + Environment.NewLine);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
