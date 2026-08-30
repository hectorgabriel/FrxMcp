using System.Xml.Linq;
using FastReport;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging;
using FrxMcp.Server.Contracts;
using FrxMcp.Server.Services;

namespace FrxMcp.Server.Tests;

public class FastReportExecutionServiceTests
{
    [FastReportRuntimeFact]
    public async Task ExportReportAsync_ProducesPdfFromJsonPayload()
    {
        var workspaceRoot = Directory.CreateTempSubdirectory("frx-mcp-export-tests-").FullName;
      var templatePath = CreateSimpleExportTemplate(workspaceRoot);
      var outputPath = Path.Combine("exports", "invoice.pdf");

        var resolver = new WorkspacePathResolver(new TestHostEnvironment { ContentRootPath = workspaceRoot });
        var inspector = new FrxTemplateInspector(resolver, NullLogger<FrxTemplateInspector>.Instance);
        var service = new FastReportExecutionService(resolver, inspector, NullLogger<FastReportExecutionService>.Instance);

        var result = await service.ExportReportAsync(new ExportReportRequest(
            TemplatePath: Path.GetRelativePath(workspaceRoot, templatePath),
            OutputPath: outputPath,
            Format: "pdf",
            DataJson: """
{
  "Orders": [
    {
      "Item": "Hospedaje",
      "Quantity": 2,
      "Price": 1250.50
    },
    {
      "Item": "Taxi",
      "Quantity": 1,
      "Price": 350.00
    }
  ]
}
""",
            ParametersJson: """
{
  "Title": "Travel Expenses"
}
"""));

        var absoluteOutputPath = Path.Combine(workspaceRoot, "exports", "invoice.pdf");

        Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));
        Assert.True(result.ProducedArtifact);
        Assert.True(result.RuntimeAvailable);
        Assert.Empty(result.Errors);
        Assert.True(File.Exists(absoluteOutputPath));
        Assert.NotEqual(0, new FileInfo(absoluteOutputPath).Length);
    }

    [FastReportRuntimeFact]
    public async Task ExportReportAsync_WithInlineTemplateXmlAndNoOutputPath_ReturnsBase64Pdf()
    {
        var workspaceRoot = Directory.CreateTempSubdirectory("frx-mcp-inline-tests-").FullName;
        var templatePath = CreateSimpleExportTemplate(workspaceRoot);
        var templateXml = File.ReadAllText(templatePath);

        var resolver = new WorkspacePathResolver(new TestHostEnvironment { ContentRootPath = workspaceRoot });
        var inspector = new FrxTemplateInspector(resolver, NullLogger<FrxTemplateInspector>.Instance);
        var service = new FastReportExecutionService(resolver, inspector, NullLogger<FastReportExecutionService>.Instance);

        var result = await service.ExportReportAsync(new ExportReportRequest(
            TemplatePath: null,
            OutputPath: null,
            Format: "pdf",
            DataJson: """{ "Orders": [ { "Item": "Hospedaje", "Quantity": 2, "Price": 1250.50 } ] }""",
            ParametersJson: """{ "Title": "Inline Render" }""",
            TemplateXml: templateXml));

        Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));
        Assert.True(result.ProducedArtifact);
        Assert.Null(result.OutputPath);
        Assert.NotNull(result.ContentBase64);

        var pdfBytes = Convert.FromBase64String(result.ContentBase64!);
        Assert.NotEmpty(pdfBytes);
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(pdfBytes, 0, 4));
    }

    [FastReportRuntimeFact]
    public async Task ExportReportAsync_WithBomPrefixedInlineTemplateXml_Succeeds()
    {
        var workspaceRoot = Directory.CreateTempSubdirectory("frx-mcp-bom-tests-").FullName;
        var templateXml = "\uFEFF" + File.ReadAllText(CreateSimpleExportTemplate(workspaceRoot));

        var resolver = new WorkspacePathResolver(new TestHostEnvironment { ContentRootPath = workspaceRoot });
        var inspector = new FrxTemplateInspector(resolver, NullLogger<FrxTemplateInspector>.Instance);
        var service = new FastReportExecutionService(resolver, inspector, NullLogger<FastReportExecutionService>.Instance);

        var result = await service.ExportReportAsync(new ExportReportRequest(
            TemplatePath: null,
            OutputPath: null,
            Format: "pdf",
            DataJson: null,
            ParametersJson: """{ "Title": "BOM Render" }""",
            TemplateXml: templateXml));

        Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));
        Assert.NotNull(result.ContentBase64);
    }

    [Fact]
    public async Task ExportReportAsync_WithBothTemplateSources_Fails()
    {
        var workspaceRoot = Directory.CreateTempSubdirectory("frx-mcp-inline-tests-").FullName;
        var templatePath = CreateSimpleExportTemplate(workspaceRoot);

        var resolver = new WorkspacePathResolver(new TestHostEnvironment { ContentRootPath = workspaceRoot });
        var inspector = new FrxTemplateInspector(resolver, NullLogger<FrxTemplateInspector>.Instance);
        var service = new FastReportExecutionService(resolver, inspector, NullLogger<FastReportExecutionService>.Instance);

        var result = await service.ExportReportAsync(new ExportReportRequest(
            TemplatePath: Path.GetRelativePath(workspaceRoot, templatePath),
            OutputPath: null,
            Format: "pdf",
            DataJson: null,
            ParametersJson: null,
            TemplateXml: File.ReadAllText(templatePath)));

        Assert.False(result.Success);
        Assert.Contains(result.Errors, error => error.Contains("exactly one", StringComparison.OrdinalIgnoreCase));
    }

    [FastReportRuntimeFact]
    public async Task ValidateAsync_WithInlineTemplateXml_Succeeds()
    {
        var workspaceRoot = Directory.CreateTempSubdirectory("frx-mcp-inline-validate-tests-").FullName;
        var templateXml = File.ReadAllText(CreateSimpleExportTemplate(workspaceRoot));

        var resolver = new WorkspacePathResolver(new TestHostEnvironment { ContentRootPath = workspaceRoot });
        var inspector = new FrxTemplateInspector(resolver, NullLogger<FrxTemplateInspector>.Instance);
        var service = new FastReportExecutionService(resolver, inspector, NullLogger<FastReportExecutionService>.Instance);

        var result = await service.ValidateAsync(new ValidateTemplateRequest(
            TemplatePath: null,
            DataJson: """{ "Orders": [ { "Item": "Taxi", "Quantity": 1, "Price": 350.0 } ] }""",
            ParametersJson: """{ "Title": "Inline Validate" }""",
            TemplateXml: templateXml));

        Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));
        Assert.True(result.Valid);
        Assert.Empty(result.Errors);
    }

    [FastReportRuntimeFact]
    public async Task ValidateAsync_AllowsSingletonObjectPayloadForBusinessObjectDataSource()
    {
        var workspaceRoot = Directory.CreateTempSubdirectory("frx-mcp-validate-tests-").FullName;
      var templatePath = CreateSolicitudTemplateCopy(workspaceRoot);

        var resolver = new WorkspacePathResolver(new TestHostEnvironment { ContentRootPath = workspaceRoot });
        var inspector = new FrxTemplateInspector(resolver, NullLogger<FrxTemplateInspector>.Instance);
        var service = new FastReportExecutionService(resolver, inspector, NullLogger<FastReportExecutionService>.Instance);

        var result = await service.ValidateAsync(new ValidateTemplateRequest(
            TemplatePath: Path.GetRelativePath(workspaceRoot, templatePath),
            DataJson: """
{
  "DatosGenerales": {
    "NombreResponsable": "Ana Perez",
    "NumViajeros": "2"
  }
}
""",
            ParametersJson: """
{
  "Folio": 1001,
  "EstatusDocumento": "AUTORIZADO"
}
"""));

        Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));
        Assert.True(result.Valid, string.Join(Environment.NewLine, result.Errors));
        Assert.True(result.RuntimeAvailable);
        Assert.Equal("runtime-bindable", result.ValidationMode);
        Assert.Empty(result.Errors);
    }

    [FastReportRuntimeFact]
    public async Task ExportReportAsync_ProducesPdfForSolicitudTemplate()
    {
        var workspaceRoot = Directory.CreateTempSubdirectory("frx-mcp-solicitud-export-tests-").FullName;
      var templatePath = CreateSolicitudTemplateCopy(workspaceRoot);
        var outputPath = Path.Combine("exports", "frSolicitudViatico_novis.pdf");

        var resolver = new WorkspacePathResolver(new TestHostEnvironment { ContentRootPath = workspaceRoot });
        var inspector = new FrxTemplateInspector(resolver, NullLogger<FrxTemplateInspector>.Instance);
        var logger = new CapturingLogger<FastReportExecutionService>();
        var service = new FastReportExecutionService(resolver, inspector, logger);

        var result = await service.ExportReportAsync(new ExportReportRequest(
            TemplatePath: Path.GetRelativePath(workspaceRoot, templatePath),
            OutputPath: outputPath,
            Format: "pdf",
            DataJson: CreateSolicitudDataJson(),
            ParametersJson: CreateSolicitudParametersJson()));

        var absoluteOutputPath = Path.Combine(workspaceRoot, outputPath);
        var diagnosticOutput = string.Join(Environment.NewLine, result.Errors.Concat(logger.Messages));

        Assert.True(result.Success, diagnosticOutput);
        Assert.True(result.ProducedArtifact, diagnosticOutput);
        Assert.True(result.RuntimeAvailable, diagnosticOutput);
        Assert.Empty(result.Errors);
        Assert.True(File.Exists(absoluteOutputPath), diagnosticOutput);
        Assert.NotEqual(0, new FileInfo(absoluteOutputPath).Length);
    }

      [FastReportRuntimeFact]
      public async Task ExportReportAsync_WithPdfOptions_ReducesSolicitudPdfSize()
      {
        var workspaceRoot = Directory.CreateTempSubdirectory("frx-mcp-solicitud-size-tests-").FullName;
        var templatePath = CreateSolicitudTemplateCopy(workspaceRoot);

        var resolver = new WorkspacePathResolver(new TestHostEnvironment { ContentRootPath = workspaceRoot });
        var inspector = new FrxTemplateInspector(resolver, NullLogger<FrxTemplateInspector>.Instance);
        var service = new FastReportExecutionService(resolver, inspector, NullLogger<FastReportExecutionService>.Instance);

        var baselineResult = await service.ExportReportAsync(new ExportReportRequest(
          TemplatePath: Path.GetRelativePath(workspaceRoot, templatePath),
          OutputPath: Path.Combine("exports", "baseline.pdf"),
          Format: "pdf",
          DataJson: CreateSolicitudDataJson(),
          ParametersJson: CreateSolicitudParametersJson()));

        var optimizedResult = await service.ExportReportAsync(new ExportReportRequest(
          TemplatePath: Path.GetRelativePath(workspaceRoot, templatePath),
          OutputPath: Path.Combine("exports", "optimized.pdf"),
          Format: "pdf",
          DataJson: CreateSolicitudDataJson(),
          ParametersJson: CreateSolicitudParametersJson(),
          PdfOptions: new PdfExportOptions(
            EmbeddingFonts: false,
            Background: false,
            ImagesOriginalResolution: false,
            JpegCompression: true,
            JpegQuality: 70)));

        var baselinePath = Path.Combine(workspaceRoot, "exports", "baseline.pdf");
        var optimizedPath = Path.Combine(workspaceRoot, "exports", "optimized.pdf");
        var baselineSize = new FileInfo(baselinePath).Length;
        var optimizedSize = new FileInfo(optimizedPath).Length;

        Assert.True(baselineResult.Success, string.Join(Environment.NewLine, baselineResult.Errors));
        Assert.True(optimizedResult.Success, string.Join(Environment.NewLine, optimizedResult.Errors));
        Assert.Contains(baselineResult.Warnings, warning => warning.Contains("watermark image", StringComparison.OrdinalIgnoreCase));
        Assert.True(optimizedSize < baselineSize, $"Expected optimized PDF to be smaller. Baseline={baselineSize} bytes, Optimized={optimizedSize} bytes.");
      }

      [FastReportRuntimeFact]
      public void SolicitudTemplate_NamedRuntimeObjectsResolveInLoadedReport()
      {
        var workspaceRoot = Directory.CreateTempSubdirectory("frx-mcp-solicitud-findobject-tests-").FullName;
        var templatePath = CreateSolicitudTemplateCopy(workspaceRoot);

        using var report = new Report();
        report.Load(templatePath);

        var document = XDocument.Load(templatePath);
        var dictionary = document.Root?.Element("Dictionary");
        var missingNames = document.Root!
          .Descendants()
          .Where(element =>
            element.Attribute("Name") is not null &&
            (dictionary is null || !element.AncestorsAndSelf().Contains(dictionary)) &&
            report.FindObject(element.Attribute("Name")!.Value) is null)
          .Select(element => $"{element.Name.LocalName}:{element.Attribute("Name")!.Value}")
          .ToArray();

        Assert.Empty(missingNames);
      }

    [FastReportRuntimeFact]
    public async Task ExportReportAsync_BindsBusinessObjectDataSourceRowsIntoOutput()
    {
        // Regression guard: the template's "Orders" is a BusinessObjectDataSource. The binder used
        // to discover only TableDataSource/DataBand elements, so dataJson was dropped on the floor
        // and every payload rendered the same blank page. Two different payloads must therefore
        // produce two different PDFs.
        var workspaceRoot = Directory.CreateTempSubdirectory("frx-mcp-bo-binding-tests-").FullName;
        var templatePath = CreateSimpleExportTemplate(workspaceRoot);
        var relativeTemplatePath = Path.GetRelativePath(workspaceRoot, templatePath);

        var resolver = new WorkspacePathResolver(new TestHostEnvironment { ContentRootPath = workspaceRoot });
        var inspector = new FrxTemplateInspector(resolver, NullLogger<FrxTemplateInspector>.Instance);
        var service = new FastReportExecutionService(resolver, inspector, NullLogger<FastReportExecutionService>.Instance);

        async Task<string> Render(string dataJson)
        {
            var result = await service.ExportReportAsync(new ExportReportRequest(
                TemplatePath: relativeTemplatePath,
                OutputPath: null,
                Format: "pdf",
                DataJson: dataJson,
                ParametersJson: """{ "Title": "Binding" }"""));

            Assert.True(result.Success, string.Join(Environment.NewLine, result.Errors));
            Assert.NotNull(result.ContentBase64);

            // Compare the rasterised page streams, not the whole file: PDFSimpleExport writes a
            // random /ID into the trailer, so raw bytes differ even for identical input.
            return PdfContent.HashStreams(Convert.FromBase64String(result.ContentBase64!));
        }

        const string onePayload = """{ "Orders": [ { "Item": "Hospedaje", "Quantity": 2, "Price": 1250.50 } ] }""";
        const string twoPayload = """
{
  "Orders": [
    { "Item": "Transporte terrestre", "Quantity": 7, "Price": 99.25 },
    { "Item": "Alimentos", "Quantity": 3, "Price": 480.00 }
  ]
}
""";

        var first = await Render(onePayload);
        var firstAgain = await Render(onePayload);
        var second = await Render(twoPayload);

        // Establishes that the rendered page is deterministic for a given payload, so the
        // inequality below can only be explained by the data reaching the page.
        Assert.Equal(first, firstAgain);
        Assert.NotEqual(first, second);
    }

    [FastReportRuntimeFact]
    public async Task ExportReportAsync_WithUnknownDataSourceName_FailsWithActionableError()
    {
        var workspaceRoot = Directory.CreateTempSubdirectory("frx-mcp-unknown-source-tests-").FullName;
        var templatePath = CreateSimpleExportTemplate(workspaceRoot);

        var resolver = new WorkspacePathResolver(new TestHostEnvironment { ContentRootPath = workspaceRoot });
        var inspector = new FrxTemplateInspector(resolver, NullLogger<FrxTemplateInspector>.Instance);
        var service = new FastReportExecutionService(resolver, inspector, NullLogger<FastReportExecutionService>.Instance);

        var result = await service.ExportReportAsync(new ExportReportRequest(
            TemplatePath: Path.GetRelativePath(workspaceRoot, templatePath),
            OutputPath: null,
            Format: "pdf",
            DataJson: """{ "Ordrs": [ { "Item": "Hospedaje" } ] }""",
            ParametersJson: null));

        Assert.False(result.Success);
        var error = Assert.Single(result.Errors);
        Assert.Contains("'Ordrs'", error);
        Assert.Contains("'Orders'", error);
    }

    [FastReportRuntimeFact]
    public async Task ValidateAsync_WithUnknownParameterName_ReportsError()
    {
        var workspaceRoot = Directory.CreateTempSubdirectory("frx-mcp-unknown-param-tests-").FullName;
        var templatePath = CreateSimpleExportTemplate(workspaceRoot);

        var resolver = new WorkspacePathResolver(new TestHostEnvironment { ContentRootPath = workspaceRoot });
        var inspector = new FrxTemplateInspector(resolver, NullLogger<FrxTemplateInspector>.Instance);
        var service = new FastReportExecutionService(resolver, inspector, NullLogger<FastReportExecutionService>.Instance);

        var result = await service.ValidateAsync(new ValidateTemplateRequest(
            TemplatePath: Path.GetRelativePath(workspaceRoot, templatePath),
            DataJson: null,
            ParametersJson: """{ "Titel": "typo" }"""));

        Assert.False(result.Valid);
        Assert.Contains(result.Errors, error => error.Contains("'Titel'") && error.Contains("'Title'"));
    }

    [FastReportRuntimeFact]
    public async Task ValidateAsync_WithUnknownColumn_SucceedsWithWarning()
    {
        var workspaceRoot = Directory.CreateTempSubdirectory("frx-mcp-unknown-column-tests-").FullName;
        var templatePath = CreateSimpleExportTemplate(workspaceRoot);

        var resolver = new WorkspacePathResolver(new TestHostEnvironment { ContentRootPath = workspaceRoot });
        var inspector = new FrxTemplateInspector(resolver, NullLogger<FrxTemplateInspector>.Instance);
        var service = new FastReportExecutionService(resolver, inspector, NullLogger<FastReportExecutionService>.Instance);

        var result = await service.ValidateAsync(new ValidateTemplateRequest(
            TemplatePath: Path.GetRelativePath(workspaceRoot, templatePath),
            DataJson: """{ "Orders": [ { "Item": "Hospedaje", "Discount": 10 } ] }""",
            ParametersJson: null));

        // An extra field is tolerated (payloads are often supersets) but must not vanish silently.
        Assert.True(result.Valid, string.Join(Environment.NewLine, result.Errors));
        Assert.Contains(result.Warnings, warning => warning.Contains("'Discount'"));
    }

    [FastReportRuntimeFact]
    public async Task ValidateAsync_WithFullyMatchingSolicitudPayload_ProducesNoWarnings()
    {
        var workspaceRoot = Directory.CreateTempSubdirectory("frx-mcp-clean-payload-tests-").FullName;
        var templatePath = CreateSolicitudTemplateCopy(workspaceRoot);

        var resolver = new WorkspacePathResolver(new TestHostEnvironment { ContentRootPath = workspaceRoot });
        var inspector = new FrxTemplateInspector(resolver, NullLogger<FrxTemplateInspector>.Instance);
        var service = new FastReportExecutionService(resolver, inspector, NullLogger<FastReportExecutionService>.Instance);

        var result = await service.ValidateAsync(new ValidateTemplateRequest(
            TemplatePath: Path.GetRelativePath(workspaceRoot, templatePath),
            DataJson: CreateSolicitudDataJson(),
            ParametersJson: CreateSolicitudParametersJson()));

        Assert.True(result.Valid, string.Join(Environment.NewLine, result.Errors));
        Assert.Empty(result.Errors);
        Assert.Empty(result.Warnings);
    }

    private static string CreateSolicitudTemplateCopy(string workspaceRoot)
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var sourceTemplatePath = Path.Combine(repoRoot, "artifacts", "frSolicitudViatico_novis.frx");
        var destinationPath = Path.Combine(workspaceRoot, "templates", "frSolicitudViatico_novis.frx");
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);

      File.Copy(sourceTemplatePath, destinationPath, overwrite: true);

        return destinationPath;
    }

    private static string CreateSolicitudDataJson()
    {
        return """
{
  "DatosGenerales": {
    "NombreResponsable": "Juan Perez",
    "DepartamentoResponsable": "Operaciones",
    "TelefonoResponsable": "5551234567",
    "EmailResponsable": "juan.perez@example.com",
    "Origen": "Monterrey",
    "Destino": "Ciudad de Mexico",
    "FechaSalida": "2025-01-10T08:00:00",
    "FechaRegreso": "2025-01-12T20:00:00",
    "TipoViaje": "Negocios",
    "MotivoViaje": "Visita a cliente",
    "NumViajeros": 1,
    "Duracion": "3 dias",
    "ComplementoRuta": "Vuelo directo",
    "Moneda": "MXN",
    "CentralViatico": "1000",
    "EmpresaGasto": "Acme",
    "Autorizador": "Maria Lopez"
  },
  "DatosGeneralesPersonalViaje": [
    {
      "NombreViajero": "Juan Perez",
      "DepartamentoViajero": "Operaciones",
      "TelefonoViajero": "5551234567"
    }
  ],
  "DatosGeneralesConceptos": [
    {
      "Concepto": "Hospedaje",
      "ServicioAutorizado": 2,
      "PrecioUnitario": 625.0,
      "SubtotalAutorizado": 1250.0,
      "ServicioUtilizado": 2,
      "MontoUtilizado": 1180.0,
      "SubtotalUtilizado": 1180.0,
      "Moneda": "MXN"
    }
  ],
  "DatosGeneralesTotales": [
    {
      "Total": 1250.0,
      "Moneda": "MXN"
    }
  ]
}
""";
    }

    private static string CreateSolicitudParametersJson()
    {
        return """
{
  "Folio": 12345,
  "Fecha": "2025-01-09T00:00:00",
  "Estatus": "AUTORIZADO",
  "EstatusDocumento": "AUTORIZADO",
  "AuUsuario": "mlopez",
  "Empresa": "Acme",
  "Encabezado": "Solicitud de viaticos",
  "MuestraConceptos": "OK",
  "MuestraValeGasto": "",
  "MuestraComprobaciones": "",
  "MuestraAutorizador": "OK",
  "MuestraEmpresaGasto": "OK",
  "MuestraFirmasAut": "OK",
  "FirmaResponsable": "Juan Perez",
  "FirmaAutorizador": "Maria Lopez"
}
""";
    }

    private static string CreateSimpleExportTemplate(string workspaceRoot)
    {
        var destinationPath = Path.Combine(workspaceRoot, "templates", "invoice.frx");
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);

        File.WriteAllText(destinationPath, """
<?xml version="1.0" encoding="utf-8"?>
<Report ScriptLanguage="CSharp" ReportInfo.Created="05/09/2026 10:00:00" ReportInfo.Modified="05/09/2026 10:00:00" ReportInfo.CreatorVersion="2024.2.0.0">
  <ScriptText>using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows.Forms;
using System.Drawing;
using System.Data;
using FastReport;
using FastReport.Data;
using FastReport.Dialog;
using FastReport.Barcode;
using FastReport.Table;
using FastReport.Utils;

namespace FastReport
{
  public class ReportScript
  {
  }
}</ScriptText>
  <Dictionary>
    <BusinessObjectDataSource Name="Orders" ReferenceName="Orders" DataType="System.Int32" Enabled="true">
      <Column Name="Item" DataType="System.String"/>
      <Column Name="Quantity" DataType="System.Int32"/>
      <Column Name="Price" DataType="System.Decimal"/>
    </BusinessObjectDataSource>
    <Parameter Name="Title" DataType="System.String" AsString=""/>
  </Dictionary>
  <ReportPage Name="Page1" PaperWidth="210" PaperHeight="297" RawPaperSize="9">
    <ReportTitleBand Name="ReportTitle1" Width="718.2" Height="28.35">
      <TextObject Name="Text1" Left="0" Top="0" Width="300" Height="18.9" Text="[Title]" Font="Arial, 10pt, style=Bold"/>
    </ReportTitleBand>
    <DataBand Name="Data1" Top="37.8" Width="718.2" Height="18.9" DataSource="Orders">
      <TextObject Name="Text2" Left="0" Top="0" Width="200" Height="18.9" Text="[Orders.Item]" Font="Arial, 8pt"/>
      <TextObject Name="Text3" Left="210" Top="0" Width="100" Height="18.9" Text="[Orders.Quantity]" Font="Arial, 8pt"/>
      <TextObject Name="Text4" Left="320" Top="0" Width="100" Height="18.9" Text="[Orders.Price]" Format="Currency" Format.UseLocale="true" Format.DecimalDigits="2" Font="Arial, 8pt"/>
    </DataBand>
  </ReportPage>
</Report>
""");

        return destinationPath;
    }

  private sealed class CapturingLogger<T> : ILogger<T>
  {
    public List<string> Messages { get; } = [];

    public IDisposable BeginScope<TState>(TState state) where TState : notnull
    {
      return NoopDisposable.Instance;
    }

    public bool IsEnabled(LogLevel logLevel)
    {
      return true;
    }

    public void Log<TState>(
      LogLevel logLevel,
      EventId eventId,
      TState state,
      Exception? exception,
      Func<TState, Exception?, string> formatter)
    {
      Messages.Add($"[{logLevel}] {formatter(state, exception)}");

      if (exception is not null)
      {
        Messages.Add(exception.ToString());
      }
    }
  }

  private sealed class NoopDisposable : IDisposable
  {
    public static readonly NoopDisposable Instance = new();

    public void Dispose()
    {
    }
  }
}