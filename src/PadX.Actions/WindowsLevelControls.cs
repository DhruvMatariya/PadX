using PadX.Core;

namespace PadX.Actions;

public static class WindowsLevelControls
{
    public static LevelActionRegistry CreateRegistry(Action<string>? diagnostic = null) => new([
        new(DefaultSlideConfiguration.Volume, _ => new EndpointVolume(diagnostic), true),
        new(DefaultSlideConfiguration.Brightness, _ => new LaptopBrightness(diagnostic), true)
    ]);

    public static ILevelControl Open(string type, Action<string>? diagnostic = null) =>
        CreateRegistry(diagnostic).Open(new ActionConfig(type));
}
