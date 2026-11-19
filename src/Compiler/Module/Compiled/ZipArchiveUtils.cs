// Copyright (c) 2024, 2026 James Draycott <me@racci.dev>. All Rights Reserved.
// Licensed under the AGPL-3.0-or-later License, See LICENSE in the project root
// for license information.

using System.IO.Compression;

namespace Compiler.Module.Compiled;

internal static class ZipArchiveUtils {
    // Fixed timestamp so repeated builds produce identical archive bytes and hashes.
    private static readonly DateTimeOffset FixedLastWriteTime = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static ZipArchiveEntry CreateReproducibleEntry(this ZipArchive archive, string entryName) {
        var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
        entry.LastWriteTime = FixedLastWriteTime;
        return entry;
    }
}
