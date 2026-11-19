using System;
using System.Management.Automation;
using Microsoft.Win32;

namespace AMT.PowerShell.Common.Commands.Registry;

/// <summary>Retrieves the value of a registry property at the specified path.</summary>
/// <remarks>
/// Returns <see langword="null"/> if the registry path does not exist or the named value
/// is not present under that path. Only supported on Windows.
/// </remarks>
/// <example>
/// <code>Get-RegistryKey -Path 'HKLM:\SOFTWARE\MyApp' -Key 'Version'</code>
/// Reads the Version value from HKLM:\SOFTWARE\MyApp.
/// </example>
[Cmdlet(VerbsCommon.Get, "RegistryKey")]
[OutputType(typeof(object))]
public sealed class GetRegistryKeyCommand : PSCmdlet {
    /// <summary>The registry path to the key container (e.g., <c>HKLM:\SOFTWARE\MyApp</c>).</summary>
    [Parameter(Mandatory = true, Position = 0)]
    [ValidateNotNullOrEmpty]
    public string Path { get; set; } = string.Empty;

    /// <summary>The name of the registry value to retrieve.</summary>
    [Parameter(Mandatory = true, Position = 1)]
    [ValidateNotNullOrEmpty]
    public string Key { get; set; } = string.Empty;

    protected override void ProcessRecord() {
        if (!RegistryHelper.IsRegistrySupported) {
            RegistryHelper.WriteUnsupportedError(this);
            return;
        }

        using var key = RegistryHelper.OpenRead(this.Path);
        if (key is null) {
            this.WriteObject(null);
            return;
        }

        // Unexpanded to match the PowerShell registry provider.
        this.WriteObject(key.GetValue(
            this.Key,
            null,
            RegistryValueOptions.DoNotExpandEnvironmentNames));
    }
}
