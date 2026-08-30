using FastReport.Utils;
using FrxMcp.Server.Options;

namespace FrxMcp.Server.Services;

/// <summary>
/// Applies process-wide FastReport engine settings. FastReport keeps these in a static
/// <see cref="Config"/> singleton that must be set <em>before</em> the first FastReport object is
/// constructed, so this runs during startup rather than from the execution service.
/// </summary>
public static class FastReportRuntimeConfigurator
{
    private static readonly object SyncRoot = new();
    private static bool _configured;

    /// <summary>
    /// Turns on report script validation. A <c>.frx</c> template can carry a
    /// <c>&lt;ScriptText&gt;</c> block of C# that FastReport compiles and executes during
    /// <c>Prepare()</c>; without this, any client that can reach the MCP endpoint can run
    /// arbitrary code in the server process. <c>EnableScriptSecurity</c> only takes effect in
    /// web mode, so <see cref="Config.WebMode"/> is set alongside it, and
    /// <c>AddStubClasses</c> replaces the most dangerous BCL surface (System.IO,
    /// System.Reflection, …) with stubs that fail at compile time.
    /// </summary>
    public static void Configure(FastReportOptions options)
    {
        lock (SyncRoot)
        {
            if (_configured)
            {
                return;
            }

            // Disables functionality that assumes a desktop host (designer dialogs, writing a
            // FastReport.config into the user profile). Required for EnableScriptSecurity.
            Config.WebMode = true;

            if (options.EnableScriptSecurity)
            {
                Config.EnableScriptSecurity = true;
                Config.ScriptSecurityProps.AddStubClasses = true;
            }

            _configured = true;
        }
    }
}
