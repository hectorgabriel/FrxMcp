using System.Runtime.CompilerServices;
using FrxMcp.Server.Options;
using FrxMcp.Server.Services;

namespace FrxMcp.Server.Tests;

internal static class FastReportEngineInitializer
{
    /// <summary>
    /// Applies the same engine configuration the server applies at startup, before any test
    /// constructs a report. FastReport's settings are process-wide statics that must be set up
    /// front, so doing it here means the render tests exercise the shipping configuration
    /// (script security on) rather than a laxer one that would hide a regression.
    /// </summary>
    [ModuleInitializer]
    internal static void Initialize()
    {
        if (!FastReportRuntimeProbe.IsAvailable)
        {
            // Without the native backend every FastReport test is skipped anyway, and touching the
            // engine here would turn those skips into a hard assembly-load failure.
            return;
        }

        FastReportRuntimeConfigurator.Configure(new FastReportOptions());
    }
}
