using System.Text.RegularExpressions;

namespace TitanEngage.Ocr.Api;

public static partial class InvoiceExtractor
{
    public static InvoiceOcrResult Extract(IReadOnlyList<OcrPage> pages)
    {
        var lines = pages.SelectMany(page => page.Lines).ToArray();
        var documentType = Find(lines, line => line.Text.Contains("Data Sheet", StringComparison.OrdinalIgnoreCase),
            _ => "Measurement Data Sheet");
        var reference = Find(lines, line => ReferenceRegex().IsMatch(line.Text),
            line => ReferenceRegex().Match(line.Text).Value);
        var contact = Find(lines, line => ContactRegex().IsMatch(line.Text),
            line => ContactRegex().Match(line.Text).Value.Replace(" ", ""));
        var total = Find(lines, line => MoneyRegex().IsMatch(line.Text),
            line => MoneyRegex().Match(line.Text).Groups[1].Value);
        var currency = total.Value is null ? Unknown : new ExtractedField("EUR", total.Confidence);

        var warnings = new List<string>();
        if (pages.Count > 1)
            warnings.Add("Pages were grouped because they were uploaded together; the API does not verify that they belong to the same invoice.");
        warnings.Add("Handwriting in these forms may be missed or misread by Tesseract. Check every extracted field against the images before using it.");
        if (reference.Value is null || contact.Value is null || total.Value is null)
            warnings.Add("Some fields could not be read reliably and are null. Consult pages[].rawText and pages[].lines.");

        return new InvoiceOcrResult(new InvoiceFields(documentType, reference, Unknown, contact, total, currency), pages, warnings);
    }

    private static readonly ExtractedField Unknown = new(null, null);

    private static ExtractedField Find(IEnumerable<OcrLine> lines, Func<OcrLine, bool> predicate, Func<OcrLine, string> value)
    {
        var candidate = lines.Where(predicate).OrderByDescending(line => line.Confidence).FirstOrDefault();
        return candidate is null || candidate.Confidence < 0.5
            ? Unknown
            : new ExtractedField(value(candidate), candidate.Confidence);
    }

    [GeneratedRegex(@"^\s*\d{4}\s*$")]
    private static partial Regex ReferenceRegex();

    [GeneratedRegex(@"\b(?:\d[\s-]?){8,12}\b")]
    private static partial Regex ContactRegex();

    [GeneratedRegex(@"(?:€|EUR)\s*(\d+(?:[.,]\d{2})?)", RegexOptions.IgnoreCase)]
    private static partial Regex MoneyRegex();
}
