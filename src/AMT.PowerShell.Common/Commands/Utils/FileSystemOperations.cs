// Copyright (c) 2026 James Draycott <me@racci.dev>. All Rights Reserved.
// Licensed under the AGPL-3.0-or-later License, See LICENSE in the project root
// for license information.

using System;
using System.IO;

namespace AMT.PowerShell.Common.Commands.Utils;

internal static class FileSystemOperations {
    internal static void TryDeleteFile(string? path) {
        if (string.IsNullOrWhiteSpace(path)) {
            return;
        }

        try {
            if (File.Exists(path)) {
                File.Delete(path!);
            }
        } catch {
            // Best-effort cleanup.
        }
    }

    internal static void TryDeleteDirectory(string? path) {
        if (string.IsNullOrWhiteSpace(path)) {
            return;
        }

        try {
            if (Directory.Exists(path)) {
                Directory.Delete(path!, recursive: true);
            }
        } catch {
            // Best-effort cleanup.
        }
    }
}
