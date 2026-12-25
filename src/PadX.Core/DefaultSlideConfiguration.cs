namespace PadX.Core;

public static class DefaultSlideConfiguration
{
    public const string Brightness = "brightness";
    public const string Volume = "volume";

    public static AppConfig Create() => new(1, true,
        [new("left", 0, 0, 0.15, 1), new("right", 0.85, 0, 0.15, 1)],
        [new("Global", null,
        [
            new("left", GestureKind.Slide, [new(Brightness)]),
            new("right", GestureKind.Slide, [new(Volume)])
        ])]);
}
