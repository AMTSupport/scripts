// Copyright (c) 2024, 2026 James Draycott <me@racci.dev>. All Rights Reserved.
// Licensed under the AGPL-3.0-or-later License, See LICENSE in the project root
// for license information.

using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Compiler.Module.Compiled;
using Compiler.Module.Resolvable;
using Compiler.Requirements;
using Compiler.Text;
using QuikGraph;
using RealCompiled = Compiler.Module.Compiled.Compiled;

namespace Compiler.Test.Module.Compiled;

[TestFixture]
public sealed class CompiledScriptTests {
    [Test]
    public void GetRootParent_ReturnsSelf() {
        var module = CompiledLocalModuleTests.TestData.CreateModule<CompiledScript>();
        Assert.That(module.GetRootParent(), Is.EqualTo(module));
    }

    [Test]
    public async Task GetPowerShellObject_RootImportsMatchFinalEmbeddedModuleHashes() {
        var root = CompiledLocalModuleTests.TestData.CreateModule<CompiledScript>("Write-Host 'Root';");
        var local = CompiledLocalModuleTests.TestData.CreateModule<CompiledLocalModule>("Write-Host 'Local';", "Local");
        var remote = await CompiledRemoteModuleTests.TestData.GetTestRemoteModule();

        root.Graph.AddVertex(remote);
        root.Graph.AddVertex(local);
        remote.RootScript = root;
        local.RootScript = root;

        root.Requirements.AddRequirement(local.ModuleSpec);
        root.Graph.AddEdge(new Edge<RealCompiled>(root, local));
        local.Requirements.AddRequirement(remote.ModuleSpec);
        root.Graph.AddEdge(new Edge<RealCompiled>(local, remote));

        var output = root.GetPowerShellObject().Unwrap();
        var embeddedNames = Regex.Matches(output, @"Name = '(?<name>[^']+)';\s*Version = '[^']+';\s*Hash = '(?<hash>[^']+)'")
            .Select(match => $"{match.Groups["name"].Value}-{match.Groups["hash"].Value}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rootContent = DecodeBase64Payload(GetEmbeddedModulePayload(output));
        var referencedNames = Regex.Matches(rootContent, @"Using module '(?<name>[^']+)'")
            .Select(match => match.Groups["name"].Value)
            .ToArray();

        Assert.Multiple(() => {
            Assert.That(embeddedNames, Is.Not.Empty);
            Assert.That(referencedNames, Is.Not.Empty);
            Assert.That(referencedNames, Is.SubsetOf(embeddedNames));
        });
    }

    [Test]
    public void GetPowerShellObject_IncludesEmbeddedModulesAndRemoveOrder() {
        var module = CompiledLocalModuleTests.TestData.CreateModule<CompiledScript>("Write-Host 'Root';");
        var dependency = CompiledLocalModuleTests.TestData.CreateModule<CompiledLocalModule>("Write-Host 'Dep';");
        CompiledUtils.AddDependency(module, dependency);

        var output = module.GetPowerShellObject().Unwrap();

        Assert.Multiple(() => {
            Assert.That(output, Does.Contain("$Script:EMBEDDED_MODULES"));
            Assert.That(output, Does.Contain("$Script:REMOVE_ORDER"));
            Assert.That(output, Does.Contain(dependency.GetNameHash().Unwrap()));
        });
    }

    [Test]
    public void GetPowerShellObject_IncludesDefaultParamBlock() {
        var module = CompiledLocalModuleTests.TestData.CreateModule<CompiledScript>("Write-Host 'Root';");
        var output = module.GetPowerShellObject().Unwrap();

        Assert.That(output, Does.Contain("[CmdletBinding()]"));
    }

    [Test]
    public void GetPowerShellObject_AddsErrorWhenDefineMissing() {
        var root = TestUtils.GenerateUniqueDirectory();
        var modulePath = TestUtils.GenerateUniqueFile(root, ".ps1", content: "Write-Host 'Root';");
        var moduleSpec = new PathedModuleSpec(root, modulePath);
        var document = CompiledDocument.FromBuilder(new TextEditor(new TextDocument(["!DEFINE UNKNOWN_TOKEN"]))).Unwrap();
        var module = new CompiledScript(moduleSpec, document, new RequirementGroup()) {
            ResolvableParent = new ResolvableParent(root)
        };

        var output = module.GetPowerShellObject().Unwrap();
        var embeddedPayload = GetEmbeddedModulePayload(output);
        var decodedOutput = DecodeBase64Payload(embeddedPayload);

        Assert.That(decodedOutput, Does.Contain("!DEFINE UNKNOWN_TOKEN"));
    }

    private static string GetEmbeddedModulePayload(string output) {
        var match = Regex.Match(output, @"Content\s*=\s*'(?<content>[A-Za-z0-9+/=]+)'", RegexOptions.Singleline);
        Assert.That(match.Success, Is.True, "Embedded module Content payload should be present in compiled output.");
        return match.Groups["content"].Value;
    }

    private static string DecodeBase64Payload(string payload) {
        return Encoding.UTF8.GetString(Convert.FromBase64String(payload));
    }

    [Test]
    public void FillTemplate_MissingDefine_AddsErrorToProgramErrors() {
        var templateWithUnknown = "$x = 1\n# !DEFINE UNKNOWN_TOKEN\nWrite-Host 'hello'";
        var replacements = new Dictionary<string, string>();
        var method = typeof(CompiledScript).GetMethod(
            "FillTemplate",
            BindingFlags.NonPublic | BindingFlags.Static
        )!;

        var errorsBefore = Program.Errors.Count;

        method.Invoke(null, [templateWithUnknown, replacements]);

        Assert.That(Program.Errors, Has.Count.GreaterThan(errorsBefore),
            "Program.Errors should contain an error for each unresolved !DEFINE token");
    }

    [Test]
    public void GetPowerShellObject_WithIsDebugging_IndendsEmbeddedModuleObjects() {
        Program.IsDebugging = true;
        try {
            var module = CompiledLocalModuleTests.TestData.CreateModule<CompiledScript>("Write-Host 'Root';");
            var dependency = CompiledLocalModuleTests.TestData.CreateModule<CompiledLocalModule>("Write-Host 'Dep';");
            CompiledUtils.AddDependency(module, dependency);

            var output = module.GetPowerShellObject().Unwrap();

            Assert.That(output, Does.Contain("        @{"),
                "Embedded module objects should be indented by 8 spaces when Program.IsDebugging is true");
        } finally {
            Program.IsDebugging = false;
        }
    }

    [Test]
    public void GetPowerShellObject_WithTwoDependencies_IncludesBothInEmbeddedModulesAndRemoveOrder() {
        var module = CompiledLocalModuleTests.TestData.CreateModule<CompiledScript>("Write-Host 'Root';");
        var dep1 = CompiledLocalModuleTests.TestData.CreateModule<CompiledLocalModule>("Write-Host 'Dep1';");
        var dep2 = CompiledLocalModuleTests.TestData.CreateModule<CompiledLocalModule>("Write-Host 'Dep2';");
        CompiledUtils.AddDependency(module, dep1);
        CompiledUtils.AddDependency(module, dep2);

        var output = module.GetPowerShellObject().Unwrap();

        Assert.Multiple(() => {
            Assert.That(output, Does.Contain("$Script:EMBEDDED_MODULES"));
            Assert.That(output, Does.Contain("$Script:REMOVE_ORDER"));
            Assert.That(output, Does.Contain(dep1.GetNameHash().Unwrap()),
                "dep1 hash should appear in the output");
            Assert.That(output, Does.Contain(dep2.GetNameHash().Unwrap()),
                "dep2 hash should appear in the output");
            var removeOrderLine = output
                .Split('\n')
                .FirstOrDefault(line => line.Contains("$Script:REMOVE_ORDER"));
            Assert.That(removeOrderLine, Is.Not.Null);
            Assert.That(removeOrderLine, Does.Contain(dep1.GetNameHash().Unwrap()));
            Assert.That(removeOrderLine, Does.Contain(dep2.GetNameHash().Unwrap()));
        });
    }

    [Test]
    public void GetPowerShellObject_NoModuleHasMissingHash() {
        var module = CompiledLocalModuleTests.TestData.CreateModule<CompiledScript>("Write-Host 'Root';");
        var dep1 = CompiledLocalModuleTests.TestData.CreateModule<CompiledLocalModule>("Write-Host 'Dep1';");
        var dep2 = CompiledLocalModuleTests.TestData.CreateModule<CompiledLocalModule>("Write-Host 'Dep2';");
        CompiledUtils.AddDependency(module, dep1);
        CompiledUtils.AddDependency(module, dep2);

        var output = module.GetPowerShellObject().Unwrap();

        Assert.That(output, Does.Not.Contain("-000000"), "No module should have a 000000 hash; all dependencies must be resolved and embedded.");
    }

    [Test]
    public void GetPowerShellObject_IncludesModuleLockHelpers() {
        var module = CompiledLocalModuleTests.TestData.CreateModule<CompiledScript>("Write-Host 'Root';");
        var output = module.GetPowerShellObject().Unwrap();

        Assert.Multiple(() => {
            Assert.That(output, Does.Contain("function Wait-ModuleLock"));
            Assert.That(output, Does.Contain("function Complete-ModuleLock"));
            Assert.That(output, Does.Contain(".lock"));
            Assert.That(output, Does.Contain(".ready"));
            Assert.That(output, Does.Contain("ModuleLockTimeoutSeconds = 180"));
        });
    }

    [Test]
    public void GetPowerShellObject_IncludesErrorCaptureWrapper() {
        var module = CompiledLocalModuleTests.TestData.CreateModule<CompiledScript>("Write-Host 'Root';");
        var output = module.GetPowerShellObject().Unwrap();

        Assert.Multiple(() => {
            Assert.That(output, Does.Contain("function Invoke-ScriptWithErrorCapture"));
            Assert.That(output, Does.Contain("NO_ERROR_WRAPPER"));
            Assert.That(output, Does.Contain("Export-Clixml"));
            Assert.That(output, Does.Contain("Import-Clixml"));
        });
    }

    [Test]
    public void GetPowerShellObject_IncludesExecutableResolutionHelpers() {
        var module = CompiledLocalModuleTests.TestData.CreateModule<CompiledScript>("Write-Host 'Root';");
        var output = module.GetPowerShellObject().Unwrap();

        Assert.Multiple(() => {
            Assert.That(output, Does.Contain("COMPILED_POWERSHELL_PATH"));
            Assert.That(output, Does.Contain("powershell.exe"));
            Assert.That(output, Does.Contain("pwsh.exe"));
            Assert.That(output, Does.Contain("Get-Command"));
        });
    }
}
