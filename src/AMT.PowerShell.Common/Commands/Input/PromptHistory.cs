// Copyright (c) 2026 James Draycott <me@racci.dev>. All Rights Reserved.
// Licensed under the AGPL-3.0-or-later License, See LICENSE in the project root
// for license information.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace AMT.PowerShell.Common.Commands.Input;

// Prompt-scoped history. Shared prompts recall the common file; unique prompts
// (Title+Question hash) recall only their own file; secret prompts use None.
internal sealed class PromptHistory {
    private const int MaxEntries = 500;

    // Test isolation.
    internal static string? RootOverride { get; set; }

    private readonly List<string> _entries;
    private readonly string? _path;
    private readonly bool _save;

    private PromptHistory(List<string> entries, string? path, bool save) {
        this._entries = entries;
        this._path = path;
        this._save = save;
    }

    internal static PromptHistory None { get; } = new(new List<string>(), null, save: false);

    internal static PromptHistory Shared(bool save) => Create("history.txt", save);

    internal static PromptHistory Unique(string title, string question, bool save) =>
        Create($"unique-{Hash(title, question)}.txt", save);

    internal IReadOnlyList<string> Entries => this._entries;

    internal void Add(string value) {
        if (!this._save || string.IsNullOrWhiteSpace(value)) {
            return;
        }

        if (this._entries.Count > 0
            && string.Equals(this._entries[this._entries.Count - 1], value, StringComparison.Ordinal)) {
            return;
        }

        this._entries.Add(value);
        if (this._entries.Count > MaxEntries) {
            this._entries.RemoveRange(0, this._entries.Count - MaxEntries);
        }

        if (this._path is null) {
            return;
        }

        try {
            var directory = Path.GetDirectoryName(this._path);
            if (!string.IsNullOrWhiteSpace(directory)) {
                Directory.CreateDirectory(directory);
            }

            File.AppendAllText(this._path, value + Environment.NewLine, new UTF8Encoding(false));
        } catch {
            // History is best-effort; a failed append must not break the prompt.
        }
    }

    internal static string Hash(string title, string question) {
        using var sha = SHA256.Create();
        var digest = sha.ComputeHash(Encoding.UTF8.GetBytes(title + "\n" + question));

        var builder = new StringBuilder(8);
        for (var index = 0; index < 4; index++) {
            builder.Append(digest[index].ToString("x2", CultureInfo.InvariantCulture));
        }

        return builder.ToString();
    }

    private static PromptHistory Create(string fileName, bool save) {
        var path = Path.Combine(GetRoot(), fileName);
        return new PromptHistory(Load(path), path, save);
    }

    internal static string GetRoot() {
        var root = RootOverride;
        if (!string.IsNullOrWhiteSpace(root)) {
            return root!;
        }

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(local)) {
            local = Path.GetTempPath();
        }

        return Path.Combine(local, "AMT", "PromptHistory");
    }

    private static List<string> Load(string path) {
        try {
            if (!File.Exists(path)) {
                return new List<string>();
            }

            var entries = File.ReadAllLines(path)
                .Where(line => !string.IsNullOrWhiteSpace(line))
                .ToList();

            if (entries.Count > MaxEntries) {
                entries.RemoveRange(0, entries.Count - MaxEntries);
            }

            return entries;
        } catch {
            return new List<string>();
        }
    }
}
