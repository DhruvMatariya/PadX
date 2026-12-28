namespace PadX.Core.Configuration;

/// <summary>File operations and an exclusive transaction lock for one configuration store.</summary>
public interface IConfigurationStorage
{
    string PrimaryPath { get; }
    string BackupPath { get; }

    ValueTask<IDisposable> AcquireAsync(CancellationToken cancellationToken);
    Task<byte[]> ReadAsync(string path, CancellationToken cancellationToken);
    async Task<byte[]> ReadPortableAsync(string path, int limit, CancellationToken cancellationToken)
    {
        var bytes = await ReadAsync(path, cancellationToken).ConfigureAwait(false);
        return bytes.Length <= limit ? bytes : throw new InvalidDataException("The configuration exceeds the sharing size limit.");
    }

    Task WriteAtomicallyAsync(string path, ReadOnlyMemory<byte> content, bool overwrite,
        CancellationToken cancellationToken);
}
