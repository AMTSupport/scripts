using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Polly;
using Polly.Retry;

namespace AMT.PowerShell.Common.Commands.Lock;

internal static class LockOperations {
    private const int TimeoutSeconds = 600;
    private const int RetryMilliseconds = 1000;

    // Retries only contention errors; every other IOException propagates.
    private static readonly ResiliencePipeline LockPipeline = new ResiliencePipelineBuilder()
        .AddRetry(new RetryStrategyOptions {
            ShouldHandle = new PredicateBuilder().Handle<IOException>(ShouldRetryLockAcquisition),
            MaxRetryAttempts = int.MaxValue - 1,
            Delay = TimeSpan.FromMilliseconds(RetryMilliseconds),
            BackoffType = DelayBackoffType.Constant,
            UseJitter = false,
        })
        .Build();

    internal static string BuildLockPath(string? scriptName, string resourceId) {
        var sanitizedScript = Sanitize(scriptName);
        var sanitizedResource = Sanitize(resourceId);

        return Path.Combine(Path.GetTempPath(), $"AMT_{sanitizedScript}_{sanitizedResource}.lock");
    }

    internal static string ResolveCallerScriptName(string? scriptNameFromParameter, string? invocationScriptName, string? invocationCommandName) {
        if (!string.IsNullOrWhiteSpace(scriptNameFromParameter)) {
            return Path.GetFileNameWithoutExtension(scriptNameFromParameter);
        }

        if (!string.IsNullOrWhiteSpace(invocationScriptName)) {
            return Path.GetFileNameWithoutExtension(invocationScriptName);
        }

        if (!string.IsNullOrWhiteSpace(invocationCommandName)) {
            return Path.GetFileNameWithoutExtension(invocationCommandName);
        }

        return "AMT";
    }

    internal static FileStream WaitForLock(string lockPath, string? lockOwner) {
        var lockDirectory = Path.GetDirectoryName(lockPath);

        if (!string.IsNullOrWhiteSpace(lockDirectory)) {
            Directory.CreateDirectory(lockDirectory);
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(TimeoutSeconds));

        try {
            return LockPipeline.Execute(
                _ => AcquireLock(lockPath, lockOwner),
                timeout.Token);
        } catch (OperationCanceledException) {
            throw new TimeoutException($"Timed out waiting for lock file '{lockPath}' after {TimeoutSeconds}s.");
        }
    }

    private static FileStream AcquireLock(string lockPath, string? lockOwner) {
        var handle = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try {
            WriteMetadata(handle, lockOwner);
            return handle;
        } catch {
            handle.Dispose();
            throw;
        }
    }

    internal static bool ShouldRetryLockAcquisition(IOException exception) {
        if (exception.GetType() != typeof(IOException)) {
            return false;
        }

        var errorCode = exception.HResult & 0xFFFF;
        if (errorCode is 32 or 33) {
            return true;
        }

        if (exception.HResult is 11 or 35 || errorCode is 11 or 35) {
            return true;
        }

        var message = exception.Message;
        return message.IndexOf("used by another process", StringComparison.OrdinalIgnoreCase) >= 0
            || message.IndexOf("sharing violation", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    internal static void ReleaseLock(IDisposable? lockHandle, string? lockPath) {
        if (lockHandle is not null) {
            try {
                lockHandle.Dispose();
            } catch {
            }
        }

        if (string.IsNullOrWhiteSpace(lockPath)) {
            return;
        }

        // Unlinking a lock file on Unix would split the lock across inodes;
        // disposing the handle already released it.
        // Keep the file as diagnostic metadata.
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
            return;
        }

        try {
            if (File.Exists(lockPath)) {
                File.Delete(lockPath);
            }
        } catch {
        }
    }

    private static string Sanitize(string? value) {
        if (string.IsNullOrEmpty(value)) {
            return string.Empty;
        }

        var source = value!;
        var builder = new StringBuilder(source.Length);
        foreach (var character in source) {
            if (char.IsLetterOrDigit(character)) {
                builder.Append(character);
            }
        }

        return builder.ToString();
    }

    private static void WriteMetadata(FileStream handle, string? lockOwner) {
        handle.SetLength(0);

        var metadata = new StringBuilder();
        metadata.Append("PID=");
        metadata.Append(Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture));

        if (!string.IsNullOrWhiteSpace(lockOwner)) {
            metadata.Append('\n');
            metadata.Append("Owner=");
            metadata.Append(lockOwner);
        }

        metadata.Append('\n');
        metadata.Append("Started=");
        metadata.Append(DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));

        var bytes = Encoding.UTF8.GetBytes(metadata.ToString());
        handle.Write(bytes, 0, bytes.Length);
        handle.Flush();
    }
}
