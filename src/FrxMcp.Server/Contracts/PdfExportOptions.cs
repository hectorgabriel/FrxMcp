using System.ComponentModel;

namespace FrxMcp.Server.Contracts;

/// <summary>
/// PDF export tuning. The OpenSource backend (<c>PDFSimpleExport</c>) supports only
/// <see cref="JpegQuality"/> and <see cref="ImageDpi"/>. The remaining properties exist for
/// compatibility with the commercial fork's request shape; they are accepted but ignored, and
/// each returns a warning so callers are not misled.
/// </summary>
public sealed record PdfExportOptions(
    [property: Description("JPEG quality from 1 to 100 (the backend clamps to 10-100). Lower values reduce PDF size more aggressively. Supported.")]
    int? JpegQuality = null,
    [property: Description("Rasterized-image resolution in DPI, from 96 to 1200. Higher values preserve detail at the cost of file size. Supported.")]
    int? ImageDpi = null,
    [property: Description("NOT SUPPORTED by the OpenSource PDF backend. Fonts are always embedded. Accepted for compatibility and ignored (returns a warning).")]
    bool? EmbeddingFonts = null,
    [property: Description("NOT SUPPORTED by the OpenSource PDF backend. Backgrounds are always rendered. Accepted for compatibility and ignored (returns a warning).")]
    bool? Background = null,
    [property: Description("NOT SUPPORTED directly by the OpenSource PDF backend. Prefer 'imageDpi'. When set, true maps to 1200 DPI and false to 300 DPI only if 'imageDpi' is not also provided.")]
    bool? ImagesOriginalResolution = null,
    [property: Description("NOT SUPPORTED by the OpenSource PDF backend. JPEG compression is always applied to images. Accepted for compatibility and ignored (returns a warning).")]
    bool? JpegCompression = null);