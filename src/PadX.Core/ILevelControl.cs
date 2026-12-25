namespace PadX.Core;

/// <summary>One open hardware level control, used exclusively by the slide worker.</summary>
public interface ILevelControl : IDisposable
{
    IReadOnlyList<int>? SupportedLevels => null;
    int ReadLevel();
    void SetLevel(int percent);
}
