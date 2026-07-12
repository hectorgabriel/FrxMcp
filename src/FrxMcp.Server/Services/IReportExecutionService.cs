using FrxMcp.Server.Contracts;

namespace FrxMcp.Server.Services;

public interface IReportExecutionService
{
    Task<ValidateTemplateResult> ValidateAsync(ValidateTemplateRequest request);

    Task<RenderPreviewResult> RenderPreviewAsync(RenderPreviewRequest request);

    Task<ExportReportResult> ExportReportAsync(ExportReportRequest request);
}
