// Copyright (c) 2026 James Draycott <me@racci.dev>. All Rights Reserved.
// Licensed under the AGPL-3.0-or-later License, See LICENSE in the project root
// for license information.

using System;
using System.IO;
using System.Linq;
using AMT.PowerShell.Common.Commands.Input;

namespace AMT.PowerShell.Common.Tests.Commands.Input;

[TestFixture]
[NonParallelizable]
public sealed class PromptSupportTests {
    private string _historyRoot = string.Empty;

    [SetUp]
    public void SetUp() {
        _historyRoot = Path.Combine(Path.GetTempPath(), $"PromptHistoryTest-{Guid.NewGuid():N}");
        PromptHistory.RootOverride = _historyRoot;
    }

    [TearDown]
    public void TearDown() {
        PromptHistory.RootOverride = null;

        try {
            if (Directory.Exists(_historyRoot)) {
                Directory.Delete(_historyRoot, recursive: true);
            }
        } catch {
        }
    }

    [Test]
    public void PromptHistory_SharedPersistsAndReloads() {
        var history = PromptHistory.Shared(save: true);
        history.Add("alpha");
        history.Add("beta");

        var reloaded = PromptHistory.Shared(save: true);

        Assert.That(reloaded.Entries, Is.EqualTo(new[] { "alpha", "beta" }));
    }

    [Test]
    public void PromptHistory_DoesNotSave_WhenDisabled() {
        var history = PromptHistory.Shared(save: false);
        history.Add("secret");

        var reloaded = PromptHistory.Shared(save: true);

        Assert.Multiple(() => {
            Assert.That(history.Entries, Is.Empty);
            Assert.That(reloaded.Entries, Is.Empty);
        });
    }

    [Test]
    public void PromptHistory_DeduplicatesConsecutiveEntries() {
        var history = PromptHistory.Shared(save: true);
        history.Add("alpha");
        history.Add("alpha");
        history.Add("beta");

        Assert.That(history.Entries, Is.EqualTo(new[] { "alpha", "beta" }));
    }

    [Test]
    public void PromptHistory_RetainsLatest500EntriesDuringSessionAndAfterReload() {
        var history = PromptHistory.Shared(save: true);
        var entries = Enumerable.Range(0, 501).Select(index => $"entry-{index}").ToArray();
        foreach (var entry in entries) {
            history.Add(entry);
        }
        history.Add("   ");

        var expected = entries.Skip(1).ToArray();
        Assert.Multiple(() => {
            Assert.That(history.Entries, Is.EqualTo(expected));
            Assert.That(PromptHistory.Shared(save: true).Entries, Is.EqualTo(expected));
        });
    }

    [Test]
    public void PromptHistory_UniqueIsolatedByTitleAndQuestion() {
        var first = PromptHistory.Unique("Title", "Question", save: true);
        first.Add("first");

        var second = PromptHistory.Unique("Title", "Other", save: true);
        second.Add("second");

        Assert.Multiple(() => {
            Assert.That(PromptHistory.Unique("Title", "Question", save: true).Entries, Is.EqualTo(new[] { "first" }));
            Assert.That(PromptHistory.Unique("Title", "Other", save: true).Entries, Is.EqualTo(new[] { "second" }));
        });
    }

    [Test]
    public void PromptHistory_HashAvoidsConcatenationCollisions() {
        var first = PromptHistory.Hash("ab", "c");
        var second = PromptHistory.Hash("a", "bc");

        Assert.Multiple(() => {
            Assert.That(first, Has.Length.EqualTo(8));
            Assert.That(first, Is.Not.EqualTo(second));
        });
    }

    [Test]
    public void PromptCompletion_ForChoices_MatchesPrefixIgnoringCase() {
        var matches = PromptCompletion.ForChoices("wi", new[] { "Win10", "Win11", "Linux" });

        Assert.That(matches, Is.EqualTo(new[] { "Win10", "Win11" }));
    }

    [Test]
    public void PromptCompletion_FindReplacementStart_StopsAtSeparators() {
        const string text = "Get-Item -Path C:\\temp";

        var start = PromptCompletion.FindReplacementStart(text, text.Length);

        Assert.That(start, Is.EqualTo(text.LastIndexOf(' ') + 1));
    }

    [Test]
    public void PromptHighlighter_ColorsCommandVariableAndString() {
        const string text = @"$value = Get-Item 'C:\temp'";

        var spans = PromptHighlighter.Highlight(text);

        var variable = FindColor(spans, text, "$value");
        var command = FindColor(spans, text, "Get-Item");
        var literal = FindColor(spans, text, "'C:\\temp'");

        Assert.Multiple(() => {
            Assert.That(variable, Is.EqualTo(ConsoleColor.Green));
            Assert.That(command, Is.EqualTo(ConsoleColor.Yellow));
            Assert.That(literal, Is.EqualTo(ConsoleColor.DarkCyan));
        });
    }

    [Test]
    public void PromptLayout_ComputesSingleLineCursor() {
        var layout = PromptLayout.Compute(promptLength: 3, textLength: 4, cursorOffset: 4, width: 20);

        Assert.Multiple(() => {
            Assert.That(layout.RowCount, Is.EqualTo(1));
            Assert.That(layout.CursorRow, Is.EqualTo(0));
            Assert.That(layout.CursorColumn, Is.EqualTo(7));
            Assert.That(layout.EndRow, Is.EqualTo(0));
        });
    }

    [Test]
    public void PromptLayout_WrapsToNextRows() {
        var layout = PromptLayout.Compute(promptLength: 2, textLength: 20, cursorOffset: 20, width: 10);

        Assert.Multiple(() => {
            Assert.That(layout.EndRow, Is.EqualTo(2));
            Assert.That(layout.RowCount, Is.EqualTo(3));
            Assert.That(layout.CursorRow, Is.EqualTo(2));
            Assert.That(layout.CursorColumn, Is.EqualTo(2));
        });
    }

    [Test]
    public void PromptLayout_GhostCursorSitsAfterPrompt() {
        var layout = PromptLayout.Compute(promptLength: 3, textLength: 8, cursorOffset: 0, width: 20);

        Assert.Multiple(() => {
            Assert.That(layout.CursorRow, Is.EqualTo(0));
            Assert.That(layout.CursorColumn, Is.EqualTo(3));
        });
    }

    [Test]
    public void PromptLayout_ClampsCursorToTextLength() {
        var layout = PromptLayout.Compute(promptLength: 0, textLength: 5, cursorOffset: 99, width: 20);

        Assert.That(layout.CursorColumn, Is.EqualTo(5));
    }

    [Test]
    public void PromptLayout_ExactBoundaryAllocatesWrapRow() {
        var layout = PromptLayout.Compute(promptLength: 0, textLength: 10, cursorOffset: 10, width: 10);

        Assert.Multiple(() => {
            Assert.That(layout.EndRow, Is.EqualTo(1));
            Assert.That(layout.RowCount, Is.EqualTo(2));
            Assert.That(layout.CursorRow, Is.EqualTo(1));
            Assert.That(layout.CursorColumn, Is.EqualTo(0));
        });
    }

    [Test]
    public void PromptLayout_CursorCanMoveToEarlierRowWithoutHidingWrappedText() {
        var layout = PromptLayout.Compute(promptLength: 8, textLength: 15, cursorOffset: 1, width: 10);

        Assert.Multiple(() => {
            Assert.That(layout.RowCount, Is.EqualTo(3));
            Assert.That(layout.EndRow, Is.EqualTo(2));
            Assert.That(layout.CursorRow, Is.Zero);
            Assert.That(layout.CursorColumn, Is.EqualTo(9));
        });
    }

    [TestCase(0)]
    [TestCase(-5)]
    public void PromptLayout_UsesOneColumnWhenTerminalWidthIsUnavailable(int width) {
        var layout = PromptLayout.Compute(promptLength: 2, textLength: 3, cursorOffset: -1, width: width);

        Assert.Multiple(() => {
            Assert.That(layout.RowCount, Is.EqualTo(6));
            Assert.That(layout.CursorRow, Is.EqualTo(2));
            Assert.That(layout.CursorColumn, Is.Zero);
        });
    }

    private static ConsoleColor? FindColor(System.Collections.Generic.IReadOnlyList<StyledSpan> spans, string text, string target) {
        foreach (var span in spans) {
            if (string.Equals(text.Substring(span.Start, span.Length), target, StringComparison.Ordinal)) {
                return span.Color;
            }
        }

        Assert.Fail($"No span matched '{target}'.");
        return null;
    }
}
