namespace FrxMcp.Server.Options;

public sealed class FastReportOptions
{
    public const string SectionName = "FastReport";

    /// <summary>
    /// When false, the server uses <c>PlaceholderReportExecutionService</c> instead of the real
    /// FastReport runtime. Useful for environments where the native FastReport dependencies
    /// are unavailable (validation and inspection still work; rendering reports as unavailable).
    /// </summary>
    /// <remarks>
    /// FastReport.OpenSource is freely available on NuGet.org — no license key or private
    /// feed is required. The <c>UseRuntime</c> flag exists to support environments where
    /// the rendering engine (SkiaSharp / System.Drawing) is unavailable, such as
    /// trimmed or minimal containers.
    /// </remarks>
    public bool UseRuntime { get; set; } = true;
}
