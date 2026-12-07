// Copyright (c) 2026 James Draycott <me@racci.dev>. All Rights Reserved.
// Licensed under the AGPL-3.0-or-later License, See LICENSE in the project root
// for license information.

using System;

namespace AMT.PowerShell.Common.Commands.Input;

internal readonly struct PromptLayoutResult {
    internal PromptLayoutResult(int rowCount, int cursorRow, int cursorColumn, int endRow) {
        this.RowCount = rowCount;
        this.CursorRow = cursorRow;
        this.CursorColumn = cursorColumn;
        this.EndRow = endRow;
    }

    internal int RowCount { get; }

    internal int CursorRow { get; }

    internal int CursorColumn { get; }

    internal int EndRow { get; }
}

internal static class PromptLayout {
    // Width is the terminal buffer width. Cursor offset is measured from the
    // start of the text, after the prompt. Standard auto-wrap model: a write at
    // the last column moves the cursor to column 0 of the next row.
    internal static PromptLayoutResult Compute(int promptLength, int textLength, int cursorOffset, int width) {
        if (width <= 0) {
            width = 1;
        }

        var safePrompt = Math.Max(0, promptLength);
        var safeText = Math.Max(0, textLength);
        var total = safePrompt + safeText;

        var endRow = total / width;
        var rowCount = endRow + 1;

        var clampedCursor = Math.Max(0, Math.Min(cursorOffset, safeText));
        var cursorTotal = safePrompt + clampedCursor;

        return new PromptLayoutResult(
            rowCount,
            cursorTotal / width,
            cursorTotal % width,
            endRow);
    }
}
