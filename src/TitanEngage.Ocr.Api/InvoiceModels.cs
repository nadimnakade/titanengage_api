namespace TitanEngage.Ocr.Api;

public sealed record OcrLine(string Text, double Confidence, int X, int Y, int Width, int Height);

public sealed record OcrPage(int PageNumber, string SourceFile, string RawText, IReadOnlyList<OcrLine> Lines)
{
    public IReadOnlyList<MeasurementRow> MeasurementRows { get; init; } = [];
    public IReadOnlyList<string> TableWarnings { get; init; } = [];
}

public sealed record CellBounds(int X, int Y, int Width, int Height);
public sealed record OcrCandidate(string Text, double? Confidence, string Method);
public sealed record CellReading(string? Text, double? Confidence, CellBounds Bounds, IReadOnlyList<OcrCandidate> Candidates);
public sealed record MeasurementRow(int RowNumber, string? TypeOfBlind, decimal? LengthCm, decimal? HeightCm,
    string? Colour, string? HangingType, string? Room, string? OtherDescription,
    IReadOnlyDictionary<string, CellReading> Evidence, bool NeedsReview = true);

public sealed record ExtractedField(string? Value, double? Confidence);

public sealed record InvoiceFields(
    ExtractedField DocumentType,
    ExtractedField ReferenceNumber,
    ExtractedField CustomerName,
    ExtractedField ContactNumber,
    ExtractedField TotalAmount,
    ExtractedField Currency);

public sealed record InvoiceOcrResult(
    InvoiceFields Fields,
    IReadOnlyList<OcrPage> Pages,
    IReadOnlyList<string> Warnings);
