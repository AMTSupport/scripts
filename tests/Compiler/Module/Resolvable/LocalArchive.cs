// Copyright (c) 2024, 2026 James Draycott <me@racci.dev>. All Rights Reserved.
// Licensed under the AGPL-3.0-or-later License, See LICENSE in the project root
// for license information.

using Compiler.Module.Resolvable;
using Compiler.Requirements;
using LanguageExt;

namespace Compiler.Test.Module.Resolvable;

[TestFixture]
public class LocalArchiveModuleTests {
    [Test]
    public async Task ResolveRequirements_LocalPsd1_PreservesFilePathAndSkipsTextPath() {
        var sourceRoot = TestUtils.GenerateUniqueDirectory();
        var moduleDir = Path.Combine(sourceRoot, "Pkg");
        Directory.CreateDirectory(moduleDir);

        var psd1Path = Path.Combine(moduleDir, "Pkg.psd1");
        var psm1Path = Path.Combine(moduleDir, "Pkg.psm1");
        await File.WriteAllTextAsync(psd1Path, @"@{
    ModuleVersion = '1.0.0'
    PowerShellVersion = '5.1'
    FunctionsToExport = @('Invoke-Pkg')
    RequiredModules = @(
        'Pester',
        @{ ModuleName = 'ThreadJob'; ModuleVersion = '2.0.3' }
    )
}");
        await File.WriteAllTextAsync(psm1Path, "function Invoke-Pkg { 'Pkg' }");

        var module = new ResolvableLocalModule(new Compiler.Requirements.PathedModuleSpec(sourceRoot, psd1Path));
        var result = await module.ResolveRequirements();
        var compiled = await module.IntoCompiled(new ResolvableParent(sourceRoot));

        Assert.Multiple(() => {
            Assert.That(result.IsNone, Is.True);
            Assert.That(compiled.IsOk(out var value, out _), Is.True);
            Assert.That(value, Is.InstanceOf<Compiler.Module.Compiled.CompiledLocalArchiveModule>());
            Assert.That(value.Type, Is.EqualTo(Compiler.Module.Compiled.ContentType.Zip));
            Assert.That(value.Version, Is.EqualTo(new Version(1, 0, 0)));
            Assert.That(value.GetExportedFunctions(), Does.Contain("Invoke-Pkg"));
            Assert.That(module.Requirements.GetRequirements<Compiler.Requirements.PSVersionRequirement>(), Has.Count.EqualTo(1));
            Assert.That(module.Requirements.GetRequirements<ModuleSpec>().Select(spec => spec.Name), Does.Contain("Pester"));
            Assert.That(module.Requirements.GetRequirements<ModuleSpec>().Select(spec => spec.Name), Does.Contain("ThreadJob"));
        });
    }

    [Test]
    public async Task ResolveRequirements_LocalPsd1_ScalarRequiredModules_AreNormalised() {
        var sourceRoot = TestUtils.GenerateUniqueDirectory();
        var moduleDir = Path.Combine(sourceRoot, "Pkg");
        Directory.CreateDirectory(moduleDir);

        var psd1Path = Path.Combine(moduleDir, "Pkg.psd1");
        await File.WriteAllTextAsync(psd1Path, @"@{
    ModuleVersion = '1.0.0'
    RequiredModules = 'Pester'
}");

        var module = new ResolvableLocalModule(new PathedModuleSpec(sourceRoot, psd1Path));
        var result = await module.ResolveRequirements();

        Assert.Multiple(() => {
            Assert.That(result.IsNone, Is.True);
            Assert.That(module.Requirements.GetRequirements<ModuleSpec>().Select(spec => spec.Name), Does.Contain("Pester"));
        });
    }

    [Test]
    public async Task ResolveRequirements_LocalPsd1_SingleHashtableRequiredModule_IsNormalised() {
        var sourceRoot = TestUtils.GenerateUniqueDirectory();
        var moduleDir = Path.Combine(sourceRoot, "Pkg");
        Directory.CreateDirectory(moduleDir);

        var psd1Path = Path.Combine(moduleDir, "Pkg.psd1");
        await File.WriteAllTextAsync(psd1Path, @"@{
    ModuleVersion = '1.0.0'
    RequiredModules = @{ ModuleName = 'ThreadJob'; ModuleVersion = '2.0.3' }
}");

        var module = new ResolvableLocalModule(new PathedModuleSpec(sourceRoot, psd1Path));
        var result = await module.ResolveRequirements();

        Assert.Multiple(() => {
            Assert.That(result.IsNone, Is.True);
            var requirement = module.Requirements.GetRequirements<ModuleSpec>().FirstOrDefault(spec => spec.Name == "ThreadJob");
            Assert.That(requirement, Is.Not.Null);
            Assert.That(requirement!.MinimumVersion, Is.EqualTo(new Version(2, 0, 3)));
        });
    }

    [Test]
    public async Task GetExportedFunctions_LocalPsd1_ScalarHashtableExport_IsNormalised() {
        var sourceRoot = TestUtils.GenerateUniqueDirectory();
        var moduleDir = Path.Combine(sourceRoot, "Pkg");
        Directory.CreateDirectory(moduleDir);

        var psd1Path = Path.Combine(moduleDir, "Pkg.psd1");
        await File.WriteAllTextAsync(psd1Path, @"@{
    ModuleVersion = '1.0.0'
    RootModule = 'Pkg.psm1'
    FunctionsToExport = @{ 'Invoke-Pkg' = $true }
}");
        await File.WriteAllTextAsync(Path.Combine(moduleDir, "Pkg.psm1"), "function Invoke-Pkg { 'Pkg' }");

        var module = new ResolvableLocalModule(new PathedModuleSpec(sourceRoot, psd1Path));
        await module.ResolveRequirements();
        var compiled = (await module.IntoCompiled(new ResolvableParent(sourceRoot))).Unwrap();

        Assert.That(compiled.GetExportedFunctions(), Does.Contain("Invoke-Pkg"));
    }

    [Test]
    public async Task IntoCompiled_PackagedArchiveBytes_AreReproducible() {
        var sourceRoot = TestUtils.GenerateUniqueDirectory();
        var moduleDir = Path.Combine(sourceRoot, "Pkg");
        Directory.CreateDirectory(moduleDir);

        var psd1Path = Path.Combine(moduleDir, "Pkg.psd1");
        await File.WriteAllTextAsync(psd1Path, @"@{
    ModuleVersion = '1.0.0'
    RootModule = 'Pkg.psm1'
}");
        await File.WriteAllTextAsync(Path.Combine(moduleDir, "Pkg.psm1"), "function Invoke-Pkg { 'Pkg' }");

        var firstModule = new ResolvableLocalModule(new PathedModuleSpec(sourceRoot, psd1Path));
        var secondModule = new ResolvableLocalModule(new PathedModuleSpec(sourceRoot, psd1Path));
        await firstModule.ResolveRequirements();
        await secondModule.ResolveRequirements();

        var first = (await firstModule.IntoCompiled(new ResolvableParent(sourceRoot))).Unwrap();
        var second = (await secondModule.IntoCompiled(new ResolvableParent(sourceRoot))).Unwrap();

        Assert.That(first.GetContentBytes().Unwrap(), Is.EqualTo(second.GetContentBytes().Unwrap()));
    }

    [Test]
    public async Task InvalidManifest_IsReportedAsFinError() {
        var sourceRoot = TestUtils.GenerateUniqueDirectory();
        var moduleDir = Path.Combine(sourceRoot, "Bad");
        Directory.CreateDirectory(moduleDir);

        var psd1Path = Path.Combine(moduleDir, "Bad.psd1");
        await File.WriteAllTextAsync(psd1Path, "@{ ModuleVersion = ; }");

        var module = new ResolvableLocalModule(new PathedModuleSpec(sourceRoot, psd1Path));
        var result = await module.ResolveRequirements();
        var compiled = await module.IntoCompiled(new ResolvableParent(sourceRoot));

        Assert.Multiple(() => {
            Assert.That(result.IsSome, Is.True);
            Assert.That(compiled.IsFail, Is.True);
        });
    }

    [Test]
    public async Task ResolveRequirements_LocalPsd1_SkipsCompilerInjectedHelperModules() {
        var sourceRoot = TestUtils.GenerateUniqueDirectory();
        var moduleDir = Path.Combine(sourceRoot, "Pkg");
        Directory.CreateDirectory(moduleDir);

        var psd1Path = Path.Combine(moduleDir, "Pkg.psd1");
        await File.WriteAllTextAsync(psd1Path, @"@{
    ModuleVersion = '1.0.0'
    RootModule = 'Pkg.psm1'
    FunctionsToExport = @('Invoke-Pkg')
}");
        await File.WriteAllTextAsync(Path.Combine(moduleDir, "Pkg.psm1"), "function Invoke-Pkg { 'Pkg' }");

        var module = new ResolvableLocalModule(new Compiler.Requirements.PathedModuleSpec(sourceRoot, psd1Path));
        await module.ResolveRequirements();

        Assert.That(module.Requirements.GetRequirements<ModuleSpec>().Select(spec => spec.Name), Does.Not.Contain("Analyser"));
        Assert.That(module.Requirements.GetRequirements<ModuleSpec>().Select(spec => spec.Name), Does.Not.Contain("ModuleUtils"));
    }
}
