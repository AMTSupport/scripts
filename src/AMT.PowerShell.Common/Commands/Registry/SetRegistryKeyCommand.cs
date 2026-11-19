using System;
using System.Collections;
using System.Globalization;
using System.Linq;
using System.Management.Automation;
using Microsoft.Win32;

namespace AMT.PowerShell.Common.Commands.Registry;

/// <summary>Creates or updates a registry value, creating intermediate key nodes as needed.</summary>
/// <remarks>
/// If the target value already exists it is updated in place; otherwise a new value is created
/// with the specified type. All intermediate registry path segments are created if absent.
/// Uses ShouldProcess to support -WhatIf and -Confirm.
/// Only supported on Windows.
/// </remarks>
/// <example>
/// <code>Set-RegistryKey -Path 'HKLM:\SOFTWARE\MyApp' -Key 'Enabled' -Value 1 -Kind DWord</code>
/// Creates or updates the Enabled DWord value under HKLM:\SOFTWARE\MyApp.
/// </example>
[Cmdlet(VerbsCommon.Set, "RegistryKey", SupportsShouldProcess = true)]
public sealed class SetRegistryKeyCommand : PSCmdlet {
    /// <summary>The registry path to the key container (e.g., <c>HKLM:\SOFTWARE\MyApp</c>).</summary>
    [Parameter(Mandatory = true, Position = 0)]
    [ValidateNotNullOrEmpty]
    public string Path { get; set; } = string.Empty;

    /// <summary>The name of the registry value to create or update.</summary>
    [Parameter(Mandatory = true, Position = 1)]
    [ValidateNotNullOrEmpty]
    public string Key { get; set; } = string.Empty;

    /// <summary>The data to write to the registry value.</summary>
    [Parameter(Mandatory = true, Position = 2)]
    public object Value { get; set; } = null!;

    /// <summary>The registry value type (e.g., DWord, String, ExpandString).</summary>
    [Parameter(Mandatory = true, Position = 3)]
    public RegistryValueKind Kind { get; set; }

    protected override void ProcessRecord() {
        if (!RegistryHelper.IsRegistrySupported) {
            RegistryHelper.WriteUnsupportedError(this);
            return;
        }

        if (!this.ShouldProcess(this.Path, $"Set registry value '{this.Key}'")) {
            return;
        }

        // CreateSubKey creates every missing path segment.
        using var key = RegistryHelper.CreateWrite(this.Path);
        if (key is null) {
            this.ThrowTerminatingError(new ErrorRecord(
                new InvalidOperationException($"Failed to open or create registry key '{this.Path}'."),
                "AMT.Registry.OpenFailed",
                ErrorCategory.OpenError,
                this.Path));
            return;
        }

        key.SetValue(this.Key, CoerceValue(this.Value, this.Kind), this.Kind);
    }

    // Matches the coercion the PowerShell registry provider performs.
    private static object CoerceValue(object value, RegistryValueKind kind) => kind switch {
        RegistryValueKind.DWord => Convert.ToInt32(value, CultureInfo.InvariantCulture),
        RegistryValueKind.QWord => Convert.ToInt64(value, CultureInfo.InvariantCulture),
        RegistryValueKind.String or RegistryValueKind.ExpandString => value?.ToString() ?? string.Empty,
        RegistryValueKind.MultiString => ToMultiString(value),
        _ => value
    };

    private static string[] ToMultiString(object value) {
        if (value is string text) {
            return new[] { text };
        }

        if (value is IEnumerable enumerable) {
            return enumerable
                .Cast<object?>()
                .Select(item => item?.ToString() ?? string.Empty)
                .ToArray();
        }

        return new[] { value?.ToString() ?? string.Empty };
    }
}
