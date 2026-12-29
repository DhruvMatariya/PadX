using System.Diagnostics;

namespace PadX.Core.Configuration;

/// <summary>Stores a configuration and its backup in an application-specific directory.</summary>
public sealed class FileConfigurationStorage : IConfigurationStorage
{
    public const string FileName = "configuration.v2.json";
    private const string TempPrefix = ".padx-configuration-v2-";
    private const string LockFileName = ".padx-configuration-v2.lock";
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(5);
    private readonly string directory;

    public FileConfigurationStorage(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        this.directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        PrimaryPath = Path.Combine(this.directory, FileName);
        BackupPath = PrimaryPath + ".bak";
    }

    public string PrimaryPath { get; }
    public string BackupPath { get; }

    public static FileConfigurationStorage ForCurrentUser()
    {
        var applicationData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrWhiteSpace(applicationData) || !Path.IsPathFullyQualified(applicationData))
            throw new InvalidOperationException("The current user's application data folder is unavailable.");
        return new(Path.Combine(applicationData, "PadX"));
    }

    public async ValueTask<IDisposable> AcquireAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, LockFileName);
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            FileStream handle;
            try
            {
                handle = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException ex) when (IsLockContention(ex))
            {
                if (Stopwatch.GetElapsedTime(started) >= LockTimeout)
                    throw new ConfigurationStorageBusyException($"Timed out waiting for the configuration lock at '{path}'.", ex);
                await Task.Delay(25, cancellationToken).ConfigureAwait(false);
                continue;
            }

            try
            {
                CleanAbandonedFiles();
                cancellationToken.ThrowIfCancellationRequested();
                return handle;
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }
    }

    public Task<byte[]> ReadAsync(string path, CancellationToken cancellationToken) =>
        ReadPortableAsync(path, ConfigurationService.LocalByteLimit, cancellationToken);

    public async Task<byte[]> ReadPortableAsync(string path, int limit, CancellationToken token)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var length = stream.CanSeek ? stream.Length : -1;
        if (length < 0 || length > limit)
            throw new InvalidDataException($"Choose a regular file no larger than {limit / 1024} KiB.");
        var bytes = new byte[(int)length];
        await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        if (stream.ReadByte() != -1)
            throw new IOException("File changed while reading. Try again.");
        return bytes;
    }

    public async Task WriteAtomicallyAsync(string path, ReadOnlyMemory<byte> content, bool overwrite,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var destination = Path.GetFullPath(path);
        var parent = Path.GetDirectoryName(destination)!;
        Directory.CreateDirectory(parent);
        var prefix = IsStoreWrite(destination) ? TempPrefix : ".padx-export-";
        var temporary = Path.Combine(parent, $"{prefix}{Guid.NewGuid():N}.tmp");
        var ownsTemporary = false;
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, bufferSize: 4096, options: FileOptions.Asynchronous))
            {
                ownsTemporary = true;
                await stream.WriteAsync(content, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                stream.Flush(flushToDisk: true);
            }

            // Cancellable until the commit. Same-directory rename avoids a cross-volume copy.
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite);
            ownsTemporary = false;
        }
        finally
        {
            if (ownsTemporary)
                TryDelete(temporary);
        }
    }

    private bool IsStoreWrite(string path)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(path, PrimaryPath, comparison) || string.Equals(path, BackupPath, comparison) ||
            (string.Equals(Path.GetDirectoryName(path), directory, comparison) &&
                Path.GetFileName(path).StartsWith(FileName + ".invalid-", comparison));
    }

    private void CleanAbandonedFiles()
    {
        try
        {
            foreach (var path in Directory.EnumerateFiles(directory, $"{TempPrefix}*.tmp"))
            {
                var name = Path.GetFileName(path);
                if (name.Length == TempPrefix.Length + 32 + 4 &&
                    Guid.TryParseExact(name.AsSpan(TempPrefix.Length, 32), "N", out _))
                    TryDelete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort. Cleanup should not hide a usable primary or backup.
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static bool IsLockContention(IOException exception)
    {
        var code = exception.HResult & 0xffff;
        return OperatingSystem.IsWindows() ? code is 32 or 33 : code is 11 or 35;
    }
}

internal sealed class ConfigurationStorageBusyException(string message, IOException inner) : IOException(message, inner);
