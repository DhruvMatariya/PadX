using PadX.Core.Configuration;

namespace PadX.Core;

public sealed record LevelActionRegistration(
    string Id, Func<ActionConfig, ILevelControl> Open, bool LockCursorByDefault = false,
    Func<ActionConfig, string?>? ValidateParameters = null);

/// <summary>Resolves explicitly registered level controls by stable, case-sensitive action ID.</summary>
public sealed class LevelActionRegistry
{
    private readonly Dictionary<string, LevelActionRegistration> registrations = new(StringComparer.Ordinal);

    public LevelActionRegistry(IEnumerable<LevelActionRegistration> actions)
    {
        ArgumentNullException.ThrowIfNull(actions);
        foreach (var action in actions)
        {
            if (string.IsNullOrWhiteSpace(action.Id) || action.Id != action.Id.Trim() || action.Open is null)
                throw new ArgumentException("An action needs a stable ID and a factory.", nameof(actions));
            if (!registrations.TryAdd(action.Id, action))
                throw new ArgumentException($"Action '{action.Id}' is already registered.", nameof(actions));
        }
    }

    public LevelActionRegistration Resolve(string id) =>
        !string.IsNullOrWhiteSpace(id) && registrations.TryGetValue(id, out var registration)
            ? registration : throw new NotSupportedException($"Unknown PadX level action '{id}'.");

    public IReadOnlyList<LevelActionRegistration> Registrations => registrations.Values.ToArray();

    public LevelActionRegistration Resolve(ActionConfig action)
    {
        var registration = Resolve(action.Type);
        var errors = new List<ConfigurationError>();
        ConfigurationValidator.ValidateLevelParameters(action, "action", errors);
        if (errors.Count != 0)
            throw new ArgumentException(string.Join(" ", errors.Select(error => $"{error.Path}: {error.Message}")), nameof(action));
        if (registration.ValidateParameters?.Invoke(action) is { } error)
            throw new ArgumentException($"Action '{action.Type}': {error}", nameof(action));
        return registration;
    }

    internal bool LocksByDefault(string? id) =>
        id is not null && registrations.TryGetValue(id, out var registration) && registration.LockCursorByDefault;

    public ILevelControl Open(ActionConfig action) => Resolve(action).Open(action);

    internal static LevelActionRegistry ForDefaultActions(Func<string, ILevelControl> open)
    {
        ArgumentNullException.ThrowIfNull(open);
        return new([
            new(DefaultSlideConfiguration.Brightness, _ => open(DefaultSlideConfiguration.Brightness), true),
            new(DefaultSlideConfiguration.Volume, _ => open(DefaultSlideConfiguration.Volume), true)
        ]);
    }
}
