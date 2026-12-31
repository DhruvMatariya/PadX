using System.Management;
using PadX.Core;

namespace PadX.Actions;

internal sealed class LaptopBrightness : ILevelControl
{
    private const string WmiNamespace = @"\\.\root\wmi";
    private readonly ManagementObject methods;
    private readonly ManagementObject reading;
    private readonly Action<string>? diagnostic;
    private readonly string instance;
    private ManagementBaseObject? input;
    private int confirmed;
    private long confirmedAt;
    private static readonly int[] RetryDelays = [10, 25, 45, 70];

    public IReadOnlyList<int> SupportedLevels { get; }

    // Cache only discovery paths. Never carry a level or a live WMI handle
    // between gestures. Rediscover after a short burst or a display change.
    private sealed record Display(string Name, string Reading, string Methods, long At);

    internal static Func<ActionConfig, ILevelControl> Factory(Action<string>? diagnostic)
    {
        Display? cached = null;
        return _ =>
        {
            var display = Volatile.Read(ref cached);
            if (display != null && Environment.TickCount64 - display.At < 2000)
            {
                try { return new LaptopBrightness(diagnostic, display); }
                catch (Exception error) when (error is ManagementException or InvalidOperationException
                    or System.Runtime.InteropServices.COMException)
                {
                    Volatile.Write(ref cached, null);
                    diagnostic?.Invoke("Brightness display changed. Refreshing WMI devices.");
                }
            }
            var control = new LaptopBrightness(diagnostic);
            try
            {
                Volatile.Write(ref cached, new Display(control.instance, control.reading.Path.RelativePath,
                    control.methods.Path.RelativePath, Environment.TickCount64));
                return control;
            }
            catch
            {
                control.Dispose();
                throw;
            }
        };
    }

    private LaptopBrightness(Action<string>? diagnostic, Display display)
    {
        this.diagnostic = diagnostic;
        instance = display.Name;
        var scope = new ManagementScope(WmiNamespace);
        reading = new ManagementObject(scope, new ManagementPath(display.Reading), null);
        try
        {
            Refresh();
            if (reading["Active"] is not true || !instance.Equals(reading["InstanceName"]) ||
                reading["Level"] is not byte[] { Length: > 0 } levels)
                throw new InvalidOperationException("Display is no longer active.");
            SupportedLevels = levels.Select(level => (int)level).ToArray();
            methods = new ManagementObject(scope, new ManagementPath(display.Methods), null);
        }
        catch
        {
            reading.Dispose();
            throw;
        }
    }

    private LaptopBrightness(Action<string>? diagnostic)
    {
        this.diagnostic = diagnostic;
        var scope = new ManagementScope(WmiNamespace);
        var internalDisplays = InternalDisplayNames(scope);
        using var brightnessQuery = Search(scope, "WmiMonitorBrightness");
        using var brightnessRows = brightnessQuery.Get();
        foreach (ManagementObject row in brightnessRows)
        {
            using (row)
            {
                if (row["InstanceName"] is not string name || !internalDisplays.Contains(name) ||
                    row["CurrentBrightness"] is not byte initial || initial > 100 || row["Level"] is not byte[] levels ||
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
                        confirmed = initial;
                        confirmedAt = Environment.TickCount64;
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

    // The discovery query and each write already supply a verified reading.
    // Reuse it only within this slide's rapid update burst.
    public int ReadLevel() => Environment.TickCount64 - confirmedAt < 100 ? confirmed : Refresh();

    private int Refresh()
    {
        reading.Get();
        if (reading["CurrentBrightness"] is not byte percent || percent > 100)
            throw new InvalidOperationException($"WMI did not report a valid brightness for '{instance}'.");
        confirmedAt = Environment.TickCount64;
        return confirmed = percent;
    }

    public LevelChange SetLevel(int percent)
    {
        var requested = Math.Clamp(percent, 0, 100);
        var before = ReadLevel();
        var status = "already at target";
        if (before != requested)
        {
            input ??= methods.GetMethodParameters("WmiSetBrightness");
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
        var after = Refresh();
        foreach (var delay in RetryDelays)
        {
            if (after == requested) break;
            Thread.Sleep(delay);
            after = Refresh();
        }

        diagnostic?.Invoke($"Brightness [{instance}]: before={before}%, requested={requested}%, after={after}% ({status}).");
        if (after != requested)
            throw new InvalidOperationException($"WMI did not confirm {requested}% brightness on '{instance}'. Last reading was {after}% ({status}).");
        return new LevelChange(before, after);
    }

    public void Dispose()
    {
        try { input?.Dispose(); }
        finally
        {
            try { reading.Dispose(); }
            finally { methods.Dispose(); }
        }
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
