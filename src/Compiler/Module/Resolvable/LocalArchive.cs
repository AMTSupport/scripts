using System.Collections;
using System.Management.Automation;
using Compiler.Requirements;
using LanguageExt;

namespace Compiler.Module.Resolvable;

public partial class ResolvableLocalModule {
    private Hashtable? PackagedManifest;

    private Fin<Unit> ReadPackagedManifestRequirements() {
        var manifestResult = this.GetPackagedManifest();
        if (manifestResult.IsErr(out var error, out var manifest)) return error;

        if (manifest["PowerShellVersion"] is string psVersion && Version.TryParse(psVersion, out var psVersionValue)) {
            lock (this.Requirements) {
                this.Requirements.AddRequirement(new PSVersionRequirement(psVersionValue));
            }
        }

        object[] requiredModules = manifest["RequiredModules"] switch {
            object[] array => array,
            null => [],
            var scalar => [scalar]
        };

        foreach (var requiredModule in requiredModules) {
            if (requiredModule is string moduleName && !string.IsNullOrWhiteSpace(moduleName)) {
                lock (this.Requirements) {
                    this.Requirements.AddRequirement(new ModuleSpec(moduleName));
                }

                continue;
            }

            if (requiredModule is not Hashtable requiredModuleTable) continue;

            var tableModuleName = requiredModuleTable["ModuleName"]?.ToString();
            if (string.IsNullOrWhiteSpace(tableModuleName)) continue;

            _ = Version.TryParse(requiredModuleTable["ModuleVersion"]?.ToString(), out var minimumVersion);
            _ = Version.TryParse(requiredModuleTable["MaximumVersion"]?.ToString(), out var maximumVersion);
            _ = Version.TryParse(requiredModuleTable["RequiredVersion"]?.ToString(), out var requiredVersion);
            _ = Guid.TryParse(requiredModuleTable["GUID"]?.ToString(), out var guid);

            lock (this.Requirements) {
                this.Requirements.AddRequirement(new ModuleSpec(tableModuleName, guid == Guid.Empty ? null : guid, minimumVersion, maximumVersion, requiredVersion));
            }
        }

        return Unit.Default;
    }

    private Fin<Hashtable> GetPackagedManifest() {
        if (this.PackagedManifest != null) return this.PackagedManifest;

        var manifestPath = this.ModuleSpec.FullPath;
        try {
            var manifestResult = Program.RunPowerShell($"Import-PowerShellDataFile -LiteralPath '{manifestPath.Replace("'", "''")}'");
            if (manifestResult.IsErr(out var error, out var objects)) return error;

            if (objects.Count == 0 || objects[0].BaseObject is not Hashtable manifest) {
                return Error.New($"PowerShell returned no manifest data for '{manifestPath}'.");
            }

            this.PackagedManifest = manifest;
            return manifest;
        } catch (Exception ex) {
            return Error.New($"Failed to import packaged manifest '{manifestPath}'.", ex);
        }
    }
}
