using System.Management;
using PadX.Core;

namespace PadX.Actions;

internal sealed class LaptopBrightness : ILevelControl
{
    private readonly ManagementObject methods;
    private readonly ManagementObject reading;
    private readonly Action<string>? diagnostic;
    private readonly string instance;

    public IReadOnlyList<int> SupportedLevels { get; }

    public LaptopBrightness(Action<string>? diagnostic)
    {
        this.diagnostic = diagnostic;
        var scope = new ManagementScope(@"\\.\root\wmi");
        var internalDisplays = InternalDisplayNames(scope);
        using var brightnessQuery = Search(scope, "WmiMonitorBrightness");
        using var brightnessRows = brightnessQuery.Get();
        foreach (ManagementObject row in brightnessRows)
        {
            using (row)
            {
                if (row["InstanceName"] is not string name || !internalDisplays.Contains(name) ||
                    row["CurrentBrightness"] is not byte || row["Level"] is not byte[] levels ||
                    levels.Length == 0)
                    continue;

                var target = OpenMethods(scope, name);
                if (target is not null)
                {
                    try
                    {
                        reading = new ManagementObject(scope, new ManagementPath(row.Path.RelativePath), null);
                        SupportedLevels = levels.Select(level => (int)level).ToArray();
                        methods = target;
                        instance = name;
                        return;
                    }
                    catch
                    {
                        target.Dispose();
                        throw;
                    }
                }
            }
        }
        throw new NotSupportedException("No active built-in display exposes a readable and writable WMI brightness control.");
    }

    public int ReadLevel()
    {
        reading.Get();
        return reading["CurrentBrightness"] is byte percent && percent <= 100
            ? percent : throw new InvalidOperationException($"WMI did not report a valid brightness for '{instance}'.");
    }

    public LevelChange SetLevel(int percent)
    {
        var requested = Math.Clamp(percent, 0, 100);
        var before = ReadLevel();
        var status = "already at target";
        if (before != requested)
        {
            using var input = methods.GetMethodParameters("WmiSetBrightness");
            input["Timeout"] = 0u;
            input["Brightness"] = (byte)requested;
            using var output = methods.InvokeMethod("WmiSetBrightness", input, null);
            var result = output?.Properties.Cast<PropertyData>()
                .FirstOrDefault(property => string.Equals(property.Name, "ReturnValue", StringComparison.OrdinalIgnoreCase))
                ?.Value;

            status = result is null ? "ReturnValue omitted" : $"ReturnValue={result}";
            if (result is not null && result is not (0u or 0))
                throw new InvalidOperationException($"WmiSetBrightness on '{instance}': {status}.");
        }

        // Query the same monitor again. Some providers update CurrentBrightness after the method returns.
        var after = ReadLevel();
        for (var attempt = 0; after != requested && attempt < 3; attempt++)
        {
            Thread.Sleep(50);
            after = ReadLevel();
        }

        diagnostic?.Invoke($"Brightness [{instance}]: before={before}%, requested={requested}%, after={after}% ({status}).");
        if (after != requested)
            throw new InvalidOperationException($"WMI did not confirm {requested}% brightness on '{instance}'. Last reading was {after}% ({status}).");
        return new LevelChange(before, after);
    }

    public void Dispose()
    {
        try { reading.Dispose(); }
        finally { methods.Dispose(); }
    }

    private static HashSet<string> InternalDisplayNames(ManagementScope scope)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var query = Search(scope, "WmiMonitorConnectionParams");
        using var rows = query.Get();
        foreach (ManagementObject row in rows)
        {
            using (row)
            {
                // LVDS/MIPI DSI, embedded DisplayPort, embedded UDI, or an explicitly internal connector.
                if (row["VideoOutputTechnology"] is uint technology &&
                    technology is 6 or 11 or 13 or 0x80000000 && row["InstanceName"] is string name)
                    names.Add(name);
            }
        }
        return names;
    }

    private static ManagementObject? OpenMethods(ManagementScope scope, string instance)
    {
        using var query = Search(scope, "WmiMonitorBrightnessMethods");
        using var rows = query.Get();
        foreach (ManagementObject row in rows)
        {
            using (row)
            {
                if (string.Equals(instance, row["InstanceName"] as string, StringComparison.OrdinalIgnoreCase))
                    return new ManagementObject(scope, new ManagementPath(row.Path.RelativePath), null);
            }
        }
        return null;
    }

    private static ManagementObjectSearcher Search(ManagementScope scope, string className) =>
        new(scope, new ObjectQuery($"SELECT * FROM {className} WHERE Active = TRUE"),
            new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(3) });
}
