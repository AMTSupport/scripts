// Copyright (c) 2026 James Draycott <me@racci.dev>. All Rights Reserved.
// Licensed under the AGPL-3.0-or-later License, See LICENSE in the project root
// for license information.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using System.Net;

namespace AMT.PowerShell.Common.Commands.Input;

internal static class InputOperations {
    internal const string EmailValidationPattern = "^[a-zA-Z0-9._%+-]+@[a-zA-Z0-9.-]+\\.[a-zA-Z]{2,}$";

    internal static Func<PSCmdlet, string, string, bool, string?>? ReadInputOverride { get; set; }

    internal static Func<PSCmdlet, string, string, IReadOnlyList<string>, int?, InputSelectionResult>? ReadSelectionOverride { get; set; }

    internal static Func<PSCmdlet, string, object[], bool, bool, object?>? PopupSelectionOverride { get; set; }

    internal static bool ForcePopupFallback { get; set; }

    internal static void EnsureValidationsVariable(PSCmdlet cmdlet) {
        if (cmdlet.SessionState is null) {
            return;
        }

        var existing = cmdlet.SessionState.PSVariable.GetValue("Validations");
        if (existing is Hashtable table && table.ContainsKey("Email")) {
            return;
        }

        cmdlet.SessionState.PSVariable.Set("Validations", BuildValidationsTable());
    }

    internal static void EnsureValidationsVariable(SessionStateProxy? sessionStateProxy) {
        if (sessionStateProxy is null) {
            return;
        }

        var existing = sessionStateProxy.GetVariable("Validations");
        if (existing is Hashtable table && table.ContainsKey("Email")) {
            return;
        }

        sessionStateProxy.SetVariable("Validations", BuildValidationsTable());
    }

    internal static string? ReadInput(PSCmdlet cmdlet, string title, string question, bool asSecureString) =>
        ReadInput(cmdlet, title, question, asSecureString, dontSaveInputs: asSecureString, uniqueHistory: false);

    internal static string? ReadInput(
        PSCmdlet cmdlet,
        string title,
        string question,
        bool asSecureString,
        bool dontSaveInputs,
        bool uniqueHistory) {
        if (ReadInputOverride is not null) {
            return ReadInputOverride(cmdlet, title, question, asSecureString);
        }

        try {
            if (!string.IsNullOrWhiteSpace(title)) {
                cmdlet.Host.UI.WriteLine(title);
            }

            if (!string.IsNullOrWhiteSpace(question)) {
                cmdlet.Host.UI.WriteLine(question);
            }

            if (ConsoleLineEditor.IsAvailable) {
                // Secret prompts never touch history; DontSaveInputs keeps recall
                // but skips persistence, matching the legacy AddToHistoryHandler.
                var history = asSecureString
                    ? PromptHistory.None
                    : uniqueHistory
                        ? PromptHistory.Unique(title, question, save: !dontSaveInputs)
                        : PromptHistory.Shared(save: !dontSaveInputs);

                var edited = ConsoleLineEditor.ReadLine(new LineEditorOptions {
                    Prompt = ">> ",
                    Secret = asSecureString,
                    Highlight = !asSecureString,
                    History = history,
                    Cmdlet = cmdlet,
                });

                return edited.Cancelled ? null : edited.Text;
            }

            if (asSecureString) {
                var secure = cmdlet.Host.UI.ReadLineAsSecureString();
                return secure is null
                    ? null
                    : new NetworkCredential(string.Empty, secure).Password;
            }

            return cmdlet.Host.UI.ReadLine();
        } catch (PipelineStoppedException) {
            return null;
        } catch (NotImplementedException) {
            return null;
        }
    }

    internal static InputSelectionResult ReadSelection(
        PSCmdlet cmdlet,
        string title,
        string question,
        IReadOnlyList<string> choices,
        int? defaultChoice,
        bool numberChoices = false) {
        if (ReadSelectionOverride is not null) {
            return ReadSelectionOverride(cmdlet, title, question, choices, defaultChoice);
        }

        try {
            return ConsoleLineEditor.IsAvailable
                ? ReadSelectionConsole(cmdlet, title, question, choices, defaultChoice, numberChoices)
                : ReadSelectionCore(cmdlet, title, question, choices, defaultChoice, numberChoices);
        } catch (PipelineStoppedException) {
            return InputSelectionResult.Canceled;
        } catch (NotImplementedException) {
            return InputSelectionResult.Canceled;
        }
    }

    private static InputSelectionResult ReadSelectionConsole(
        PSCmdlet cmdlet,
        string title,
        string question,
        IReadOnlyList<string> choices,
        int? defaultChoice,
        bool numberChoices) {
        if (!string.IsNullOrWhiteSpace(title)) {
            cmdlet.Host.UI.WriteLine(title);
        }

        if (!string.IsNullOrWhiteSpace(question)) {
            cmdlet.Host.UI.WriteLine(question);
        }

        cmdlet.Host.UI.WriteLine($"Enter one of the following: {FormatChoices(choices, numberChoices)}");

        var defaultText = defaultChoice.HasValue
            && defaultChoice.Value >= 0
            && defaultChoice.Value < choices.Count
                ? choices[defaultChoice.Value]
                : null;

        var edited = ConsoleLineEditor.ReadLine(new LineEditorOptions {
            Prompt = ">> ",
            DefaultText = defaultText,
            Choices = choices,
            History = PromptHistory.None,
            Highlight = false,
            Cmdlet = cmdlet,
        });

        return edited.Cancelled
            ? InputSelectionResult.Canceled
            : new InputSelectionResult(isCanceled: false, value: edited.Text);
    }

    private static string FormatChoices(IReadOnlyList<string> choices, bool numbered) =>
        numbered
            ? string.Join(", ", choices.Select((choice, index) => $"[{index + 1}] {choice}"))
            : string.Join(", ", choices);

    private static InputSelectionResult ReadSelectionCore(
        PSCmdlet cmdlet,
        string title,
        string question,
        IReadOnlyList<string> choices,
        int? defaultChoice,
        bool numberChoices) {
        if (!string.IsNullOrWhiteSpace(title)) {
            cmdlet.Host.UI.WriteLine(title);
        }

        if (!string.IsNullOrWhiteSpace(question)) {
            cmdlet.Host.UI.WriteLine(question);
        }

        cmdlet.Host.UI.WriteLine($"Enter one of the following: {FormatChoices(choices, numberChoices)}");

        if (defaultChoice.HasValue && defaultChoice.Value >= 0 && defaultChoice.Value < choices.Count) {
            cmdlet.Host.UI.Write($">> {choices[defaultChoice.Value]} ");
        } else {
            cmdlet.Host.UI.Write(">> ");
        }

        var input = cmdlet.Host.UI.ReadLine();
        return new InputSelectionResult(false, input);
    }

    internal static object? ReadPopupSelection(
        PSCmdlet cmdlet,
        string title,
        object[] items,
        bool allowNone,
        bool allowMultiple) {
        if (PopupSelectionOverride is not null) {
            return PopupSelectionOverride(cmdlet, title, items, allowNone, allowMultiple);
        }

        if (!ForcePopupFallback && TryOutGridViewSelection(title, items, allowMultiple, out var outGridSelection)) {
            return outGridSelection;
        }

        if (allowNone) {
            return null;
        }

        if (items.Length == 0) {
            return null;
        }

        return ReadPopupSelectionFallback(cmdlet, title, items, allowMultiple);
    }

    internal static bool HasSelection(object? selection, bool allowMultiple) {
        if (selection is null) {
            return false;
        }

        if (!allowMultiple) {
            return true;
        }

        if (selection is Array array) {
            return array.Length > 0;
        }

        return true;
    }

    private static Hashtable BuildValidationsTable() => new(StringComparer.OrdinalIgnoreCase) {
        ["Email"] = EmailValidationPattern,
    };

    private static object? ReadPopupSelectionFallback(
        PSCmdlet cmdlet,
        string title,
        object[] items,
        bool allowMultiple) {
        var choices = new string[items.Length];

        for (var i = 0; i < items.Length; i++) {
            choices[i] = $"[{i + 1}] {items[i]}";
        }

        InputSelectionResult selection;
        try {
            selection = ReadSelectionFallback(cmdlet, title, choices);
        } catch (NotImplementedException) {
            throw new PSNotSupportedException("The popup selection is unavailable and the current host does not support interactive input.");
        }

        if (selection.IsCanceled) {
            return null;
        }

        var value = (selection.Value ?? string.Empty).Trim();
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
            || number < 1
            || number > items.Length) {
            return null;
        }

        var item = items[number - 1];
        return allowMultiple
            ? new[] { item }
            : item;
    }

    private static InputSelectionResult ReadSelectionFallback(
        PSCmdlet cmdlet,
        string title,
        IReadOnlyList<string> choices) =>
        ReadSelectionOverride is not null
            ? ReadSelectionOverride(cmdlet, title, string.Empty, choices, null)
            : ReadSelectionCore(cmdlet, title, string.Empty, choices, null, numberChoices: false);

    private static bool TryOutGridViewSelection(
        string title,
        object[] items,
        bool allowMultiple,
        out object? selection) {
        selection = null;

        try {
            using var powerShell = System.Management.Automation.PowerShell.Create(RunspaceMode.CurrentRunspace);

            var script = allowMultiple
                ? "$args[0] | Out-GridView -Title $args[1] -OutputMode Multiple"
                : "$args[0] | Out-GridView -Title $args[1] -OutputMode Single";

            powerShell.AddScript(script)
                .AddArgument(items)
                .AddArgument(title);

            var results = powerShell.Invoke();
            if (powerShell.HadErrors) {
                return false;
            }

            selection = allowMultiple
                ? results.Select(static item => item.BaseObject).ToArray()
                : results.Count > 0
                    ? results[0].BaseObject
                    : null;

            return true;
        } catch {
            return false;
        }
    }
}

internal readonly struct InputSelectionResult {
    internal InputSelectionResult(bool isCanceled, string? value) {
        this.IsCanceled = isCanceled;
        this.Value = value;
    }

    internal bool IsCanceled { get; }

    internal string? Value { get; }

    internal static InputSelectionResult Canceled { get; } = new(isCanceled: true, value: null);
}
