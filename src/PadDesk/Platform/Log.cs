using Microsoft.Win32;

namespace PadDesk;

internal static class Log
{
    // A private, process-local override lets the release smoke test use its own settings and log.
    public static readonly string DirectoryName = Environment.GetEnvironmentVariable("PADDESK_DATA_HOME") is string home
        && Path.IsPathFullyQualified(home) ? home : Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData), "PadDesk");
    public static bool Verbose { get; set; }
    static readonly object Guard = new();
    public static void Info(string message) { if (Verbose) Write("INFO", message); }
    public static void Error(string message, Exception? ex = null) =>
        Write("ERROR", message + (ex == null ? "" : " | " + ex.GetType().Name + ": " + ex.Message + "\n" + ex.StackTrace));
    static void Write(string level, string message)
    {
        try
        {
            lock (Guard)
            {
                Directory.CreateDirectory(DirectoryName);
                string file = Path.Combine(DirectoryName, "PadDesk.log");
                if (File.Exists(file) && new FileInfo(file).Length > 1_048_576)
                    File.Move(file, file + ".old", true);
                File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {message}\n");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

internal static class Startup
{
    internal const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public static string Command => $"\"{Environment.ProcessPath}\" --startup";
    public static bool Enabled
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);
                return string.Equals(key?.GetValue("PadDesk") as string, Command, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception e) { Log.Error("读取启动项失败", e); return false; }
        }
        set
        {
            if (value && Command.Length > 260) throw new IOException("自启动路径过长，请将程序放到较短的路径。");
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) key.SetValue("PadDesk", Command);
            else key.DeleteValue("PadDesk", false);
        }
    }
}
