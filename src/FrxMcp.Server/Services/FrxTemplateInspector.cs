using System.Xml.Linq;
using Microsoft.Extensions.Logging;
using FrxMcp.Server.Contracts;

namespace FrxMcp.Server.Services;

public sealed class FrxTemplateInspector : IFrxTemplateInspector
{
    private readonly ILogger<FrxTemplateInspector> _logger;
    private readonly IWorkspacePathResolver _workspacePathResolver;

    public FrxTemplateInspector(IWorkspacePathResolver workspacePathResolver, ILogger<FrxTemplateInspector> logger)
    {
        _workspacePathResolver = workspacePathResolver;
        _logger = logger;
    }

    internal const string InlineTemplateLabel = "(inline templateXml)";

    /// <summary>
    /// The FastReport designer saves .frx files with a UTF-8 BOM; when a client pastes
    /// the file contents into 'templateXml' the BOM survives as U+FEFF and breaks
    /// XDocument.Parse ("Data at the root level is invalid"). Strip it up front.
    /// </summary>
    internal static string NormalizeInlineXml(string templateXml)
    {
        return templateXml.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
    }

    public Task<InspectTemplateResult> InspectAsync(string? templatePath, string? templateXml = null)
    {
        var hasInlineXml = !string.IsNullOrWhiteSpace(templateXml);

        if (hasInlineXml == !string.IsNullOrWhiteSpace(templatePath))
        {
            return Task.FromResult(Failure(templatePath ?? InlineTemplateLabel, "Provide exactly one of 'templatePath' or 'templateXml'."));
        }

        try
        {
            string resolvedTemplatePath;
            XDocument document;

            if (hasInlineXml)
            {
                resolvedTemplatePath = InlineTemplateLabel;
                document = XDocument.Parse(NormalizeInlineXml(templateXml!), LoadOptions.None);
            }
            else
            {
                resolvedTemplatePath = _workspacePathResolver.ResolveInputFilePath(templatePath!, ".frx");
                document = XDocument.Load(resolvedTemplatePath, LoadOptions.None);
            }

            var root = document.Root;

            if (root is null)
            {
                return Task.FromResult(Failure(resolvedTemplatePath, "The template is empty or has no XML root element."));
            }

            var pageElements = root.Descendants().Where(IsPageElement).ToArray();
            var bandElements = root.Descendants().Where(IsBandElement).ToArray();
            var dataSourceElements = root.Descendants().Where(IsDataSourceElement).ToArray();
            var objectElements = root.Descendants()
                .Where(element =>
                    !IsReportElement(element) &&
                    !IsPageElement(element) &&
                    !IsBandElement(element) &&
                    !IsDataSourceElement(element))
                .Where(element => !string.IsNullOrWhiteSpace(GetName(element)))
                .ToArray();

            var pages = pageElements
                .Select(GetDisplayName)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            var bands = bandElements
                .Select(GetDisplayName)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            var dataSources = dataSourceElements
                .Select(GetDataSourceName)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            var objects = objectElements
                .Select(GetDisplayName)
                .Distinct(StringComparer.Ordinal)
                .ToArray();

            var reportName = root.Attribute("ReportInfo.Name")?.Value;
            if (string.IsNullOrWhiteSpace(reportName))
            {
                reportName = GetName(root);
            }

            return Task.FromResult(new InspectTemplateResult(
                Success: true,
                TemplatePath: resolvedTemplatePath,
                ReportName: string.IsNullOrWhiteSpace(reportName) ? null : reportName,
                PageCount: pageElements.Length,
                Pages: pages,
                Bands: bands,
                Objects: objects,
                DataSources: dataSources,
                Errors: [],
                Warnings: []));
        }
        catch (Exception exception)
        {
            var displayPath = hasInlineXml ? InlineTemplateLabel : templatePath!;
            _logger.LogWarning(exception, "Failed to inspect FastReport template '{TemplatePath}'.", displayPath);
            return Task.FromResult(Failure(displayPath, exception.Message));
        }
    }

    private static InspectTemplateResult Failure(string templatePath, string error)
    {
        return new InspectTemplateResult(
            Success: false,
            TemplatePath: templatePath,
            ReportName: null,
            PageCount: 0,
            Pages: [],
            Bands: [],
            Objects: [],
            DataSources: [],
            Errors: [error],
            Warnings: []);
    }

    private static string GetDisplayName(XElement element)
    {
        return GetName(element) ?? element.Name.LocalName;
    }

    private static string GetDataSourceName(XElement element)
    {
        return element.Attribute("Alias")?.Value?.Trim() ?? GetDisplayName(element);
    }

    private static string? GetName(XElement element)
    {
        return element.Attribute("Name")?.Value?.Trim();
    }

    private static bool IsReportElement(XElement element)
    {
        return string.Equals(element.Name.LocalName, "Report", StringComparison.Ordinal);
    }

    private static bool IsPageElement(XElement element)
    {
        return element.Name.LocalName.EndsWith("Page", StringComparison.Ordinal);
    }

    private static bool IsBandElement(XElement element)
    {
        return element.Name.LocalName.EndsWith("Band", StringComparison.Ordinal);
    }

    private static bool IsDataSourceElement(XElement element)
    {
        return element.Name.LocalName.Contains("DataSource", StringComparison.Ordinal) ||
               element.Name.LocalName.Contains("DataConnection", StringComparison.Ordinal) ||
               element.Name.LocalName.Contains("Relation", StringComparison.Ordinal);
    }
}