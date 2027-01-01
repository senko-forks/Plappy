namespace Plappy.Library;

/// <summary>The files last picked, the newest first and each once. No game access: the offline tests compile this file.</summary>
internal static class RecentFiles
{
    public const int Most = 8;

    public static bool RemoveMissing(List<string> recent) => recent.RemoveAll(file => !File.Exists(file)) > 0;

    /// <summary>The list with a file just picked, by its full path.</summary>
    public static List<string> With(IEnumerable<string> recent, string file)
    {
        var path = Path.GetFullPath(file);
        return [.. recent.Where(other => !string.Equals(other, path, StringComparison.OrdinalIgnoreCase)).Prepend(path).Take(Most)];
    }
}
