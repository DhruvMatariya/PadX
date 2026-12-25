using PadX.App.Services;
using Xunit;

namespace PadX.App.Tests;

public sealed class ReaderDiagnosticBufferTests
{
    [Fact]
    public void RetainsRecentOutputAndErrorsWithoutGrowingIndefinitely()
    {
        var diagnostics = new ReaderDiagnosticBuffer();
        for (var index = 0; index < 150; index++)
            diagnostics.Append("reader", $"event {index:D3}");
        diagnostics.Append("reader error", "Core Audio unavailable");

        var lines = diagnostics.Snapshot().Split(Environment.NewLine);
        Assert.Equal(120, lines.Length);
        Assert.Equal("[reader] event 031", lines[0]);
        Assert.Equal("[reader error] Core Audio unavailable", lines[^1]);
    }
}
