using System.Globalization;
using OpenCvSharp;

namespace TitanEngage.Ocr.Api;

/// <summary>Reads the seven printed columns of the Home Gallery measurement form.</summary>
public sealed class MeasurementTableReader(TesseractOcrService ocr)
{
    private static readonly string[] Columns = ["typeOfBlind", "lengthCm", "heightCm", "colour", "hangingType", "room", "otherDescription"];

    public async Task<OcrPage> ReadAsync(byte[] imageBytes, OcrPage page, CancellationToken cancellationToken)
    {
        using var image = Cv2.ImDecode(imageBytes, ImreadModes.Color);
        if (image.Empty()) throw new InvalidDataException("The image could not be decoded.");
        if ((long)image.Width * image.Height > 24_000_000)
            throw new InvalidDataException("Images must have at most 24 million pixels.");

        var rows = DetectRows(image);
        if (rows.Count < 2)
            return page with { TableWarnings = ["A complete seven-column measurement grid was not detected. Raw page OCR is still available."] };

        var result = new List<MeasurementRow>();
        // Printed headings and empty rows have no blue ink and are skipped below.
        foreach (var row in rows.Take(16))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var readings = new List<CellReading>();
            var inkInFirstColumns = 0;
            for (var column = 0; column < 7; column++)
            {
                var box = row[column];
                using var crop = new Mat(image, box);
                using var prepared = PrepareCell(crop, out var inkCount, out var digitCount);
                if (column < 3) inkInFirstColumns += inkCount;
                string? text = null;
                double? confidence = null;
                var candidates = new List<OcrCandidate>();
                if (inkCount >= 12)
                {
                    var numeric = column is 1 or 2;
                    var variants = new[] { (prepared, true, "contrast/enhanced"), (crop, true, "original/enhanced"), (prepared, false, "contrast/standard") };
                    foreach (var (variant, enhanced, method) in variants)
                    {
                        if (enhanced && !ocr.HasEnhancedModel && method.StartsWith("contrast/")) continue;
                        await using var stream = new MemoryStream(variant.ToBytes(".png"));
                        var cell = await ocr.ReadAsync(stream, page.PageNumber, page.SourceFile, cancellationToken,
                            numeric ? 7 : 6, numeric, enhanced);
                        if (!string.IsNullOrWhiteSpace(cell.RawText))
                            candidates.Add(new OcrCandidate(cell.RawText.Trim(), cell.Lines.Count == 0 ? null : Math.Round(cell.Lines.Average(line => line.Confidence), 3),
                                enhanced && !ocr.HasEnhancedModel ? "original/standard" : method));
                    }
                    var selected = numeric ? SelectNumber(candidates, digitCount) : SelectText(candidates, column == 0);
                    text = selected?.Text;
                    confidence = selected?.Confidence;
                }
                readings.Add(new CellReading(text, confidence, new CellBounds(box.X, box.Y, box.Width, box.Height), candidates));
            }
            if (inkInFirstColumns < 30) continue;
            var evidence = Columns.Select((name, index) => (name, reading: readings[index])).ToDictionary(pair => pair.name, pair => pair.reading);
            result.Add(new MeasurementRow(result.Count + 1, readings[0].Text, Number(readings[1].Text), Number(readings[2].Text),
                readings[3].Text, readings[4].Text, readings[5].Text, readings[6].Text, evidence));
        }
        return page with
        {
            MeasurementRows = result,
            TableWarnings = ["Cell values follow the printed columns, even when handwriting appears in the wrong column. All handwritten rows require review.",
                "Conflicting, incomplete, or weak numeric readings are null unless multiple passes agree. Alternative OCR readings are preserved in each row's evidence.",
                "The table reader targets blue handwriting. Blind types may be normalized to Roller, Sheer, or Zebra; see evidence for the original readings."]
        };
    }

    private static decimal? Number(string? text) =>
        !string.IsNullOrWhiteSpace(text) && char.IsDigit(text[0]) && char.IsDigit(text[^1]) &&
        decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) && value > 0 && value <= 10000 ? value : null;

    internal static OcrCandidate? SelectNumber(IEnumerable<OcrCandidate> candidates, int digitCount)
    {
        if (digitCount < 1) return null;
        var readings = candidates.ToArray();
        // Two touching digits may form one component. Agreement can recover that case,
        // but a reading shorter than the visible glyph count is likely missing a digit.
        var agreement = readings.Where(candidate => Number(candidate.Text) is not null
                && candidate.Text.Count(char.IsDigit) >= digitCount && candidate.Text.Count(char.IsDigit) <= digitCount + 1)
            .GroupBy(candidate => Number(candidate.Text)).OrderByDescending(group => group.Count()).ToArray();
        if (agreement.Length > 0 && agreement[0].Count() >= 2
            && (agreement.Length == 1 || agreement[0].Count() > agreement[1].Count()))
            return agreement[0].OrderByDescending(candidate => candidate.Confidence).First();

        var plausible = readings.Where(candidate => Number(candidate.Text) is not null
            && candidate.Text.Count(char.IsDigit) == digitCount).ToArray();
        var groups = plausible.GroupBy(candidate => Number(candidate.Text)).OrderByDescending(group => group.Count()).ToArray();
        if (groups.Length == 0 || (groups.Length > 1 && groups[0].Count() <= groups[1].Count())) return null;
        var selected = groups[0].OrderByDescending(candidate => candidate.Confidence).First();
        return selected.Confidence >= .5 ? selected : null;
    }

    internal static OcrCandidate? SelectText(IReadOnlyList<OcrCandidate> candidates, bool blindType)
    {
        if (blindType)
        {
            string[] types = ["Roller", "Sheer", "Zebra"];
            foreach (var type in types)
            {
                var exact = candidates.FirstOrDefault(candidate => Tokens(candidate.Text).Any(token => token.Equals(type, StringComparison.OrdinalIgnoreCase)));
                if (exact is not null) return exact with { Text = type };
            }
            // Correct a one-letter OCR error only when separate passes support the same known type.
            var supported = types.Where(type => candidates.Count(candidate => Tokens(candidate.Text)
                .Any(token => OneLetterApart(token, type))) >= 2).ToArray();
            if (supported.Length == 1) return candidates.OrderByDescending(candidate => candidate.Confidence).First() with { Text = supported[0] };
        }
        return candidates.GroupBy(candidate => candidate.Text.Trim(), StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(group => group.Count()).ThenByDescending(group => group.Max(candidate => candidate.Confidence))
            .FirstOrDefault()?.OrderByDescending(candidate => candidate.Confidence).First();
    }

    private static IEnumerable<string> Tokens(string text) => System.Text.RegularExpressions.Regex.Matches(text, "[A-Za-z]+")
        .Select(match => match.Value);

    private static bool OneLetterApart(string left, string right) => left.Length == right.Length &&
        left.Zip(right).Count(pair => char.ToUpperInvariant(pair.First) != char.ToUpperInvariant(pair.Second)) <= 1;

    internal static List<Rect[]> DetectRows(Mat image)
    {
        using var gray = new Mat();
        using var binary = new Mat();
        Cv2.CvtColor(image, gray, ColorConversionCodes.BGR2GRAY);
        Cv2.AdaptiveThreshold(gray, binary, 255, AdaptiveThresholdTypes.GaussianC, ThresholdTypes.BinaryInv, 41, 12);
        using var horizontal = new Mat();
        using var vertical = new Mat();
        using var horizontalKernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(Math.Max(80, image.Width / 8), 1));
        using var verticalKernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(1, Math.Max(60, image.Height / 15)));
        Cv2.MorphologyEx(binary, horizontal, MorphTypes.Open, horizontalKernel);
        Cv2.MorphologyEx(binary, vertical, MorphTypes.Open, verticalKernel);
        using var grid = new Mat();
        Cv2.BitwiseOr(horizontal, vertical, grid);
        // Long ruled edges survive shadows and camera tilt better than axis-aligned kernels alone.
        var segments = Cv2.HoughLinesP(binary, 1, Math.PI / 1800, 60, Math.Max(80, image.Width * .12), 35);
        foreach (var segment in segments)
        {
            var dx = segment.P2.X - segment.P1.X;
            var dy = segment.P2.Y - segment.P1.Y;
            var length = Math.Sqrt(dx * dx + dy * dy);
            if ((Math.Abs(dy) < Math.Abs(dx) * .08 && length > image.Width * .5)
                || (Math.Abs(dx) < Math.Abs(dy) * .15 && length > Math.Max(80, image.Height * .2)))
            {
                var extension = new Point((int)(dx / length * 12), (int)(dy / length * 12));
                Cv2.Line(grid, segment.P1 - extension, segment.P2 + extension, Scalar.White, 3);
            }
        }
        using var joinKernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(5, 5));
        Cv2.MorphologyEx(grid, grid, MorphTypes.Close, joinKernel);
        Cv2.Dilate(grid, grid, joinKernel);
        // A photo may cut off the right edge of the last (description) column.
        Cv2.Line(grid, new Point(image.Width - 1, 0), new Point(image.Width - 1, image.Height - 1), Scalar.White, 2);
        Cv2.FindContours(grid, out Point[][] contours, out _, RetrievalModes.List, ContourApproximationModes.ApproxSimple);
        var boxes = contours.Select(contour => (box: Cv2.BoundingRect(contour), area: Math.Abs(Cv2.ContourArea(contour))))
            .Where(item => item.box.Width > image.Width * .045 && item.box.Width < image.Width * .3
                && item.box.Height > 25 && item.box.Height < Math.Min(image.Height * .4, 220)
                && item.area > item.box.Width * item.box.Height * .7)
            .Select(item => item.box).OrderBy(box => box.Y + box.Height / 2).ToList();
        if (boxes.Count == 0) return [];
        var typicalHeight = boxes.Select(box => box.Height).Order().ElementAt(boxes.Count / 2);
        // Covered grid lines can merge two cells. Use their neighbours to recover the separate rows.
        boxes = boxes.Where(box => box.Height < typicalHeight * 1.8).ToList();
        var groups = new List<List<Rect>>();
        foreach (var box in boxes)
        {
            var group = groups.LastOrDefault();
            if (group is null || Math.Abs(group.Average(cell => cell.Y + cell.Height / 2d) - (box.Y + box.Height / 2d)) > box.Height * .4)
                groups.Add([box]);
            else group.Add(box);
        }
        var complete = groups.Where(group => group.Count == 7).Select(group => group.OrderBy(box => box.X).ToArray()).ToArray();
        if (complete.Length == 0) return [];
        var recovered = new List<Rect[]>();
        foreach (var group in groups.Where(group => group.Count is >= 5 and <= 7))
        {
            var centerY = group.Average(box => box.Y + box.Height / 2d);
            var template = complete.MinBy(row => Math.Abs(row.Average(box => box.Y + box.Height / 2d) - centerY))!;
            var mapped = new Dictionary<int, Rect>();
            foreach (var box in group)
            {
                var index = Enumerable.Range(0, 7).MinBy(index => Math.Abs(template[index].X + template[index].Width / 2d - box.X - box.Width / 2d));
                if (!mapped.TryAdd(index, box)) { mapped.Clear(); break; }
            }
            if (mapped.Count < 5) continue;
            var offset = mapped.Average(pair => pair.Value.X - template[pair.Key].X);
            var meanX = group.Average(box => box.X + box.Width / 2d);
            var variance = group.Sum(box => Math.Pow(box.X + box.Width / 2d - meanX, 2));
            var slope = variance == 0 ? 0 : group.Sum(box => (box.X + box.Width / 2d - meanX) * (box.Y + box.Height / 2d - centerY)) / variance;
            var height = (int)group.Select(box => box.Height).Order().ElementAt(group.Count / 2);
            var row = new Rect[7];
            for (var column = 0; column < 7; column++)
            {
                if (mapped.TryGetValue(column, out var box)) row[column] = box;
                else
                {
                    var x = (int)Math.Round(template[column].X + offset);
                    var width = template[column].Width;
                    var y = (int)Math.Round(centerY + slope * (x + width / 2d - meanX) - height / 2d);
                    row[column] = new Rect(x, y, width, height) & new Rect(0, 0, image.Width, image.Height);
                }
            }
            if (row.Any(box => box.Width <= 6 || box.Height <= 6)) continue;
            recovered.Add(row.Select(box => new Rect(box.X + 3, box.Y + 3, box.Width - 6, box.Height - 6)).ToArray());
        }
        return recovered;
    }

    private static Mat PrepareCell(Mat crop, out int inkCount, out int digitCount)
    {
        var channels = Cv2.Split(crop);
        try
        {
            using var difference = new Mat();
            using var mask = new Mat();
            Cv2.Subtract(channels[0], channels[2], difference);
            Cv2.Threshold(difference, mask, 12, 255, ThresholdTypes.Binary);
            inkCount = Cv2.CountNonZero(mask);
            using var gray = new Mat();
            using var binary = new Mat();
            Cv2.CvtColor(crop, gray, ColorConversionCodes.BGR2GRAY);
            Cv2.Threshold(gray, binary, 0, 255, ThresholdTypes.Binary | ThresholdTypes.Otsu);
            using var ink = new Mat();
            Cv2.BitwiseNot(binary, ink);
            Cv2.FindContours(ink, out Point[][] contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
            var glyphs = contours.Select(Cv2.BoundingRect).ToArray();
            var tallest = glyphs.Length == 0 ? 0 : glyphs.Max(box => box.Height);
            var significant = glyphs.Where(box => box.Height >= Math.Max(8, tallest * .4) && box.Width * box.Height >= 20)
                .OrderBy(box => box.X).ToArray();
            digitCount = 0;
            var right = -1;
            foreach (var box in significant)
            {
                if (box.X > right) digitCount++;
                right = Math.Max(right, box.Right);
            }
            using var enlarged = new Mat();
            Cv2.Resize(binary, enlarged, new Size(), 3, 3, InterpolationFlags.Cubic);
            var padded = new Mat();
            Cv2.CopyMakeBorder(enlarged, padded, 20, 20, 20, 20, BorderTypes.Constant, Scalar.White);
            return padded;
        }
        finally { foreach (var channel in channels) channel.Dispose(); }
    }
}
