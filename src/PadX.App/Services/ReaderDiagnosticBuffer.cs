namespace PadX.App.Services;

/// <summary>Recent output from the desktop-owned Reader. Lives in memory for this application session.</summary>
internal sealed class ReaderDiagnosticBuffer
{
    private const int Capacity = 120;
    private readonly Queue<string> lines = new();
    private readonly object gate = new();

    public void Append(string source, string line)
    {
        lock (gate)
        {
            if (lines.Count == Capacity)
                lines.Dequeue();
            lines.Enqueue($"[{source}] {line}");
        }
    }

    public string Snapshot()
    {
        lock (gate)
            return string.Join(Environment.NewLine, lines);
    }
}
