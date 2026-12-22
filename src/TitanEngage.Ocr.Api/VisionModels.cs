namespace TitanEngage.Ocr.Api;

public sealed record BlindDetailsResult(IReadOnlyList<BlindDetailsPage> Pages);
public sealed record BlindDetailsPage(int PageNumber, IReadOnlyList<ReceiptMeasurement> BlindDetails);

public sealed record ReceiptParty(string? Name, string? Address, string? Phone, string? Email, string? Website, string? TaxNumber);
public sealed record ReceiptMeasurement(string? TypeOfBlind, decimal? LengthCm, decimal? HeightCm,
    string? Colour, string? HangingType, string? Room, string? OtherDescription);
public sealed record ReceiptItem(string? Description, decimal? Quantity, decimal? UnitPrice, decimal? Total);
public sealed record ReceiptAmounts(string? Currency, decimal? Subtotal, decimal? Tax, decimal? Discount,
    decimal? Total, decimal? Deposit, decimal? BalanceDue, bool? TaxIncluded, bool? InstallationIncluded);
public sealed record ReceiptAdditionalField(string Label, string Value);
public sealed record ReceiptCellReading(int RowNumber, string Column, string Text, double Confidence, CellBounds Bounds);
public sealed record ReceiptPage(int PageNumber, string SourceFile, bool NeedsReview,
    string? DocumentType, string? ReferenceNumber, string? Date, ReceiptParty Vendor, ReceiptParty Customer,
    string? BillTo, IReadOnlyList<ReceiptMeasurement> MeasurementRows, IReadOnlyList<ReceiptItem> LineItems,
    ReceiptAmounts Amounts, IReadOnlyList<string> Notes, IReadOnlyList<ReceiptAdditionalField> AdditionalFields,
    IReadOnlyList<string> UncertainFields, string RawText, IReadOnlyList<OcrLine> OcrLines, bool TableDetected,
    IReadOnlyList<ReceiptCellReading> CellReadings);
public sealed record VisionOcrResult(string Engine, bool NeedsReview, IReadOnlyList<ReceiptPage> Pages,
    IReadOnlyList<string> Warnings);
