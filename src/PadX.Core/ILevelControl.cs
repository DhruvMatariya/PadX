namespace PadX.Core;

/// <summary>One open hardware level control, used exclusively by the slide worker.</summary>
public interface ILevelControl : IDisposable
{
    IReadOnlyList<int>? SupportedLevels => null;
    int ReadLevel();
    LevelChange SetLevel(int percent);
}

/// <summary>Hardware readings taken before and after a successful write, in whole percentages.</summary>
public readonly record struct LevelChange(int Before, int After);
