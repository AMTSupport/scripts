using System.IO;

namespace AMT.PowerShell.Common.Commands.Temp;

internal static class TempFolderOperations {
    internal static string GetNamed(string name, bool forceEmpty) {
        var folder = ResolveFolder(name);

        if (forceEmpty && Directory.Exists(folder)) {
            Directory.Delete(folder, recursive: true);
        }

        if (!Directory.Exists(folder)) {
            Directory.CreateDirectory(folder);
        }

        return folder;
    }

    internal static string GetUnique() => GetNamed(Path.GetRandomFileName(), forceEmpty: true);

    internal static void TryDelete(string path) {
        try {
            if (Directory.Exists(path)) {
                Directory.Delete(path, recursive: true);
            }
        } catch {
        }
    }

    private static string ResolveFolder(string name) {
        if (string.IsNullOrWhiteSpace(name)
            || Path.IsPathRooted(name)
            || name.IndexOf(Path.DirectorySeparatorChar) >= 0
            || name.IndexOf(Path.AltDirectorySeparatorChar) >= 0
            || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || name is "." or "..") {
            throw new ArgumentException($"Temp folder name must be a single path segment, got '{name}'.", nameof(name));
        }

        var tempRoot = EnsureTrailingSeparator(Path.GetFullPath(Path.GetTempPath()));
        var folder = Path.GetFullPath(Path.Combine(tempRoot, name));
        if (folder.Length <= tempRoot.Length
            || !folder.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase)) {
            throw new ArgumentException($"Temp folder name must resolve inside '{tempRoot}', got '{name}'.", nameof(name));
        }

        return folder;
    }

    private static string EnsureTrailingSeparator(string path) =>
        path.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
            ? path
            : path + Path.DirectorySeparatorChar;
}
