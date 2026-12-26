using PadX.Core.Configuration;

namespace PadX.App.Services;

internal sealed record DiscoveredApplication(string Name, string Executable, string Path, string Source, object? Icon)
{
    public string Label => $"{Name} · {Executable}";
    public string? ApplicationId { get; init; }
    public bool CanMatch => ApplicationId == null ? ConfigurationValidator.IsExecutableName(Executable)
        : ConfigurationValidator.IsPackageApplicationId(ApplicationId);
    public string Identity => ApplicationId ?? (Path.Length > 0 ? Path : Name);
    public string Description => !CanMatch ? "Windows did not provide a usable application identity" :
        ApplicationId != null ? $"Store app · {ApplicationId}" : $"{Executable} · {Source}";
}

internal interface IApplicationDiscovery
{
    Task<IReadOnlyList<DiscoveredApplication>> DiscoverAsync(CancellationToken token);
    DiscoveredApplication? Browse();
}

internal sealed record ApplicationCandidate(string Path, string Source, string? Name = null);

internal static class ApplicationCatalog
{
    public static IReadOnlyList<DiscoveredApplication> Merge(IEnumerable<DiscoveredApplication> desktop,
        IEnumerable<DiscoveredApplication> packaged)
    {
        var packages = packaged.DistinctBy(app => app.Identity, StringComparer.OrdinalIgnoreCase).ToArray();
        var paths = packages.Where(app => app.CanMatch && Path.IsPathFullyQualified(app.Path))
            .Select(app => app.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return packages.Concat(desktop.Where(app => !paths.Contains(app.Path)))
            .OrderBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public static void AddShortcuts(List<ApplicationCandidate> candidates, string directory, string source, CancellationToken token)
    {
        if (directory.Length == 0)
            return;
        try
        {
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true, IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };
            foreach (var file in Directory.EnumerateFiles(directory, "*.lnk", options))
            {
                token.ThrowIfCancellationRequested();
                candidates.Add(new(file, source, Path.GetFileNameWithoutExtension(file)));
            }
        }
        catch (Exception error) when (ApplicationCatalog.IsUnavailable(error)) { }
    }

    public static IReadOnlyList<DiscoveredApplication> Collect(IEnumerable<ApplicationCandidate> candidates,
        Func<ApplicationCandidate, string?> resolve, Func<string, object?> icon, CancellationToken token,
        Func<string, string?>? metadataName = null)
    {
        var apps = new Dictionary<string, DiscoveredApplication>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in candidates)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (resolve(candidate) is not { } path || !Path.IsPathFullyQualified(path))
                    continue;
                path = Path.GetFullPath(path);
                var executable = Path.GetFileName(path);
                if (!ConfigurationValidator.IsExecutableName(executable) || apps.ContainsKey(path))
                    continue;
                var name = candidate.Name;
                if (string.IsNullOrWhiteSpace(name))
                {
                    try { name = metadataName?.Invoke(path); }
                    catch (Exception error) when (IsUnavailable(error)) { }
                    if (string.IsNullOrWhiteSpace(name))
                        name = Path.GetFileNameWithoutExtension(path);
                }
                object? image = null;
                try { image = icon(path); }
                catch (Exception error) when (IsUnavailable(error)) { }
                apps.Add(path, new(name, executable, path, candidate.Source, image));
            }
            catch (Exception error) when (IsUnavailable(error)) { }
        }
        return apps.Values.OrderBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(app => app.Path, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static bool IsUnavailable(Exception error) => error is IOException or UnauthorizedAccessException
        or System.Security.SecurityException or ArgumentException or NotSupportedException
        or System.Runtime.InteropServices.COMException or System.ComponentModel.Win32Exception
        or BadImageFormatException or FormatException;
}
