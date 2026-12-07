using System;
using System.Linq;
using System.Management.Automation;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace AMT.PowerShell.Common.Commands.Registry;

internal readonly struct RegistryLocation {
    internal RegistryLocation(RegistryHive hive, string subKey) {
        this.Hive = hive;
        this.SubKey = subKey;
    }

    internal RegistryHive Hive { get; }

    internal string SubKey { get; }
}

internal static class RegistryHelper {
    private const string NotSupportedErrorId = "AMT.Registry.PlatformNotSupported";

    private const string CoreProviderPrefix = "Microsoft.PowerShell.Core\\Registry::";
    private const string ProviderPrefix = "Registry::";

    internal static bool IsRegistrySupported =>
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

    internal static void WriteUnsupportedError(PSCmdlet cmdlet) =>
        cmdlet.WriteError(new ErrorRecord(
            new PlatformNotSupportedException("Registry operations are only supported on Windows."),
            NotSupportedErrorId,
            ErrorCategory.NotImplemented,
            null));

    // Accepts provider paths (HKLM:\..., Registry::HKEY_...), root names with or
    // without a colon, and forward or back slashes.
    internal static RegistryLocation ResolvePath(string path) {
        if (string.IsNullOrWhiteSpace(path)) {
            throw new PSArgumentException("Registry path is required.", nameof(path));
        }

        var value = path!.Trim();
        if (value.StartsWith(CoreProviderPrefix, StringComparison.OrdinalIgnoreCase)) {
            value = value.Substring(CoreProviderPrefix.Length);
        } else if (value.StartsWith(ProviderPrefix, StringComparison.OrdinalIgnoreCase)) {
            value = value.Substring(ProviderPrefix.Length);
        }

        value = value.Replace('/', '\\').TrimStart('\\');

        var separator = value.IndexOfAny(new[] { ':', '\\' });
        var root = separator < 0 ? value : value.Substring(0, separator);
        var subKey = separator < 0 ? string.Empty : value.Substring(separator + 1).Trim('\\');

        var hive = root.ToUpperInvariant() switch {
            "HKLM" or "HKEY_LOCAL_MACHINE" => RegistryHive.LocalMachine,
            "HKCU" or "HKEY_CURRENT_USER" => RegistryHive.CurrentUser,
            "HKCR" or "HKEY_CLASSES_ROOT" => RegistryHive.ClassesRoot,
            "HKU" or "HKEY_USERS" => RegistryHive.Users,
            "HKCC" or "HKEY_CURRENT_CONFIG" => RegistryHive.CurrentConfig,
            _ => throw new PSArgumentException(
                $"Registry path '{path}' does not start with a supported root key.", nameof(path))
        };

        return new RegistryLocation(hive, subKey);
    }

    // Returns null when the key does not exist.
    internal static RegistryKey? OpenRead(string path) {
        var location = ResolvePath(path);
        using var baseKey = RegistryKey.OpenBaseKey(location.Hive, RegistryView.Default);
        return baseKey.OpenSubKey(location.SubKey, writable: false);
    }

    // Returns null when the key does not exist.
    internal static RegistryKey? OpenWrite(string path) {
        var location = ResolvePath(path);
        using var baseKey = RegistryKey.OpenBaseKey(location.Hive, RegistryView.Default);
        return baseKey.OpenSubKey(location.SubKey, writable: true);
    }

    // Creates intermediate keys; CreateSubKey is the recursive create.
    internal static RegistryKey? CreateWrite(string path) {
        var location = ResolvePath(path);
        using var baseKey = RegistryKey.OpenBaseKey(location.Hive, RegistryView.Default);
        return baseKey.CreateSubKey(location.SubKey, writable: true);
    }

    // Registry value names are case-insensitive.
    internal static bool HasValue(RegistryKey key, string name) =>
        key.GetValueNames().Any(valueName => string.Equals(valueName, name, StringComparison.OrdinalIgnoreCase));
}
