namespace PadX.Core;

/// <summary>The frontend's entry point for PadX input, gestures, and settings.</summary>
/// <remarks>Events may be raised off the UI thread. UI subscribers must dispatch updates to their UI thread.</remarks>
public interface IPadXEngine
{
    /// <summary>Raised when the engine receives a touchpad frame.</summary>
    event Action<ContactFrame> FrameReceived;

    /// <summary>Raised when the engine recognizes a gesture, including in practice mode.</summary>
    event Action<GestureEvent> GestureFired;

    /// <summary>Gets the current application configuration.</summary>
    AppConfig GetConfig();

    /// <summary>Saves the supplied application configuration.</summary>
    void SaveConfig(AppConfig config);

    /// <summary>Pauses or resumes gesture processing.</summary>
    void SetPaused(bool paused);

    /// <summary>Controls whether recognized gestures are previewed without executing actions.</summary>
    void SetPracticeMode(bool on);
}
