namespace HeartLink.Hub;

/// <summary>Small append-only log in %APPDATA%\HeartLink\heartlink.log (rotated at 1 MB).</summary>
public static class Log
{
    static readonly object Lock = new();
    public static string FilePath => Path.Combine(AppConfig.Folder, "heartlink.log");

    public static void Write(string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {message}";
        System.Diagnostics.Debug.WriteLine(line);
        lock (Lock)
        {
            try
            {
                Directory.CreateDirectory(AppConfig.Folder);
                var fi = new FileInfo(FilePath);
                if (fi.Exists && fi.Length > 1_000_000) File.Move(FilePath, FilePath + ".old", overwrite: true);
                File.AppendAllText(FilePath, line + Environment.NewLine);
            }
            catch { /* logging must never crash the app */ }
        }
    }
}
