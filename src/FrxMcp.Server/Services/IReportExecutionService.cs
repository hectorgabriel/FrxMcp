using FrxMcp.Server.Contracts;

namespace FrxMcp.Server.Services;

public interface IReportExecutionService
{
    Task<ValidateTemplateResult> ValidateAsync(ValidateTemplateRequest request, CancellationToken cancellationToken = default);

    Task<RenderPreviewResult> RenderPreviewAsync(RenderPreviewRequest request, CancellationToken cancellationToken = default);

    Task<ExportReportResult> ExportReportAsync(ExportReportRequest request, CancellationToken cancellationToken = default);
}
