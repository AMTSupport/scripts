namespace AMT.PowerShell.Common.Module;

using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security;
using Polly;
using Polly.Retry;
using System.Management.Automation.Runspaces;

public sealed class RunningFlag : Flag {
    private const string IgnoredDataWarning = "Data is ignored for RunningFlag, only the PID of the running process is stored.";
    private const char MarkerSeparator = '|';
    private const int MarkerLockRetryCount = 50;
    private const int MarkerLockRetryDelayMilliseconds = 10;
    private const long ProcessStartTimeToleranceTicks = TimeSpan.TicksPerSecond;

    private static readonly ResiliencePipeline MarkerLockPipeline = new ResiliencePipelineBuilder()
        .AddRetry(new RetryStrategyOptions {
            ShouldHandle = new PredicateBuilder().Handle<IOException>(),
            MaxRetryAttempts = MarkerLockRetryCount - 1,
            Delay = TimeSpan.FromMilliseconds(MarkerLockRetryDelayMilliseconds),
            BackoffType = DelayBackoffType.Constant,
            UseJitter = false,
        })
        .Build();

    internal static Action<string>? WarningWriterOverride { get; set; }

    private string LockPath => this.FlagPath + ".lock";

    public RunningFlag() : base("running") {
    }

    public override void Set(object? data) {
        if (data is not null) {
            EmitIgnoredDataWarning();
        }

        var markerData = CreateMarkerData();

        // Serialize with stale-marker cleanup: cleanup only deletes while holding this lock,
        // so a marker written here cannot be removed after its replacement PID was observed.
        using var markerLock = this.TryAcquireMarkerLock();
        if (markerLock is null) {
            throw new IOException("Unable to acquire the running flag marker lock.");
        }

        base.Set(markerData);
    }

    public bool IsRunning() {
        if (!this.Exists()) {
            return false;
        }

        var data = this.GetData()?.ToString();
        if (!TryParseMarker(data, out var processId, out var creationTimeUtcTicks)) {
            this.RemoveIfUnchanged(data);
            return false;
        }

        if (!IsProcessRunning(processId, creationTimeUtcTicks)) {
            this.RemoveIfUnchanged(data);
            return false;
        }

        return true;
    }

    private static string CreateMarkerData() {
        using var process = Process.GetCurrentProcess();
        var processIdText = process.Id.ToString(CultureInfo.InvariantCulture);
        var creationTimeUtcTicks = TryGetStartTimeUtcTicks(process);

        return creationTimeUtcTicks is null
            ? processIdText
            : string.Concat(
                processIdText,
                MarkerSeparator.ToString(),
                creationTimeUtcTicks.Value.ToString(CultureInfo.InvariantCulture));
    }

    private static bool TryParseMarker(string? data, out int processId, out long? creationTimeUtcTicks) {
        processId = 0;
        creationTimeUtcTicks = null;

        if (string.IsNullOrWhiteSpace(data)) {
            return false;
        }

        var parts = data.Split(MarkerSeparator);
        if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out processId)) {
            return false;
        }

        if (parts.Length > 1 && long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var ticks)) {
            creationTimeUtcTicks = ticks;
        }

        return true;
    }

    private void RemoveIfUnchanged(string? expectedData) {
        try {
            using var markerLock = this.TryAcquireMarkerLock();
            if (markerLock is null) {
                return;
            }

            // Re-read under the lock: a replacement marker written after the expired PID was read
            // has different content and must be left alone.
            if (!string.Equals(this.GetData()?.ToString(), expectedData, StringComparison.Ordinal)) {
                return;
            }

            base.Remove();
        } catch (IOException) {
        } catch (UnauthorizedAccessException) {
        } catch (NotSupportedException) {
        } catch (SecurityException) {
        } catch (ArgumentException) {
        }
    }

    private FileStream? TryAcquireMarkerLock() {
        var lockPath = this.LockPath;
        var directory = Path.GetDirectoryName(lockPath);
        if (!string.IsNullOrWhiteSpace(directory)) {
            Directory.CreateDirectory(directory);
        }

        try {
            return MarkerLockPipeline.Execute(() => new FileStream(
                lockPath,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None));
        } catch (IOException) {
            return null;
        } catch (UnauthorizedAccessException) {
            return null;
        }
    }

    private static void EmitIgnoredDataWarning() {
        var warningWriter = WarningWriterOverride;
        if (warningWriter is not null) {
            warningWriter(IgnoredDataWarning);
            return;
        }

        if (TryWriteHostWarning(IgnoredDataWarning)) {
            return;
        }

        Trace.TraceWarning(IgnoredDataWarning);
    }

    private static bool TryWriteHostWarning(string message) {
        try {
            var defaultRunspace = Runspace.DefaultRunspace;
            if (defaultRunspace is null) {
                return false;
            }

            var hostProperty = defaultRunspace.GetType().GetProperty("Host", BindingFlags.Public | BindingFlags.Instance);
            var host = hostProperty?.GetValue(defaultRunspace, null);
            if (host is null) {
                return false;
            }

            var uiProperty = host.GetType().GetProperty("UI", BindingFlags.Public | BindingFlags.Instance);
            var ui = uiProperty?.GetValue(host, null);
            if (ui is null) {
                return false;
            }

            var writeWarningMethod = ui.GetType().GetMethod("WriteWarningLine", new[] { typeof(string) });
            if (writeWarningMethod is null) {
                return false;
            }

            writeWarningMethod.Invoke(ui, new object[] { message });
            return true;
        } catch (TargetInvocationException) {
            return false;
        } catch (TargetException) {
            return false;
        } catch (MethodAccessException) {
            return false;
        } catch (MemberAccessException) {
            return false;
        } catch (InvalidOperationException) {
            return false;
        } catch (NotSupportedException) {
            return false;
        }
    }

    private static bool IsProcessRunning(int processId, long? expectedCreationTimeUtcTicks) {
        try {
            using var process = Process.GetProcessById(processId);
            if (process.HasExited) {
                return false;
            }

            if (expectedCreationTimeUtcTicks is null) {
                return true;
            }

            if (expectedCreationTimeUtcTicks.Value < 0) {
                return false;
            }

            var actualCreationTimeUtcTicks = TryGetStartTimeUtcTicks(process);
            if (actualCreationTimeUtcTicks is null) {
                return true;
            }

            // A recycled PID starts a new process with a different creation time.
            var difference = Math.Abs(actualCreationTimeUtcTicks.Value - expectedCreationTimeUtcTicks.Value);
            return difference <= ProcessStartTimeToleranceTicks;
        } catch (ArgumentException) {
            return false;
        } catch (InvalidOperationException) {
            return false;
        } catch (NotSupportedException) {
            return false;
        } catch (Win32Exception) {
            return false;
        }
    }

    private static long? TryGetStartTimeUtcTicks(Process process) {
        try {
            return process.StartTime.ToUniversalTime().Ticks;
        } catch (InvalidOperationException) {
            return null;
        } catch (NotSupportedException) {
            return null;
        } catch (Win32Exception) {
            return null;
        }
    }
}
