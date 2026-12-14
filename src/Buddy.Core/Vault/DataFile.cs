using System.Text.Json;

namespace Buddy.Core.Vault;

/// <summary>
/// A small JSON file in Buddy's data folder (not the vault) for what Buddy remembers by itself: timers, the day's plan,
/// saved filters. A file that cannot be read starts empty; one that cannot be written is ignored.
/// </summary>
public static class DataFile
{
    /// <summary>Buddy's data folder (set by the app); null keeps nothing (tests, tools).</summary>
    public static string? Folder { get; set; }

    public static T Load<T>(string name, string? folder = null)
        where T : new()
    {
        folder ??= Folder;
        try
        {
            var path = folder is null ? null : Path.Combine(folder, name);
            return path is not null && File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path)) ?? new T() : new T();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or NotSupportedException)
        {
            return new T();
        }
    }

    public static void Save<T>(string name, T value, string? folder = null)
    {
        folder ??= Folder;
        if (folder is null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, name), JsonSerializer.Serialize(value));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
