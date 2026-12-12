using System.Text.Json;

namespace pondex.Utility;

internal readonly record struct UiFontPreference(string Family, int Points)
{
    internal const int Minimum = 8;
    internal const int Maximum = 12;
    internal static UiFontPreference Default => new("Meiryo UI", 10);
}

internal sealed class UiPreferences(string directory)
{
    private readonly object _headerSync = new();
    private int? _nextHeaderHeight;
    private long _headerVersion;
    private Task? _headerWrite;

    internal Task PendingHeaderWrite
    {
        get { lock (_headerSync) { return _headerWrite ?? Task.CompletedTask; } }
    }

    internal void QueueHeaderHeight(int? value, Action<Exception> onFailure)
    {
        lock (_headerSync)
        {
            _nextHeaderHeight = value;
            _headerVersion++;
            _headerWrite ??= Task.Run(() => WriteLatestHeaderHeightAsync(onFailure));
        }
    }

    private async Task WriteLatestHeaderHeightAsync(Action<Exception> onFailure)
    {
        while (true)
        {
            long version;
            lock (_headerSync) { version = _headerVersion; }
            await Task.Delay(180).ConfigureAwait(false);
            int? height;
            lock (_headerSync)
            {
                if (version != _headerVersion) { continue; }
                height = _nextHeaderHeight;
            }
            try { SaveHeaderHeight(height); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { onFailure(exception); }
            lock (_headerSync)
            {
                if (version != _headerVersion) { continue; }
                _headerWrite = null;
                return;
            }
        }
    }

    internal int? HeaderHeight
    {
        get => Read<int>("header-height.json") is >= 1 and <= 4096 and var height ? height : null;
    }

    internal UiFontPreference Font => Read<UiFontPreference>("ui-font.json") is
    { Points: >= UiFontPreference.Minimum and <= UiFontPreference.Maximum, Family.Length: > 0 and <= 128 } font
        && !font.Family.Any(char.IsControl) ? font : UiFontPreference.Default;

    internal void SaveFont(UiFontPreference font) => Write("ui-font.json", font);

    internal bool UseLocalLogs => Read<bool>("local-logs.json") == true;

    internal void SaveHeaderHeight(int? value) => Write("header-height.json", value);

    internal void SaveUseLocalLogs(bool value) => Write("local-logs.json", value);

    private T? Read<T>(string name) where T : struct
    {
        try
        {
            using var file = File.OpenRead(Path.Combine(directory, name));
            return file.Length <= 1024 ? JsonSerializer.Deserialize<T?>(file) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private void Write<T>(string name, T value)
    {
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $".ui-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, value);
            }
            File.Move(temporary, Path.Combine(directory, name), overwrite: true);
        }
        finally { if (File.Exists(temporary)) { File.Delete(temporary); } }
    }
}

internal static class HeaderHeight
{
    internal static int Clamp(int? requested, int minimum, int clientHeight, int reservedHeight, int dpi)
    {
        var pixels = requested is { } height ? Scale(height, dpi) : minimum;
        return Math.Clamp(pixels, minimum, Math.Max(minimum, clientHeight - reservedHeight));
    }

    internal static int Scale(int value, int dpi) => (int)Math.Round(value * (dpi / 96d));
}
