// Copyright (c) 2026 James Draycott <me@racci.dev>. All Rights Reserved.
// Licensed under the AGPL-3.0-or-later License, See LICENSE in the project root
// for license information.

using System;
using System.Collections.Concurrent;
using System.IO;

namespace AMT.PowerShell.Common.Commands.Cache;

internal static class CacheOperations {
    private static readonly ConcurrentDictionary<string, object> EntryLocks = new(StringComparer.Ordinal);

    // Override the cache folder for test isolation.
    internal static string? CacheFolderOverride { get; set; }

    internal static object GetEntryLock(string cachePath) =>
        EntryLocks.GetOrAdd(Path.GetFullPath(cachePath), _ => new object());

    private static string GetCacheFolder() =>
        CacheFolderOverride ?? Path.Combine(Path.GetTempPath(), "PSCache");

    internal static string GetCachePath(string name) =>
        Path.Combine(GetCacheFolder(), $"Cached-{name}");

    internal static void EnsureCacheFolder(string cachePath) {
        var folder = Path.GetDirectoryName(cachePath);
        if (!string.IsNullOrWhiteSpace(folder)) {
            Directory.CreateDirectory(folder);
        }
    }

    // Write to a same-directory temp file, then atomically publish it.
    // Readers therefore see either the previous content or the new content, never a partial write.
    internal static void Publish(string cachePath, Action<string> write) {
        var folder = Path.GetDirectoryName(cachePath) ?? Path.GetTempPath();
        var tempPath = Path.Combine(folder, $"{Path.GetFileName(cachePath)}.{Path.GetRandomFileName()}.tmp");

        try {
            write(tempPath);

            if (!File.Exists(cachePath)) {
                File.Move(tempPath, cachePath);
                return;
            }

            try {
                File.Replace(tempPath, cachePath, null);
            } catch (PlatformNotSupportedException) {
                // File.Replace is unavailable on some platforms; fall back to delete + rename.
                File.Delete(cachePath);
                File.Move(tempPath, cachePath);
            }
        } finally {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }
}
