using System.Windows.Threading;

namespace PadX.App.Services;

internal sealed class WpfUiDispatcher(Dispatcher dispatcher) : IUiDispatcher
{
    public void Post(Action action) => dispatcher.InvokeAsync(action, DispatcherPriority.DataBind);

    public Task InvokeAsync(Action action, CancellationToken cancellationToken) =>
        dispatcher.InvokeAsync(action, DispatcherPriority.DataBind, cancellationToken).Task;
}
