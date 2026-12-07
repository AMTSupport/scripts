// Copyright (c) 2026 James Draycott <me@racci.dev>. All Rights Reserved.
// Licensed under the AGPL-3.0-or-later License, See LICENSE in the project root
// for license information.

using System;
using System.Collections.Generic;
using System.Management.Automation;
using System.Management.Automation.Language;
using AMT.PowerShell.Common.Commands.PSStyle;

namespace AMT.PowerShell.Common.Commands.Input;

internal readonly struct StyledSpan {
    internal StyledSpan(int start, int length, ConsoleColor? color) {
        this.Start = start;
        this.Length = length;
        this.Color = color;
    }

    internal int Start { get; }

    internal int Length { get; }

    internal ConsoleColor? Color { get; }
}

internal static class PromptHighlighter {
    private static readonly HashSet<TokenKind> OperatorKinds = new() {
        TokenKind.Pipe,
        TokenKind.Ampersand,
        TokenKind.AndAnd,
        TokenKind.OrOr,
        TokenKind.Equals,
        TokenKind.Plus,
        TokenKind.Minus,
        TokenKind.Multiply,
        TokenKind.Divide,
        TokenKind.Exclaim,
        TokenKind.Comma,
        TokenKind.Semi,
        TokenKind.ColonColon,
        TokenKind.Redirection,
    };

    internal static IReadOnlyList<StyledSpan> Highlight(string text) {
        if (string.IsNullOrEmpty(text)) {
            return Array.Empty<StyledSpan>();
        }

        var colors = new ConsoleColor?[text.Length];

        var ast = Parser.ParseInput(text, out var tokens, out _);
        foreach (var token in tokens) {
            if (TryGetColor(token, out var color)) {
                Apply(colors, token.Extent.StartOffset, token.Extent.EndOffset, color);
            }
        }

        // Command names come from the AST, not the token stream.
        if (ast is not null) {
            foreach (var node in ast.FindAll(candidate => candidate is CommandAst, searchNestedScriptBlocks: true)) {
                var command = (CommandAst)node;
                if (command.CommandElements.Count > 0) {
                    var extent = command.CommandElements[0].Extent;
                    Apply(colors, extent.StartOffset, extent.EndOffset, ConsoleColor.Yellow);
                }
            }
        }

        return Compress(colors);
    }

    internal static string AnsiFor(ConsoleColor? color) => color is null
        ? string.Empty
        : PSStyleColors.MapForegroundColor(color.Value);

    private static bool TryGetColor(Token token, out ConsoleColor color) {
        switch (token.Kind) {
            case TokenKind.Comment:
                color = ConsoleColor.DarkGreen;
                return true;
            case TokenKind.StringLiteral:
            case TokenKind.StringExpandable:
            case TokenKind.HereStringLiteral:
            case TokenKind.HereStringExpandable:
                color = ConsoleColor.DarkCyan;
                return true;
            case TokenKind.Variable:
                color = ConsoleColor.Green;
                return true;
            case TokenKind.Number:
            case TokenKind.Parameter:
                color = ConsoleColor.DarkGray;
                return true;
            default:
                if (OperatorKinds.Contains(token.Kind)) {
                    color = ConsoleColor.DarkGray;
                    return true;
                }

                color = default;
                return false;
        }
    }

    private static void Apply(ConsoleColor?[] colors, int start, int end, ConsoleColor color) {
        var from = Math.Max(0, start);
        var to = Math.Min(colors.Length, end);
        for (var index = from; index < to; index++) {
            colors[index] = color;
        }
    }

    private static IReadOnlyList<StyledSpan> Compress(ConsoleColor?[] colors) {
        var spans = new List<StyledSpan>();
        var start = 0;

        for (var index = 1; index <= colors.Length; index++) {
            if (index == colors.Length || colors[index] != colors[start]) {
                spans.Add(new StyledSpan(start, index - start, colors[start]));
                start = index;
            }
        }

        return spans;
    }
}
