// Copyright (c) 2026 James Draycott <me@racci.dev>. All Rights Reserved.
// Licensed under the AGPL-3.0-or-later License, See LICENSE in the project root
// for license information.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Management.Automation;
using System.Management.Automation.Runspaces;
using AMT.PowerShell.Common.Commands.Cache;

namespace AMT.PowerShell.Common.Tests.Commands.Cache;

[TestFixture]
[NonParallelizable]
public sealed class CacheCommandTests {
    private string _cacheFolder = string.Empty;

    [SetUp]
    public void SetUp() {
        _cacheFolder = Path.Combine(Path.GetTempPath(), $"PSCacheTest-{Guid.NewGuid():N}");
        CacheOperations.CacheFolderOverride = _cacheFolder;
    }

    [TearDown]
    public void TearDown() {
        CacheOperations.CacheFolderOverride = null;
        TryDeleteDirectory(_cacheFolder);
    }

    [Test]
    public void AcquireFileLock_ExcludesSameEntryUntilDisposed() {
        var cachePath = CacheOperations.GetCachePath("locked");
        var lockPath = cachePath + ".lock";

        using (CacheOperations.AcquireFileLock(cachePath)) {
            Assert.That(() => {
                using var contender = File.Open(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }, Throws.InstanceOf<IOException>());

            using var otherEntry = CacheOperations.AcquireFileLock(CacheOperations.GetCachePath("independent"));
        }

        using var reopened = File.Open(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        Assert.That(reopened.CanWrite, Is.True);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Publish_FailedWriteDoesNotExposePartialContent(bool existingEntry) {
        var cachePath = CacheOperations.GetCachePath("publish-failure");
        Directory.CreateDirectory(_cacheFolder);
        if (existingEntry) {
            File.WriteAllText(cachePath, "previous content");
        }

        Assert.That(() => CacheOperations.Publish(cachePath, temporaryPath => {
            File.WriteAllText(temporaryPath, "partial content");
            throw new InvalidOperationException("Synthetic write failure");
        }), Throws.TypeOf<InvalidOperationException>().With.Message.EqualTo("Synthetic write failure"));

        Assert.Multiple(() => {
            Assert.That(Directory.GetFiles(_cacheFolder), Is.EqualTo(existingEntry ? new[] { cachePath } : Array.Empty<string>()));
            if (existingEntry) {
                Assert.That(File.ReadAllText(cachePath), Is.EqualTo("previous content"));
            }
        });
    }

    // ── Get-CachedLocation ────────────────────────────────────────────────

    [Test]
    public void GetCachedLocation_ReturnsExpectedPath() {
        const string name = "path-check";
        var expected = Path.Combine(_cacheFolder, $"Cached-{name}");

        var r = Invoke("Get-CachedLocation", ps => {
            ps.AddParameter("Name", name);
            ps.AddParameter("CreateBlock", ScriptBlock.Create("return 'x'"));
        });

        Assert.That(r.Output, Has.Count.EqualTo(1));
        Assert.That(r.Output[0].BaseObject, Is.EqualTo(expected));
    }

    [Test]
    public void GetCachedLocation_CreatesFileWithCreateBlockContent() {
        var name = $"create-{Guid.NewGuid():N}";
        var content = Guid.NewGuid().ToString();
        var path = Path.Combine(_cacheFolder, $"Cached-{name}");

        Invoke("Get-CachedLocation", ps => {
            ps.AddParameter("Name", name);
            ps.AddParameter("CreateBlock", ScriptBlock.Create($"return '{content}'"));
        });

        Assert.Multiple(() => {
            Assert.That(File.Exists(path), Is.True);
            Assert.That(File.ReadAllText(path), Is.EqualTo(content));
        });
    }

    [Test]
    public void GetCachedLocation_DoesNotOverrideExistingFile() {
        var name = $"no-override-{Guid.NewGuid():N}";
        var original = Guid.NewGuid().ToString();
        var path = Path.Combine(_cacheFolder, $"Cached-{name}");

        Invoke("Get-CachedLocation", ps => {
            ps.AddParameter("Name", name);
            ps.AddParameter("CreateBlock", ScriptBlock.Create($"return '{original}'"));
        });

        Invoke("Get-CachedLocation", ps => {
            ps.AddParameter("Name", name);
            ps.AddParameter("CreateBlock", ScriptBlock.Create($"return '{Guid.NewGuid()}'"));
        });

        Assert.That(File.ReadAllText(path), Is.EqualTo(original));
    }

    [Test]
    public void GetCachedLocation_NoCacheOverwritesExistingFile() {
        var name = $"nocache-{Guid.NewGuid():N}";
        var original = Guid.NewGuid().ToString();
        var replacement = Guid.NewGuid().ToString();
        var path = Path.Combine(_cacheFolder, $"Cached-{name}");

        Invoke("Get-CachedLocation", ps => {
            ps.AddParameter("Name", name);
            ps.AddParameter("CreateBlock", ScriptBlock.Create($"return '{original}'"));
        });

        Invoke("Get-CachedLocation", ps => {
            ps.AddParameter("Name", name);
            ps.AddParameter("CreateBlock", ScriptBlock.Create($"return '{replacement}'"));
            ps.AddParameter("NoCache", true);
        });

        Assert.That(File.ReadAllText(path), Is.EqualTo(replacement));
    }

    [Test]
    public void GetCachedLocation_MaxAgeInvalidatesOldCache() {
        var name = $"maxage-{Guid.NewGuid():N}";
        var original = Guid.NewGuid().ToString();
        var replacement = Guid.NewGuid().ToString();
        var path = Path.Combine(_cacheFolder, $"Cached-{name}");

        Invoke("Get-CachedLocation", ps => {
            ps.AddParameter("Name", name);
            ps.AddParameter("CreateBlock", ScriptBlock.Create($"return '{original}'"));
        });

        // Backdate the file so it appears older than 1 second.
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(-5));

        Invoke("Get-CachedLocation", ps => {
            ps.AddParameter("Name", name);
            ps.AddParameter("CreateBlock", ScriptBlock.Create($"return '{replacement}'"));
            ps.AddParameter("MaxAge", TimeSpan.FromSeconds(1));
        });

        Assert.That(File.ReadAllText(path), Is.EqualTo(replacement));
    }

    [Test]
    public void GetCachedLocation_MaxAgeKeepsFreshCache() {
        var name = $"maxage-fresh-{Guid.NewGuid():N}";
        var original = Guid.NewGuid().ToString();
        var path = Path.Combine(_cacheFolder, $"Cached-{name}");

        Invoke("Get-CachedLocation", ps => {
            ps.AddParameter("Name", name);
            ps.AddParameter("CreateBlock", ScriptBlock.Create($"return '{original}'"));
        });

        Invoke("Get-CachedLocation", ps => {
            ps.AddParameter("Name", name);
            ps.AddParameter("CreateBlock", ScriptBlock.Create($"return '{Guid.NewGuid()}'"));
            ps.AddParameter("MaxAge", TimeSpan.FromHours(1));
        });

        Assert.That(File.ReadAllText(path), Is.EqualTo(original));
    }

    [Test]
    public void GetCachedLocation_IsValidBlockFalseReplacesCache() {
        var name = $"valid-false-{Guid.NewGuid():N}";
        var original = Guid.NewGuid().ToString();
        var replacement = Guid.NewGuid().ToString();
        var path = Path.Combine(_cacheFolder, $"Cached-{name}");

        Invoke("Get-CachedLocation", ps => {
            ps.AddParameter("Name", name);
            ps.AddParameter("CreateBlock", ScriptBlock.Create($"return '{original}'"));
        });

        Invoke("Get-CachedLocation", ps => {
            ps.AddParameter("Name", name);
            ps.AddParameter("CreateBlock", ScriptBlock.Create($"return '{replacement}'"));
            ps.AddParameter("IsValidBlock", ScriptBlock.Create("param($Path) return $false"));
        });

        Assert.That(File.ReadAllText(path), Is.EqualTo(replacement));
    }

    [Test]
    public void GetCachedLocation_IsValidBlockTrueKeepsCache() {
        var name = $"valid-true-{Guid.NewGuid():N}";
        var original = Guid.NewGuid().ToString();
        var path = Path.Combine(_cacheFolder, $"Cached-{name}");

        Invoke("Get-CachedLocation", ps => {
            ps.AddParameter("Name", name);
            ps.AddParameter("CreateBlock", ScriptBlock.Create($"return '{original}'"));
        });

        Invoke("Get-CachedLocation", ps => {
            ps.AddParameter("Name", name);
            ps.AddParameter("CreateBlock", ScriptBlock.Create($"return '{Guid.NewGuid()}'"));
            ps.AddParameter("IsValidBlock", ScriptBlock.Create("param($Path) return $true"));
        });

        Assert.That(File.ReadAllText(path), Is.EqualTo(original));
    }

    // ── Get-CachedContent ─────────────────────────────────────────────────

    [Test]
    public void GetCachedContent_WriteBlock_IsPassedThroughToFileCreation() {
        var name = $"cc-wb-{Guid.NewGuid():N}";
        var sentinel = Path.Combine(_cacheFolder, $"cc-wb-sentinel-{name}");
        var esc = sentinel.Replace("'", "''");

        // WriteBlock writes the content to the cache path AND marks a sentinel so we know it ran.
        var r = Invoke("Get-CachedContent", ps => {
            ps.AddParameter("Name", name);
            ps.AddParameter("CreateBlock", ScriptBlock.Create("return '{\"K\":\"V\"}'"));
            ps.AddParameter("WriteBlock", ScriptBlock.Create(
                $"param($p, $c) $c | Set-Content -Path $p -Encoding UTF8; Set-Content -Path '{esc}' -Value 'wb-fired'"));
        });

        Assert.That(r.ThrownException, Is.Null);
        Assert.Multiple(() => {
            Assert.That(r.Output, Has.Count.EqualTo(1));
            Assert.That(File.Exists(sentinel), Is.True, "WriteBlock must be invoked");
        });
    }

    // ── Get-CachedLocation WriteBlock ─────────────────────────────────────

    [Test]
    public void GetCachedLocation_WriteBlock_IsInvokedInsteadOfDefaultWrite() {
        var name = $"wb-called-{Guid.NewGuid():N}";
        // Write a sentinel into a side-channel file so we can confirm the WriteBlock ran.
        var sentinel = Path.Combine(_cacheFolder, $"wb-sentinel-{name}");
        var escapedSentinel = sentinel.Replace("'", "''");

        var r = Invoke("Get-CachedLocation", ps => {
            ps.AddParameter("Name", name);
            ps.AddParameter("CreateBlock", ScriptBlock.Create("return 'wb-content'"));
            ps.AddParameter("WriteBlock", ScriptBlock.Create(
                $"param($p, $c) Set-Content -Path $p -Value $c; Set-Content -Path '{escapedSentinel}' -Value 'called'"));
        });

        Assert.That(r.ThrownException, Is.Null);
        Assert.Multiple(() => {
            Assert.That(r.Output, Has.Count.EqualTo(1));
            Assert.That(File.Exists(sentinel), Is.True, "WriteBlock sentinel file must exist");
            Assert.That(File.ReadAllText(sentinel).Trim(), Is.EqualTo("called"));
        });
    }

    [Test]
    public void GetCachedLocation_WriteBlock_PreservesBinaryContent() {
        var name = $"wb-binary-{Guid.NewGuid():N}";
        var cachePath = Path.Combine(_cacheFolder, $"Cached-{name}");
        var expectedBytes = new byte[] { 1, 2, 3, 0xFE, 0xFF };

        // PS enumerates byte[] through the pipeline; each byte arrives as a separate PSObject.
        // The WriteBlock receives the collected items and writes them raw with WriteAllBytes.
        var r = Invoke("Get-CachedLocation", ps => {
            ps.AddParameter("Name", name);
            ps.AddParameter("CreateBlock", ScriptBlock.Create("return [byte[]](1, 2, 3, 254, 255)"));
            ps.AddParameter("WriteBlock", ScriptBlock.Create(
                "param([string]$p, $c) [System.IO.File]::WriteAllBytes($p, [byte[]]$c)"));
        });

        Assert.That(r.ThrownException, Is.Null);
        Assert.Multiple(() => {
            Assert.That(File.Exists(cachePath), Is.True);
            Assert.That(File.ReadAllBytes(cachePath), Is.EqualTo(expectedBytes));
        });
    }

    [Test]
    public void GetCachedContent_CreatesCacheAndReturnsParsedJson() {
        var name = $"content-create-{Guid.NewGuid():N}";

        var r = Invoke("Get-CachedContent", ps => {
            ps.AddParameter("Name", name);
            ps.AddParameter("CreateBlock", ScriptBlock.Create("return '{\"NewCache\":\"Content\"}'"));
        });

        Assert.That(r.Output, Has.Count.EqualTo(1));
        var ht = r.Output[0].BaseObject as Hashtable;
        Assert.That(ht, Is.Not.Null);
        Assert.That(ht!["NewCache"], Is.EqualTo("Content"));
    }

    [Test]
    public void GetCachedContent_ReturnsCachedContentOnSecondCall() {
        var name = $"content-reuse-{Guid.NewGuid():N}";

        Invoke("Get-CachedContent", ps => {
            ps.AddParameter("Name", name);
            ps.AddParameter("CreateBlock", ScriptBlock.Create("return '{\"NewCache\":\"OldContent\"}'"));
        });

        var r = Invoke("Get-CachedContent", ps => {
            ps.AddParameter("Name", name);
            ps.AddParameter("CreateBlock", ScriptBlock.Create("return '{\"NewCache\":\"NewContent\"}'"));
        });

        var ht = r.Output[0].BaseObject as Hashtable;
        Assert.That(ht!["NewCache"], Is.EqualTo("OldContent"));
    }

    [Test]
    public void GetCachedContent_EmitsEveryParseBlockRecord() {
        var name = $"content-parse-all-{Guid.NewGuid():N}";

        var r = Invoke("Get-CachedContent", ps => {
            ps.AddParameter("Name", name);
            ps.AddParameter("CreateBlock", ScriptBlock.Create("return 'ignored'"));
            ps.AddParameter("ParseBlock", ScriptBlock.Create("param($Raw) 'first'; 'second'"));
        });

        Assert.That(r.Output.Select(o => o.BaseObject), Is.EqualTo(new object[] { "first", "second" }));
    }

    [Test]
    public void GetCachedContent_EmitsNothingForEmptyParseBlockResult() {
        var name = $"content-parse-empty-{Guid.NewGuid():N}";

        var r = Invoke("Get-CachedContent", ps => {
            ps.AddParameter("Name", name);
            ps.AddParameter("CreateBlock", ScriptBlock.Create("return 'ignored'"));
            ps.AddParameter("ParseBlock", ScriptBlock.Create("param($Raw)"));
        });

        Assert.That(r.Output, Is.Empty);
    }

    [Test]
    public void GetCachedContent_EmitsEveryJsonArrayRecord() {
        var name = $"content-json-array-{Guid.NewGuid():N}";

        var r = Invoke("Get-CachedContent", ps => {
            ps.AddParameter("Name", name);
            ps.AddParameter("CreateBlock", ScriptBlock.Create("return '[{\"Id\":\"a\"},{\"Id\":\"b\"}]'"));
        });

        Assert.That(r.Output, Has.Count.EqualTo(2));
        Assert.Multiple(() => {
            Assert.That(((Hashtable)r.Output[0].BaseObject!)["Id"], Is.EqualTo("a"));
            Assert.That(((Hashtable)r.Output[1].BaseObject!)["Id"], Is.EqualTo("b"));
        });
    }

    [Test]
    public void GetCachedContent_EmitsNothingForEmptyJsonArray() {
        var name = $"content-json-empty-{Guid.NewGuid():N}";

        var r = Invoke("Get-CachedContent", ps => {
            ps.AddParameter("Name", name);
            ps.AddParameter("CreateBlock", ScriptBlock.Create("return '[]'"));
        });

        Assert.That(r.Output, Is.Empty);
    }

    [Test]
    public void GetCachedContent_NormalisesNestedJsonShape() {
        var name = $"content-shape-{Guid.NewGuid():N}";

        var r = Invoke("Get-CachedContent", ps => {
            ps.AddParameter("Name", name);
            ps.AddParameter("CreateBlock", ScriptBlock.Create(
                "return '{\"Outer\":{\"Inner\":\"value\"},\"List\":[1,2],\"Count\":3,\"Enabled\":true}'"));
        });

        Assert.That(r.Output, Has.Count.EqualTo(1));
        var root = r.Output[0].BaseObject as Hashtable;
        Assert.That(root, Is.Not.Null);

        Assert.Multiple(() => {
            Assert.That(root!["Outer"], Is.InstanceOf<Hashtable>());
            Assert.That(((Hashtable)root["Outer"]!)["Inner"], Is.EqualTo("value"));
            Assert.That(root["List"], Is.InstanceOf<object[]>());
            Assert.That((object[])root["List"]!, Is.EqualTo(new object[] { 1, 2 }));
            Assert.That(root["Count"], Is.EqualTo(3));
            Assert.That(root["Enabled"], Is.EqualTo(true));
        });
    }

    // ── Helpers ───────────────────────────────────────────────────────────

    private static InvocationResult Invoke(string cmdlet, Action<System.Management.Automation.PowerShell> configure) {
        var iss = InitialSessionState.CreateDefault2();
        iss.Commands.Add(new SessionStateCmdletEntry("Get-CachedLocation", typeof(GetCachedLocationCommand), null));
        iss.Commands.Add(new SessionStateCmdletEntry("Get-CachedContent", typeof(GetCachedContentCommand), null));

        using var runspace = RunspaceFactory.CreateRunspace(iss);
        runspace.Open();

        using var ps = System.Management.Automation.PowerShell.Create();
        ps.Runspace = runspace;
        ps.AddCommand(cmdlet);
        configure(ps);

        var output = new Collection<PSObject>();
        RuntimeException? thrown = null;

        try {
            ps.Invoke(null, output);
        } catch (RuntimeException ex) {
            thrown = ex;
        }

        return new InvocationResult(output, [.. ps.Streams.Error], thrown);
    }

    private static void TryDeleteDirectory(string path) {
        try {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        } catch { }
    }

    private sealed record InvocationResult(
        Collection<PSObject> Output,
        IReadOnlyList<ErrorRecord> Errors,
        RuntimeException? ThrownException);
}
