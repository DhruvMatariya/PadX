namespace PadX.Core;

/// <summary>An action that can be executed in response to a gesture.</summary>
public interface IAction
{
    /// <summary>Runs the action with the gesture's signed adjustment.</summary>
    /// <param name="delta">The signed adjustment supplied by the gesture.</param>
    void Execute(double delta);
}
