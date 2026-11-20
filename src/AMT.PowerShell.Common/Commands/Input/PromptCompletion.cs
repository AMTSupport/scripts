// Copyright (c) 2026 James Draycott <me@racci.dev>. All Rights Reserved.
// Licensed under the AGPL-3.0-or-later License, See LICENSE in the project root
// for license information.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Management.Automation;

namespace AMT.PowerShell.Common.Commands.Input;

internal static class PromptCompletion {
    // Selection prompts complete the whole buffer against formatted choices.
    internal static IReadOnlyList<string> ForChoices(string input, IReadOnlyList<string> choices) =>
        choices
            .Where(choice => choice.StartsWith(input, StringComparison.OrdinalIgnoreCase))
            .ToArray();

    // Free-text prompts use the PowerShell completion engine, which is what
    // PSReadLine's default Tab handler wraps.
    internal static IReadOnlyList<string> ForPowerShell(PSCmdlet cmdlet, string input, int cursor) {
        try {
            var completion = CommandCompletion.CompleteInput(input, cursor, null, null);
            return completion.CompletionMatches
                .Select(match => match.CompletionText)
                .Where(text => !string.IsNullOrEmpty(text))
                .ToArray();
        } catch {
            return Array.Empty<string>();
        }
    }

    // Start of the word being completed. CommandCompletion does not expose the
    // replacement range, so fall back to the last separator before the cursor.
    internal static int FindReplacementStart(string text, int cursor) {
        var index = Math.Min(cursor, text.Length);
        while (index > 0) {
            var current = text[index - 1];
            if (char.IsWhiteSpace(current)
                || current is '"' or '\'' or '(' or '{' or '[' or ',' or ';' or '|') {
                break;
            }

            index--;
        }

        return index;
    }
}
