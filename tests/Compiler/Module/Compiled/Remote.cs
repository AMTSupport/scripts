// Copyright (c) 2024, 2026 James Draycott <me@racci.dev>. All Rights Reserved.
// Licensed under the AGPL-3.0-or-later License, See LICENSE in the project root
// for license information.

using System.Globalization;
using System.IO.Compression;
using System.Management.Automation.Language;
using System.Reflection;
using System.Text;
using Compiler.Module.Compiled;
using Compiler.Module.Resolvable;
using Compiler.Requirements;
using QuikGraph;
using RealCompiled = Compiler.Module.Compiled.Compiled;

namespace Compiler.Test.Module.Compiled;

[TestFixture]
public class CompiledRemoteModuleTests {
    private static readonly Lock WritingResourceLock = new();

    [Test, Repeat(3), Parallelizable]
    public async Task StringifyContent_ReturnsValidAst() {
        var module = await TestData.GetTestRemoteModule();
        var stringifiedContent = module.StringifyContent().Unwrap();
        Assert.Multiple(() => {
            var ast = Parser.ParseInput(stringifiedContent, out _, out var errors);
            Assert.That(errors, Is.Empty);
            Assert.That(ast, Is.Not.Null);
        });
    }

    [Test, Repeat(3), Parallelizable]
    public async Task StringifyContent_CanBeConvertedBack() {
        var module = await TestData.GetTestRemoteModule();
        var stringifiedContent = module.StringifyContent().Unwrap();
        var bytes = Convert.FromBase64String(stringifiedContent[1..^1]);

        Assert.Multiple(() => {
            Assert.That(bytes, Is.Not.Empty);
            Assert.That(bytes, Is.EqualTo(module.GetContentBytes().Unwrap()));

            using var zipArchive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read, false);
            Assert.That(zipArchive, Is.Not.Null);
            Assert.That(zipArchive.Entries, Is.Not.Empty);
            Assert.That(zipArchive.Entries, Is.All.Property(nameof(ZipArchiveEntry.Length)).GreaterThan(0));
        });
    }

    [Test]
    public async Task FinalIdentityHash_ChangesWhenRewrittenDependencyChanges() {
        var firstHash = await GetConsumerIdentityHash("function Get-Dep { 'one' }");
        var secondHash = await GetConsumerIdentityHash("function Get-Dep { 'two' }");
        var repeatedHash = await GetConsumerIdentityHash("function Get-Dep { 'one' }");

        Assert.Multiple(() => {
            Assert.That(firstHash, Is.Not.Empty);
            Assert.That(secondHash, Is.Not.EqualTo(firstHash));
            Assert.That(repeatedHash, Is.EqualTo(firstHash));
        });
    }

    [Test]
    public async Task StringifyContent_RenamesEmbeddedArchiveManifestToHash() {
        var module = await TestData.GetTestRemoteModule();
        var stringifiedContent = module.StringifyContent().Unwrap();
        var hash = module.GetNameHash().Unwrap();
        var moduleName = module.ModuleSpec.Name;
        var bytes = Convert.FromBase64String(stringifiedContent[1..^1]);

        using var zipArchive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read, false);
        var entryNames = zipArchive.Entries.Select(entry => entry.FullName).ToArray();
        var manifestEntry = zipArchive.Entries.FirstOrDefault(entry => entry.FullName.EndsWith(".psd1", StringComparison.OrdinalIgnoreCase));

        Assert.Multiple(() => {
            Assert.That(entryNames, Has.Some.EqualTo($"{hash}.psd1"));
            Assert.That(entryNames, Has.All.Not.EqualTo($"{moduleName}.psd1"));
            Assert.That(manifestEntry, Is.Not.Null);
            if (manifestEntry is not null) {
                using var manifestStream = manifestEntry.Open();
                using var reader = new StreamReader(manifestStream, Encoding.UTF8, true);
                var manifestText = reader.ReadToEnd();

                Assert.That(manifestText.Contains("RequiredVersion", StringComparison.Ordinal), Is.False);
            }
        });
    }

    private static async Task<string> GetConsumerIdentityHash(string dependencyContent) {
        var rootDir = TestUtils.GenerateUniqueDirectory();
        var dependencySpec = new ModuleSpec("SyntheticDep", requiredVersion: new Version("1.0.0"));
        var consumerSpec = new ModuleSpec("SyntheticConsumer", requiredVersion: new Version("1.0.0"));

        var dependencyNupkg = CreateSyntheticNupkg(rootDir, dependencySpec.Name, "1.0.0", dependencyContent);
        var consumerNupkg = CreateSyntheticNupkg(rootDir, consumerSpec.Name, "1.0.0", "function Get-Consumer { 'ok' }", dependencySpec.Name);

        var parent = new ResolvableParent(rootDir);
        var dependencyResolvable = new ResolvableRemoteModule(dependencySpec) { CachedFile = dependencyNupkg.AsOption() };
        parent.Graph.AddVertex(dependencyResolvable);
        var dependency = (CompiledRemoteModule)(await dependencyResolvable.IntoCompiled(parent)).Unwrap();

        var consumerResolvable = new ResolvableRemoteModule(consumerSpec) { CachedFile = consumerNupkg.AsOption() };
        var consumer = (CompiledRemoteModule)(await consumerResolvable.IntoCompiled(parent)).Unwrap();

        var root = CompiledLocalModuleTests.TestData.CreateModule<CompiledScript>("Write-Host 'Root';");
        consumer.RootScript = root;
        dependency.RootScript = root;
        root.Graph.AddVertex(consumer);
        root.Graph.AddVertex(dependency);
        root.Graph.AddEdge(new Edge<RealCompiled>(consumer, dependency));
        root.Graph.AddEdge(new Edge<RealCompiled>(root, consumer));

        dependency.CompleteCompileAfterResolution();
        consumer.CompleteCompileAfterResolution();
        return consumer.GetIdentityHash().Unwrap();
    }

    private static string CreateSyntheticNupkg(string directory, string name, string version, string rootModuleContent, string? requiredModuleName = null) {
        var path = Path.Combine(directory, $"{name}.{version}.nupkg");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);

        var manifest = new StringBuilder()
            .AppendLine("@{")
            .AppendLine(CultureInfo.InvariantCulture, $"    ModuleVersion = '{version}'")
            .AppendLine(CultureInfo.InvariantCulture, $"    RootModule = '{name}.psm1'");
        if (requiredModuleName is not null) {
            manifest.AppendLine("    RequiredModules = @(")
                .AppendLine(CultureInfo.InvariantCulture, $"        @{{ ModuleName = '{requiredModuleName}'; RequiredVersion = '{version}' }}")
                .AppendLine("    )");
        }
        manifest.AppendLine("}");

        var manifestEntry = archive.CreateEntry($"{name}.psd1");
        using (var writer = new StreamWriter(manifestEntry.Open(), new UTF8Encoding(false))) {
            writer.Write(manifest.ToString());
        }

        var moduleEntry = archive.CreateEntry($"{name}.psm1");
        using (var writer = new StreamWriter(moduleEntry.Open(), new UTF8Encoding(false))) {
            writer.Write(rootModuleContent);
        }

        return path;
    }

    public static class TestData {
        private static readonly Dictionary<string, string> TestableRemoteModules = new() {
            ["Microsoft.PowerShell.PSResourceGet"] = "1.0.5",
            ["PackageManagement"] = "1.4.8.1",
            ["PowerShellGet"] = "2.2.5",
            ["PSReadLine"] = "2.3.5"
        };

        public static async Task<CompiledRemoteModule> GetTestRemoteModule() {
            var random = TestContext.CurrentContext.Random;
            var (moduleName, moduleVersion) = TestableRemoteModules.ElementAt(random.Next(0, TestableRemoteModules.Count));
            var moduleSpec = new ModuleSpec(moduleName, requiredVersion: new Version(moduleVersion));
            var parent = new ResolvableParent(TestContext.CurrentContext.TestDirectory);
            var resolvable = new ResolvableRemoteModule(moduleSpec);

            var info = Assembly.GetExecutingAssembly().GetName();
            using var nupkgStream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"{info.Name}.Resources.{moduleName}.{moduleVersion}.nupkg")!;
            var tmpDir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
            var tmpFile = Path.Combine(tmpDir, $"{moduleName}.{moduleVersion}.nupkg");
            lock (WritingResourceLock) {
                if (!Directory.Exists(tmpDir)) Directory.CreateDirectory(tmpDir);

                using var fileStream = new FileStream(tmpFile, FileMode.CreateNew, FileAccess.Write);
                nupkgStream.CopyTo(fileStream);
            }
            resolvable.CachedFile = tmpFile.AsOption();

            var module = (await resolvable.IntoCompiled(parent)).Unwrap() as CompiledRemoteModule;
            CompiledUtils.EnsureMockHasParent(module!);
            return module!;
        }
    }
}
