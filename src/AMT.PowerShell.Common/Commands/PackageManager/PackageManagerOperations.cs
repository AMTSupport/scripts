// Copyright (c) 2026 James Draycott <me@racci.dev>. All Rights Reserved.
// Licensed under the AGPL-3.0-or-later License, See LICENSE in the project root
// for license information.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace AMT.PowerShell.Common.Commands.PackageManager;

internal static class PackageManagerOperations {
    private const string ChocolateyRelativePath = @"ProgramData\Chocolatey\bin\choco.exe";

    // Reported when the executable could not be started at all; never a success code.
    private const int ProcessStartFailedExitCode = -1;

    // Injectable seams for testing
    internal static Func<string?>? OsEnvironmentOverride { get; set; }
    internal static Func<string, string[], (int ExitCode, string Output)>? ProcessRunnerOverride { get; set; }
    internal static Func<ProcessStartInfo, Process>? ProcessStartOverride { get; set; }
    internal static Func<string, bool>? ExecutableExistsOverride { get; set; }

    // Detect which package manager is available based on OS and executable presence.
    internal static PackageManagerKind DetectManager() {
        var os = OsEnvironmentOverride is not null
            ? OsEnvironmentOverride()
            : Environment.GetEnvironmentVariable("OS");

        if (os?.Equals("Windows_NT", StringComparison.OrdinalIgnoreCase) != true) {
            return PackageManagerKind.Unsupported;
        }

        // Verify the executable is present before claiming the manager is available.
        var exe = GetExecutable(PackageManagerKind.Chocolatey);
        var exists = ExecutableExistsOverride is not null
            ? ExecutableExistsOverride(exe)
            : File.Exists(exe);

        return exists ? PackageManagerKind.Chocolatey : PackageManagerKind.Unsupported;
    }

    // Build the executable path for the detected manager.
    internal static string GetExecutable(PackageManagerKind manager) => manager switch {
        PackageManagerKind.Chocolatey => BuildChocolateyPath(),
        _ => throw new NotSupportedException($"No executable for manager '{manager}'."),
    };

    // Run choco list --exact to test installation.
    // choco exits 0 whether or not the package is found, so we parse
    // the --limit-output lines (format: "name|version") to detect presence.
    internal static bool IsInstalled(PackageManagerKind manager, string packageName) {
        var executable = GetExecutable(manager);
        var args = new List<string> { "list", "--exact", "--limit-output", "--no-progress" };

        // Chocolatey 2.x lists local packages by default.
        // 1.x queries remote feeds unless --local-only is passed;
        // without it, uninstalled packages report as installed.
        if (RequiresLocalOnlyFlag(executable)) {
            args.Add("--local-only");
        }

        args.Add(packageName);

        var (exitCode, output, _) = Run(executable, args.ToArray());
        if (exitCode != 0) {
            return false;
        }

        var prefix = packageName + "|";
        return output
            .Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
            .Any(line => line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    // Chocolatey maps MSI results to exit codes.
    // 3010 and 1641 mean success with a pending reboot.
    internal static bool IsInstallSuccess(int exitCode) => exitCode == 0 || exitCode == 1641 || exitCode == 3010;

    // 1605 (not installed) and 1614 (uninstalled) are successful uninstall outcomes.
    internal static bool IsUninstallSuccess(int exitCode) =>
        IsInstallSuccess(exitCode) || exitCode == 1605 || exitCode == 1614;

    // Enhanced exit codes report 2 when no update is available.
    internal static bool IsUpdateSuccess(int exitCode) => IsInstallSuccess(exitCode) || exitCode == 2;

    // Run choco install, appending checksum args when sha256 is supplied.
    internal static (int ExitCode, string Output, Exception? Error) Install(
        PackageManagerKind manager,
        string packageName,
        string? sha256 = null) {
        var args = new List<string> { "install", "--confirm", "--limit-output", "--no-progress", "--exact", packageName };
        if (!string.IsNullOrEmpty(sha256)) {
            args.Add("--checksum");
            args.Add(sha256!);
            args.Add("--checksum-type");
            args.Add("sha256");
        }
        return Run(GetExecutable(manager), args.ToArray());
    }

    // Run choco uninstall.
    internal static (int ExitCode, string Output, Exception? Error) Uninstall(PackageManagerKind manager, string packageName) =>
        Run(
            GetExecutable(manager),
            new[] { "uninstall", "--confirm", "--limit-output", "--no-progress", "--exact", packageName });

    // Run choco upgrade.
    internal static (int ExitCode, string Output, Exception? Error) Update(PackageManagerKind manager, string packageName) =>
        Run(
            GetExecutable(manager),
            new[] { "upgrade", "--confirm", "--limit-output", "--no-progress", "--exact", packageName });

    // Construct an absolute path to choco.exe.
    // Path.Combine("C:", "ProgramData\...") produces drive-relative "C:ProgramData\..." on Windows.
    // Appending a backslash directly gives the absolute "C:\ProgramData\...".
    private static string BuildChocolateyPath() {
        var systemDrive = (Environment.GetEnvironmentVariable("SystemDrive") ?? "C:")
            .TrimEnd('\\', '/');
        return systemDrive + @"\" + ChocolateyRelativePath;
    }

    // Chocolatey 1.x searches remote feeds for 'list' unless --local-only is passed.
    // 2.x lists local packages by default.
    private static bool RequiresLocalOnlyFlag(string executable) {
        var (exitCode, output, _) = Run(executable, new[] { "--version" });
        if (exitCode != 0) {
            // Unknown version: 1.x needs the flag and 2.x still accepts it.
            return true;
        }

        foreach (var line in output.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)) {
            if (Version.TryParse(line.Trim(), out var version)) {
                return version.Major < 2;
            }
        }

        return true;
    }

    private static (int ExitCode, string Output, Exception? Error) Run(string executable, string[] args) {
        if (ProcessRunnerOverride is not null) {
            var (overrideExitCode, overrideOutput) = ProcessRunnerOverride(executable, args);
            return (overrideExitCode, overrideOutput, null);
        }

        var psi = new ProcessStartInfo {
            FileName = executable,
            Arguments = string.Join(" ", args.Select(a => QuoteArg(a))),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        Process? process;
        try {
            process = ProcessStartOverride is not null ? ProcessStartOverride(psi) : Process.Start(psi);
        } catch (Win32Exception ex) {
            // Executable vanished after detection, or is not accessible.
            return (ProcessStartFailedExitCode, ex.Message, ex);
        } catch (InvalidOperationException ex) {
            return (ProcessStartFailedExitCode, ex.Message, ex);
        }

        if (process is null) {
            return (
                ProcessStartFailedExitCode,
                $"Failed to start '{executable}'.",
                new InvalidOperationException($"Failed to start '{executable}'."));
        }

        using (process) {
            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            process.WaitForExit();
            Task.WaitAll(stdoutTask, stderrTask);

            var output = string.Concat(stdoutTask.Result, Environment.NewLine, stderrTask.Result);
            return (process.ExitCode, output, null);
        }
    }

    // Quote an argument that contains spaces.
    private static string QuoteArg(string arg) =>
        arg.IndexOf(' ') >= 0 ? $"\"{ arg }\"" : arg;
}
