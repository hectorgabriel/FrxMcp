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

    /// <summary>
    /// When true (the default), FastReport validates embedded report script before compiling it
    /// and stubs out the most dangerous BCL types. Templates can carry a <c>&lt;ScriptText&gt;</c>
    /// block of C# that runs during <c>Prepare()</c>, so leaving this on keeps a caller that can
    /// reach the MCP endpoint from executing arbitrary code in the server process.
    /// Only turn it off when every template rendered by this server is trusted <em>and</em> a
    /// template legitimately needs API surface that the stub classes block.
    /// </summary>
    public bool EnableScriptSecurity { get; set; } = true;

    /// <summary>
    /// Wall-clock budget for a single render before it is cancelled. Preparing a report runs
    /// template-controlled logic (expressions, embedded script, unbounded data bands), so without a
    /// ceiling one request can occupy a thread indefinitely.
    /// </summary>
    public int RenderTimeoutSeconds { get; set; } = 120;

    /// <summary>
    /// Maximum number of reports prepared at the same time. Rendering is synchronous, CPU bound and
    /// memory hungry (each page is rasterised), so unbounded concurrency lets a handful of requests
    /// exhaust the thread pool. Values below 1 are treated as 1.
    /// </summary>
    public int MaxConcurrentRenders { get; set; } = Math.Max(1, Environment.ProcessorCount / 2);

    /// <summary>
    /// Largest PDF returned inline as base64 when no <c>outputPath</c> is supplied. A rasterised
    /// report grows quickly with page count and DPI, and the whole payload is buffered in memory and
    /// then expanded by a third in base64. Beyond this the caller is told to write to a file instead.
    /// </summary>
    public long MaxInlineResponseBytes { get; set; } = 16 * 1024 * 1024;
}
