using PadX.Core;

namespace PadX.Actions;

public static class WindowsLevelControls
{
    public static ILevelControl Open(string type, Action<string>? diagnostic = null) => type switch
    {
        DefaultSlideConfiguration.Volume => new EndpointVolume(diagnostic),
        DefaultSlideConfiguration.Brightness => new LaptopBrightness(diagnostic),
        _ => throw new NotSupportedException($"Unsupported slide action '{type}'.")
    };
}
