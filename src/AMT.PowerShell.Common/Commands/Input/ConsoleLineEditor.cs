// Copyright (c) 2026 James Draycott <me@racci.dev>. All Rights Reserved.
// Licensed under the AGPL-3.0-or-later License, See LICENSE in the project root
// for license information.

using System;
using System.Collections.Generic;
using System.Management.Automation;
using System.Text;

namespace AMT.PowerShell.Common.Commands.Input;

internal sealed class LineEditorOptions {
    internal string Prompt { get; set; } = ">> ";

    internal bool Secret { get; set; }

    internal bool Highlight { get; set; }

    internal string? DefaultText { get; set; }

    internal IReadOnlyList<string>? Choices { get; set; }

    internal PromptHistory History { get; set; } = PromptHistory.None;

    internal PSCmdlet? Cmdlet { get; set; }
}

internal readonly struct LineEditorResult {
    internal LineEditorResult(bool cancelled, string text) {
        this.Cancelled = cancelled;
        this.Text = text;
    }

    internal bool Cancelled { get; }

    internal string Text { get; }

    internal static LineEditorResult Canceled { get; } = new(cancelled: true, text: string.Empty);
}

// Single-line console editor. Replaces the PSReadLine-backed prompts from the
// legacy Input.psm1 without taking a dependency on PSReadLine.
internal static class ConsoleLineEditor {
    private const string Reset = "\u001b[0m";

    internal static bool IsAvailable {
        get {
            try {
                if (Console.IsInputRedirected || Console.IsOutputRedirected) {
                    return false;
                }

                _ = Console.KeyAvailable;
                return true;
            } catch {
                return false;
            }
        }
    }

    internal static LineEditorResult ReadLine(LineEditorOptions options) {
        var buffer = new StringBuilder();
        var cursor = 0;
        var historyIndex = options.History.Entries.Count;
        var draft = string.Empty;
        CompletionSession? completion = null;
        var renderState = new RenderState();

        var previousControlC = false;
        var changedControlC = false;

        try {
            try {
                previousControlC = Console.TreatControlCAsInput;
                Console.TreatControlCAsInput = true;
                changedControlC = true;
            } catch {
                // Host may not expose console control settings.
            }

            Render(options, buffer, cursor, renderState);

            while (true) {
                var key = Console.ReadKey(intercept: true);

                if (key.Key == ConsoleKey.C && (key.Modifiers & ConsoleModifiers.Control) != 0) {
                    Console.WriteLine();
                    return LineEditorResult.Canceled;
                }

                if (key.Key == ConsoleKey.Enter) {
                    Console.WriteLine();
                    var text = buffer.ToString();
                    options.History.Add(text);
                    return new LineEditorResult(cancelled: false, text);
                }

                if (key.Key == ConsoleKey.Tab) {
                    Complete(buffer, ref cursor, options, ref completion, backwards: (key.Modifiers & ConsoleModifiers.Shift) != 0);
                    Render(options, buffer, cursor, renderState);
                    continue;
                }

                completion = null;

                switch (key.Key) {
                    case ConsoleKey.LeftArrow:
                        if (cursor > 0) cursor--;
                        break;
                    case ConsoleKey.RightArrow:
                        if (cursor < buffer.Length) cursor++;
                        break;
                    case ConsoleKey.Home:
                        cursor = 0;
                        break;
                    case ConsoleKey.End:
                        cursor = buffer.Length;
                        break;
                    case ConsoleKey.Backspace:
                        if (cursor > 0) {
                            buffer.Remove(cursor - 1, 1);
                            cursor--;
                        }
                        break;
                    case ConsoleKey.Delete:
                        if (cursor < buffer.Length) buffer.Remove(cursor, 1);
                        break;
                    case ConsoleKey.UpArrow:
                        MoveHistory(buffer, ref cursor, options.History, ref historyIndex, ref draft, direction: -1);
                        break;
                    case ConsoleKey.DownArrow:
                        MoveHistory(buffer, ref cursor, options.History, ref historyIndex, ref draft, direction: 1);
                        break;
                    case ConsoleKey.A when (key.Modifiers & ConsoleModifiers.Control) != 0:
                        cursor = 0;
                        break;
                    case ConsoleKey.E when (key.Modifiers & ConsoleModifiers.Control) != 0:
                        cursor = buffer.Length;
                        break;
                    case ConsoleKey.B when (key.Modifiers & ConsoleModifiers.Control) != 0:
                        if (cursor > 0) cursor--;
                        break;
                    case ConsoleKey.F when (key.Modifiers & ConsoleModifiers.Control) != 0:
                        if (cursor < buffer.Length) cursor++;
                        break;
                    case ConsoleKey.U when (key.Modifiers & ConsoleModifiers.Control) != 0:
                        buffer.Remove(0, cursor);
                        cursor = 0;
                        break;
                    case ConsoleKey.K when (key.Modifiers & ConsoleModifiers.Control) != 0:
                        buffer.Remove(cursor, buffer.Length - cursor);
                        break;
                    case ConsoleKey.W when (key.Modifiers & ConsoleModifiers.Control) != 0:
                        TrimPreviousWord(buffer, ref cursor);
                        break;
                    default:
                        if (!char.IsControl(key.KeyChar)) {
                            buffer.Insert(cursor, key.KeyChar);
                            cursor++;
                        }
                        break;
                }

                Render(options, buffer, cursor, renderState);
            }
        } finally {
            if (changedControlC) {
                try {
                    Console.TreatControlCAsInput = previousControlC;
                } catch {
                    // Ignore restore failures.
                }
            }
        }
    }

    private static void MoveHistory(
        StringBuilder buffer,
        ref int cursor,
        PromptHistory history,
        ref int index,
        ref string draft,
        int direction) {
        var entries = history.Entries;
        if (entries.Count == 0) {
            return;
        }

        if (direction < 0) {
            if (index <= 0) {
                return;
            }

            if (index == entries.Count) {
                draft = buffer.ToString();
            }

            index--;
            SetBuffer(buffer, entries[index], ref cursor);
            return;
        }

        if (index >= entries.Count) {
            return;
        }

        index++;
        SetBuffer(buffer, index == entries.Count ? draft : entries[index], ref cursor);
    }

    private static void SetBuffer(StringBuilder buffer, string value, ref int cursor) {
        buffer.Clear();
        buffer.Append(value);
        cursor = buffer.Length;
    }

    private static void TrimPreviousWord(StringBuilder buffer, ref int cursor) {
        while (cursor > 0 && char.IsWhiteSpace(buffer[cursor - 1])) {
            buffer.Remove(cursor - 1, 1);
            cursor--;
        }

        while (cursor > 0 && !char.IsWhiteSpace(buffer[cursor - 1])) {
            buffer.Remove(cursor - 1, 1);
            cursor--;
        }
    }

    private static void Complete(
        StringBuilder buffer,
        ref int cursor,
        LineEditorOptions options,
        ref CompletionSession? session,
        bool backwards) {
        var text = buffer.ToString();

        if (session is not null && string.Equals(session.Applied, text, StringComparison.Ordinal)) {
            session.Index = backwards
                ? (session.Index - 1 + session.Matches.Count) % session.Matches.Count
                : (session.Index + 1) % session.Matches.Count;
        } else {
            int start;
            IReadOnlyList<string> matches;

            if (options.Choices is not null) {
                start = 0;
                matches = PromptCompletion.ForChoices(text, options.Choices);
            } else if (options.Cmdlet is not null) {
                start = PromptCompletion.FindReplacementStart(text, cursor);
                matches = PromptCompletion.ForPowerShell(options.Cmdlet, text, cursor);
            } else {
                return;
            }

            if (matches.Count == 0) {
                return;
            }

            session = new CompletionSession {
                Matches = matches,
                Start = start,
                Index = backwards ? matches.Count - 1 : 0,
            };
        }

        var match = session.Matches[session.Index];
        buffer.Remove(session.Start, cursor - session.Start);
        buffer.Insert(session.Start, match);
        cursor = session.Start + match.Length;
        session.Applied = buffer.ToString();
    }

    private static void Render(LineEditorOptions options, StringBuilder buffer, int cursor, RenderState state) {
        try {
            var width = SafeWidth();
            var text = buffer.ToString();
            var ghost = !options.Secret && text.Length == 0 && !string.IsNullOrEmpty(options.DefaultText);

            var displayLength = options.Secret
                ? text.Length
                : ghost
                    ? options.DefaultText!.Length
                    : text.Length;

            var layout = PromptLayout.Compute(
                options.Prompt.Length,
                displayLength,
                ghost ? 0 : cursor,
                width);

            // Common case: one row in and out. Redraw in place with a carriage
            // return so we never depend on absolute cursor addressing.
            if (layout.RowCount == 1 && (!state.Initialised || state.Rows == 1)) {
                Console.Write('\r');
                if (width > 1) {
                    Console.Write(new string(' ', width - 1));
                }

                Console.Write('\r');
                WriteContent(options, text, ghost);

                var back = displayLength - (ghost ? 0 : cursor);
                if (back > 0) {
                    try {
                        Console.CursorLeft = Math.Max(0, Console.CursorLeft - back);
                    } catch {
                        // Cursor positioning can fail on wrapped lines.
                    }
                }

                state.Rows = 1;
                state.Initialised = false;
                return;
            }

            var top = state.Initialised ? state.Top : Console.CursorTop;

            if (state.Initialised) {
                ClearRows(top, state.Rows, width);
            }

            SetPosition(0, top);
            WriteContent(options, text, ghost);

            // Writing may scroll the buffer when the block reaches the bottom.
            var bottom = Console.CursorTop;
            if (top + layout.EndRow > bottom) {
                top = Math.Max(0, bottom - layout.EndRow);
            }

            SetPosition(layout.CursorColumn, top + layout.CursorRow);

            state.Top = top;
            state.Rows = layout.RowCount;
            state.Initialised = true;
        } catch {
            // Rendering is best-effort; input handling continues.
        }
    }

    private static void WriteContent(LineEditorOptions options, string text, bool ghost) {
        Console.Write(options.Prompt);

        if (options.Secret) {
            Console.Write(new string('*', text.Length));
        } else if (ghost) {
            Console.Write(PromptHighlighter.AnsiFor(ConsoleColor.DarkGray));
            Console.Write(options.DefaultText);
            Console.Write(Reset);
        } else if (options.Highlight && text.Length > 0) {
            WriteHighlighted(text);
        } else {
            Console.Write(text);
        }
    }

    private static void ClearRows(int top, int rows, int width) {
        var blank = new string(' ', width);
        for (var index = 0; index < rows; index++) {
            SetPosition(0, top + index);
            Console.Write(blank);
        }

        SetPosition(0, top);
    }

    private static void SetPosition(int left, int top) {
        try {
            Console.SetCursorPosition(Math.Max(0, left), Math.Max(0, top));
        } catch {
            // Position can be outside the window after scrolling.
        }
    }

    private static void WriteHighlighted(string text) {
        foreach (var span in PromptHighlighter.Highlight(text)) {
            var ansi = PromptHighlighter.AnsiFor(span.Color);
            if (ansi.Length > 0) {
                Console.Write(ansi);
            }

            Console.Write(text.Substring(span.Start, span.Length));

            if (ansi.Length > 0) {
                Console.Write(Reset);
            }
        }
    }

    private static int SafeWidth() {
        try {
            var width = Console.BufferWidth;
            return width > 1 ? width : 120;
        } catch {
            return 120;
        }
    }

    private sealed class RenderState {
        internal int Top { get; set; }

        internal int Rows { get; set; } = 1;

        internal bool Initialised { get; set; }
    }

    private sealed class CompletionSession {
        internal IReadOnlyList<string> Matches { get; set; } = Array.Empty<string>();

        internal int Start { get; set; }

        internal int Index { get; set; }

        internal string Applied { get; set; } = string.Empty;
    }
}
