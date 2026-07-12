using FrxMcp.Server.Contracts;

namespace FrxMcp.Server.Services;

public interface IFrxTemplateInspector
{
    Task<InspectTemplateResult> InspectAsync(string? templatePath, string? templateXml = null);
}
