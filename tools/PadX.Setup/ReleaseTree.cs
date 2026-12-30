using System.Security.Cryptography;
using System.Text.Json;

namespace PadX.Setup;

// Only walk observed entries. Never turn a manifest string into a deletion path.
internal static class ReleaseTree
{
    internal const string Receipt = ".padx-release";
    internal const string Removal = "PadX-Uninstall.exe";
    internal const string Desktop = "PadX.App.exe";

    internal static void RejectLink(string path)
    {
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException($"Linked installation paths are unsupported. Check {path}");
    }

    internal static string Hash(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }

    internal static Dictionary<string, string> Inspect(string root)
    {
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Visit(string directory)
        {
            RejectLink(directory);
            foreach (var path in Directory.EnumerateFileSystemEntries(directory))
            {
                RejectLink(path);
                var relative = Path.GetRelativePath(root, path);
                if (Directory.Exists(path))
                {
                    files.Add(relative, "directory");
                    Visit(path);
                }
                else if (relative != Receipt)
                    files.Add(relative, Hash(path));
            }
        }
        Visit(root);
        return files;
    }

    internal static string Seal(string root)
    {
        var files = Inspect(root);
        foreach (var item in new[] { Desktop, Removal, Path.Combine("reader", "PadX.Reader.exe"),
                     Path.Combine("reader", "PadX.Reader.dll"), "PadX.App.dll" })
            if (!files.TryGetValue(item, out var hash) || hash.Length != 64)
                throw new IOException($"Missing release component {item}.");
        var receipt = Path.Combine(root, Receipt);
        using (var file = new FileStream(receipt, FileMode.CreateNew))
            JsonSerializer.Serialize(file, files);
        return Hash(receipt);
    }

    internal static Dictionary<string, string> Verify(string root, string? expected)
    {
        RejectLink(root);
        var path = Path.Combine(root, Receipt);
        if (expected == null || !File.Exists(path))
            throw new IOException($"Unrecognized installation at {root}. Move it aside before installing.");
        RejectLink(path);
        if (Hash(path) != expected)
            throw new IOException("PadX installation receipt changed. Keep a copy and restore the original release.");
        var known = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllBytes(path))!;
        var actual = Inspect(root);
        foreach (var (name, hash) in actual)
            if (!known.TryGetValue(name, out var previous) || previous != hash)
                throw new IOException($"Unexpected or changed item {name}. Move it out of {root} and retry.");
        return actual;
    }

    internal static void Remove(string root, string expected)
    {
        foreach (var (name, hash) in Verify(root, expected).OrderByDescending(item => item.Key.Length))
        {
            var path = Path.Combine(root, name);
            if (hash == "directory") Directory.Delete(path);
            else File.Delete(path);
        }
        File.Delete(Path.Combine(root, Receipt));
        Directory.Delete(root);
    }

    internal static void Swap(string live, string? stage, string previous, Action register, Action? waiting = null)
    {
        bool replacing = Directory.Exists(live);
        // A scanner can hold files in either tree. Retry only the affected
        // rename, never a completed move or the registration callback.
        void MoveFolder(string source, string destination)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                try
                {
                    Directory.Move(source, destination);
                    return;
                }
                catch (Exception error) when (error is UnauthorizedAccessException ||
                    error is IOException && (error.HResult & 0xffff) is 5 or 32 or 33)
                {
                    if (!Directory.Exists(source) || Directory.Exists(destination) || File.Exists(destination))
                        throw;
                    if (timer.Elapsed >= TimeSpan.FromSeconds(30))
                        throw new IOException($"Windows could not move {source}. Close apps using this folder and retry. If access remains blocked, check folder permissions.", error);
                    waiting?.Invoke();
                    waiting = null;
                    Thread.Sleep(200);
                }
            }
        }

        if (replacing) MoveFolder(live, previous);
        bool moved = false;
        try
        {
            if (stage != null)
            {
                MoveFolder(stage, live);
                moved = true;
            }
            register();
        }
        catch
        {
            waiting = null;
            if (moved) MoveFolder(live, stage!);
            if (replacing) MoveFolder(previous, live);
            throw;
        }
    }
}
