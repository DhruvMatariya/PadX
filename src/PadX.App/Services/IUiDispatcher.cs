namespace PadX.App.Services;

internal interface IUiDispatcher
{
    void Post(Action action);
    Task InvokeAsync(Action action, CancellationToken cancellationToken);
}
