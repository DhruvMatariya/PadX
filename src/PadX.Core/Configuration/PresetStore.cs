using System.Text.Json;

namespace PadX.Core.Configuration;

public sealed record PresetInfo(Guid Id, string Name, string Description, DateTimeOffset Created, Guid Revision);
public sealed record PresetList(IReadOnlyList<PresetInfo> Items, int Unreadable);

/// <summary>Local metadata surrounds a complete V2 document. Only generated IDs become filenames.</summary>
public sealed class PresetStore(string directory, IPadXConfigurationManager manager)
{
    private sealed record Document(PresetInfo Info, JsonElement Configuration);
    private readonly FileConfigurationStorage files = new(directory);
    private readonly string root = Path.GetFullPath(directory);
    private static readonly JsonSerializerOptions Options = new(ConfigurationJson.Options) { AllowDuplicateProperties = false };

    private string FileFor(Guid id) => Path.Combine(root, $"{id:N}.preset");

    private static void CheckMetadata(PresetInfo info)
    {
        if (info.Id == Guid.Empty || info.Revision == Guid.Empty || info.Created == default ||
            string.IsNullOrWhiteSpace(info.Name) || info.Name.Length > 80 || info.Name != info.Name.Trim() ||
            info.Name.EndsWith('.') || info.Name.Any(ch => char.IsControl(ch) || "<>:\"/\\|?*".Contains(ch)))
            throw new InvalidDataException("Use a preset name of 1–80 characters without path symbols or a trailing dot.");
        if (info.Description == null || info.Description.Length > 400 || info.Description.Any(char.IsControl))
            throw new InvalidDataException("Use a single-line description of up to 400 characters.");
    }

    private async Task<Document> ReadAsync(Guid id, CancellationToken token)
    {
        var path = FileFor(id);
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("Linked presets are unsupported.");
        var bytes = await files.ReadPortableAsync(path, PortableConfiguration.MaxBytes + 8192, token);
        var doc = JsonSerializer.Deserialize<Document>(bytes, Options);
        if (doc?.Info == null || doc.Info.Id != id)
            throw new InvalidDataException("Invalid preset identity.");
        CheckMetadata(doc.Info);
        return doc;
    }

    private async Task<Document> CurrentAsync(PresetInfo expected, CancellationToken token)
    {
        var doc = await ReadAsync(expected.Id, token);
        if (doc.Info != expected)
            throw new InvalidDataException("The preset changed. Refresh the list and try again.");
        return doc;
    }

    public async Task<PresetList> ListAsync(CancellationToken token = default)
    {
        using var lease = await files.AcquireAsync(token);
        return await ScanAsync(token);
    }

    private async Task<PresetList> ScanAsync(CancellationToken token)
    {
        var items = new List<PresetInfo>();
        int invalid = 0;
        foreach (var path in Directory.EnumerateFiles(root, "*.preset"))
        {
            token.ThrowIfCancellationRequested();
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var id))
                continue;
            try { items.Add((await ReadAsync(id, token)).Info); }
            catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
            {
                invalid++;
            }
        }
        return new(items.OrderBy(info => info.Name, StringComparer.OrdinalIgnoreCase).ToArray(), invalid);
    }

    public async Task<PresetInfo> SaveAsync(string name, string description, CancellationToken token = default)
    {
        var info = new PresetInfo(Guid.NewGuid(), name.Trim().Normalize(), description.Trim(), DateTimeOffset.UtcNow, Guid.NewGuid());
        CheckMetadata(info);
        var snapshot = manager.GetCurrent();
        var doc = new Document(info, JsonSerializer.SerializeToElement(snapshot, ConfigurationJson.Options));
        using var lease = await files.AcquireAsync(token);
        return await WriteAsync(doc, false, token);
    }

    public async Task<PresetInfo> RenameAsync(PresetInfo expected, string name, CancellationToken token = default)
    {
        using var lease = await files.AcquireAsync(token);
        var doc = await CurrentAsync(expected, token);
        var info = expected with { Name = name.Trim().Normalize(), Revision = Guid.NewGuid() };
        return await WriteAsync(doc with { Info = info }, true, token);
    }

    private async Task<PresetInfo> WriteAsync(Document doc, bool overwrite, CancellationToken token)
    {
        CheckMetadata(doc.Info);
        var existing = await ScanAsync(token);
        if (existing.Items.Any(item => item.Id != doc.Info.Id &&
            string.Equals(item.Name, doc.Info.Name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("A preset with this name already exists.");
        var result = Validate(doc);
        if (result.Status != ConfigurationStatus.Success)
            throw new InvalidDataException(result.Diagnostics[0].Message);
        await files.WriteAtomicallyAsync(FileFor(doc.Info.Id), JsonSerializer.SerializeToUtf8Bytes(doc, Options), overwrite, token);
        return doc.Info;
    }

    private static ConfigurationResult Validate(Document doc) =>
        ConfigurationService.Parse("", JsonSerializer.SerializeToUtf8Bytes(doc.Configuration, Options), portable: true);

    public async Task<ConfigurationResult> PreviewAsync(PresetInfo expected, CancellationToken token = default)
    {
        using var lease = await files.AcquireAsync(token);
        return Validate(await CurrentAsync(expected, token));
    }

    public async Task DeleteAsync(PresetInfo expected, CancellationToken token = default)
    {
        using var lease = await files.AcquireAsync(token);
        await CurrentAsync(expected, token);
        token.ThrowIfCancellationRequested();
        File.Delete(FileFor(expected.Id));
    }
}
