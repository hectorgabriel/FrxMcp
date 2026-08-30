namespace FrxMcp.Server.Tests;

/// <summary>
/// A <see cref="FactAttribute"/> that skips itself when the native System.Drawing backend is
/// missing. FastReport.OpenSource renders through System.Drawing, so <c>new Report()</c> throws a
/// <c>TypeInitializationException</c> on any host without libgdiplus — every macOS and most
/// Windows dev machines. Those tests are meaningful only on Linux (the deployment target and the
/// Docker image), and a hard failure there tells the developer nothing about their change.
/// </summary>
public sealed class FastReportRuntimeFactAttribute : FactAttribute
{
    public FastReportRuntimeFactAttribute()
    {
        if (!FastReportRuntimeProbe.IsAvailable)
        {
            Skip = FastReportRuntimeProbe.SkipReason;
        }
    }
}

internal static class FastReportRuntimeProbe
{
    public const string SkipReason =
        "Requires the native System.Drawing/libgdiplus rendering backend. Run these tests on Linux "
        + "or in the project's Docker image.";

    private static readonly Lazy<bool> Probe = new(TryCreateBitmap, LazyThreadSafetyMode.ExecutionAndPublication);

    public static bool IsAvailable => Probe.Value;

    private static bool TryCreateBitmap()
    {
        try
        {
            // Mirrors what FastReport's static Config initialiser does first.
            using var bitmap = new System.Drawing.Bitmap(1, 1);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
