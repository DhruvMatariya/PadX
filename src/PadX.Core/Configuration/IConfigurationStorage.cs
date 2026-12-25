namespace PadX.Core.Configuration;

/// <summary>File operations and an exclusive transaction lock for one configuration store.</summary>
public interface IConfigurationStorage
{
    string PrimaryPath { get; }
    string BackupPath { get; }

    ValueTask<IDisposable> AcquireAsync(CancellationToken cancellationToken);
    Task<byte[]> ReadAsync(string path, CancellationToken cancellationToken);
    Task WriteAtomicallyAsync(string path, ReadOnlyMemory<byte> content, bool overwrite,
        CancellationToken cancellationToken);
}
