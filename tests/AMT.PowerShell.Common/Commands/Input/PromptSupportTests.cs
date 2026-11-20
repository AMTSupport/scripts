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
