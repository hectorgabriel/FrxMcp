using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using FrxMcp.Server.Options;
using FrxMcp.Server.Services;
using FrxMcp.Server.Tools;

var builder = WebApplication.CreateBuilder(args);

builder.Logging.ClearProviders();
builder.Logging.AddConsole(options =>
{
	options.LogToStandardErrorThreshold = LogLevel.Trace;
});

builder.Services.Configure<KnowledgeBaseOptions>(builder.Configuration.GetSection(KnowledgeBaseOptions.SectionName));
builder.Services.Configure<FastReportOptions>(builder.Configuration.GetSection(FastReportOptions.SectionName));
builder.Services.Configure<SecurityOptions>(builder.Configuration.GetSection(SecurityOptions.SectionName));

// The API key may come from Security:ApiKey (config/appsettings) or the MCP_API_KEY
// environment variable, whichever is set. The env var wins so deployments can inject a
// secret without editing configuration files.
var securityOptions = builder.Configuration.GetSection(SecurityOptions.SectionName).Get<SecurityOptions>()
    ?? new SecurityOptions();
var configuredApiKey = securityOptions.ApiKey;
var apiKey = Environment.GetEnvironmentVariable("MCP_API_KEY") is { Length: > 0 } envKey
    ? envKey
    : configuredApiKey;

var fastReportOptions = builder.Configuration.GetSection(FastReportOptions.SectionName).Get<FastReportOptions>()
    ?? new FastReportOptions();

builder.Services.AddSingleton<IWorkspacePathResolver, WorkspacePathResolver>();
builder.Services.AddSingleton<IFrxTemplateInspector, FrxTemplateInspector>();

if (fastReportOptions.UseRuntime)
{
    // Must happen before the first FastReport object is constructed anywhere in the process.
    FastReportRuntimeConfigurator.Configure(fastReportOptions);
    builder.Services.AddSingleton<IReportExecutionService, FastReportExecutionService>();
}
else
{
    // No native FastReport runtime: validation and inspection still work; rendering
    // reports as unavailable. Selected via "FastReport:UseRuntime": false.
    builder.Services.AddSingleton<IReportExecutionService, PlaceholderReportExecutionService>();
}

builder.Services.AddSingleton<IKnowledgeBaseService, SqliteKnowledgeBaseService>();
builder.Services.AddHostedService<KnowledgeBaseWarmupHostedService>();

builder.Services
    .AddHealthChecks()
    .AddCheck<KnowledgeBaseHealthCheck>("knowledge-base", tags: ["ready"]);

builder.Services.AddMcpServer(options =>
	{
		options.ServerInfo = new Implementation
		{
			Name = "frx-mcp",
			Version = typeof(Program).Assembly.GetName().Version?.ToString() ?? "0.1.0"
		};
		options.ServerInstructions = "Inspect, validate, render, and export FastReport OpenSource templates. Searchable FastReport documentation is indexed into a local SQLite knowledge base from the workspace docs folder. PDF rendering uses the FastReport.OpenSource.Export.PdfSimple plugin (public NuGet, no license required). Other formats remain unsupported until added explicitly.";
	})
	.WithHttpTransport(options =>
	{
		options.Stateless = true;
	})
	.WithTools<ReportTools>()
	.WithTools<KnowledgeBaseTools>();

var app = builder.Build();

var startupLogger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Startup");
var hasApiKey = !string.IsNullOrWhiteSpace(apiKey);

if (hasApiKey)
{
    var expectedKeyBytes = Encoding.UTF8.GetBytes(apiKey!);

    // Gate the MCP endpoint on a bearer token. Health endpoints stay open so container
    // probes keep working. The comparison is constant-time to avoid leaking the key
    // through response timing.
    app.Use(async (context, next) =>
    {
        if (!context.Request.Path.StartsWithSegments("/mcp"))
        {
            await next();
            return;
        }

        var header = context.Request.Headers.Authorization.ToString();
        const string scheme = "Bearer ";
        var presented = header.StartsWith(scheme, StringComparison.Ordinal)
            ? header[scheme.Length..].Trim()
            : string.Empty;

        var presentedBytes = Encoding.UTF8.GetBytes(presented);
        if (presented.Length == 0 || !CryptographicOperations.FixedTimeEquals(presentedBytes, expectedKeyBytes))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            context.Response.Headers.WWWAuthenticate = "Bearer";
            await context.Response.WriteAsync("Unauthorized: a valid 'Authorization: Bearer <key>' header is required.");
            return;
        }

        await next();
    });

    startupLogger.LogInformation("MCP endpoint authentication is enabled; requests to /mcp require a bearer token.");
}
else
{
    startupLogger.LogWarning(
        "MCP endpoint is UNAUTHENTICATED. Any client that can reach this port can execute report templates, "
        + "which may contain embedded C# script. Set Security:ApiKey (or the MCP_API_KEY environment variable) "
        + "to require a bearer token, and keep the port bound to a trusted network (see docker-compose.yml).");
}

// DNS-rebinding guard, ahead of the endpoint but after authentication so a rejected origin cannot
// be used to probe whether a key is valid.
var originValidator = new OriginValidator(securityOptions.AllowedOrigins);

app.Use(async (context, next) =>
{
    if (!context.Request.Path.StartsWithSegments("/mcp"))
    {
        await next();
        return;
    }

    var origin = context.Request.Headers.Origin.ToString();
    if (!originValidator.IsAllowed(origin))
    {
        startupLogger.LogWarning("Rejected an /mcp request from disallowed origin '{Origin}'.", origin);
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsync("Forbidden: this origin is not allowed to call the MCP endpoint.");
        return;
    }

    await next();
});

app.MapMcp("/mcp");

// Liveness: the process is up and the pipeline responds (no dependency checks).
app.MapHealthChecks("/health/live", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
    Predicate = _ => false
});

// Readiness: dependencies (the knowledge base) are queryable.
app.MapHealthChecks("/health/ready", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("ready")
});

await app.RunAsync();
