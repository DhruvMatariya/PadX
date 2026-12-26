namespace PadX.Core;

public sealed record KeyboardShortcut(string Key, string Modifiers = "")
{
    public static IReadOnlyDictionary<string, int> Keys { get; } = BuildKeys();
    private static readonly Dictionary<string, int> ModifierKeys = new()
    {
        ["Ctrl"] = 17, ["Shift"] = 16, ["Alt"] = 18, ["Win"] = 91
    };

    private static Dictionary<string, int> BuildKeys()
    {
        var keys = new Dictionary<string, int>
        {
            ["Backspace"] = 8, ["Tab"] = 9, ["Enter"] = 13, ["Escape"] = 27, ["Space"] = 32,
            ["PageUp"] = 33, ["PageDown"] = 34, ["End"] = 35, ["Home"] = 36, ["Left"] = 37,
            ["Up"] = 38, ["Right"] = 39, ["Down"] = 40, ["Insert"] = 45, ["Delete"] = 46,
            ["Plus"] = 187, ["Minus"] = 189, ["Comma"] = 188, ["Period"] = 190
        };
        foreach (var key in "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789")
            keys.Add(key.ToString(), key);
        for (var i = 1; i <= 24; i++)
            keys.Add($"F{i}", 111 + i);
        return keys;
    }

    public bool Valid()
    {
        if (Key == null || Modifiers == null || !Keys.ContainsKey(Key))
            return false;
        var parts = Modifiers.Length == 0 ? [] : Modifiers.Split('+');
        return parts.All(ModifierKeys.ContainsKey) && parts.Distinct().Count() == parts.Length &&
            !(Key == "Delete" && parts.Contains("Ctrl") && parts.Contains("Alt")) &&
            !(Key == "L" && parts.Contains("Win"));
    }

    public override string ToString() => Modifiers.Length == 0 ? Key : $"{Modifiers}+{Key}";

    public void Dispatch(Func<int, bool> held, Func<int, bool, bool> send)
    {
        if (!Valid())
            throw new ArgumentException("Invalid shortcut.");
        var modifiers = Modifiers.Split('+', StringSplitOptions.RemoveEmptyEntries).Select(m => ModifierKeys[m]).ToArray();
        if (ModifierKeys.Values.Any(held) || held(92) || held(Keys[Key]))
            throw new InvalidOperationException("Release held keys before using a shortcut.");
        var pressed = new Stack<int>();
        try
        {
            foreach (var code in modifiers.Append(Keys[Key]))
            {
                if (!send(code, true))
                    throw new InvalidOperationException("Windows rejected the shortcut.");
                pressed.Push(code);
            }
        }
        finally
        {
            var failed = false;
            while (pressed.TryPop(out var code))
            {
                try { failed |= !send(code, false) && !send(code, false); }
                catch { failed = true; }
            }
            if (failed)
                throw new InvalidOperationException("Windows could not release every shortcut key.");
        }
    }
}

/// <summary>Platform operations invoked only by the existing action worker.</summary>
public interface IGestureActions
{
    void Send(KeyboardShortcut shortcut);
    Task<IClipboardGesture> OpenClipboardAsync(CancellationToken cancellation);
}

public interface IClipboardGesture : IAsyncDisposable
{
    Task MoveAsync(double offset, CancellationToken cancellation);
    Task CommitAsync(double offset, CancellationToken cancellation);
}
