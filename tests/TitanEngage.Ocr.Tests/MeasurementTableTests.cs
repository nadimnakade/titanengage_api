using OpenCvSharp;
using TitanEngage.Ocr.Api;

namespace TitanEngage.Ocr.Tests;

public class MeasurementTableTests
{
    [Fact]
    public void NumericAgreementWinsOverAnIncorrectHigherConfidenceCandidate()
    {
        OcrCandidate[] readings = [new("230", .53, "contrast/enhanced"), new("230", .88, "original/enhanced"), new("250", .99, "contrast/standard")];
        Assert.Equal("230", MeasurementTableReader.SelectNumber(readings, 3)?.Text);
    }

    [Fact]
    public void ConflictingNumbersRemainUnknown()
    {
        OcrCandidate[] readings = [new("190", .9, "first"), new("140", .95, "second")];
        Assert.Null(MeasurementTableReader.SelectNumber(readings, 3));
    }

    [Theory]
    [InlineData("26", 3)]
    [InlineData("1556", 3)]
    [InlineData(".140", 3)]
    [InlineData("26 4", 3)]
    public void PartialOrMalformedNumbersAreNotPublished(string text, int digits)
    {
        Assert.Null(MeasurementTableReader.SelectNumber([new(text, .9, "test")], digits));
    }

    [Fact]
    public void CompleteReadingCanBeUsedWhenOtherPassesLoseADigit()
    {
        Assert.Equal("264", MeasurementTableReader.SelectNumber([new("26", .8, "a"), new("264", .65, "b")], 3)?.Text);
    }

    [Fact]
    public void TouchingDigitsCanBeRecoveredByAgreementButWeakSingleReadingsStayUnknown()
    {
        Assert.Equal("230", MeasurementTableReader.SelectNumber([new("230", .6, "a"), new("230", .8, "b"), new("250", .9, "c")], 2)?.Text);
        Assert.Null(MeasurementTableReader.SelectNumber([new("56", .4, "a"), new("156", .25, "b")], 3));
    }

    [Fact]
    public void KnownBlindTypeUsesExactWordEvenWhenSurroundedByNoise()
    {
        Assert.Equal("Zebra", MeasurementTableReader.SelectText([new("\\\nZebra -", .3, "a"), new("cebra .", .8, "b")], true)?.Text);
        Assert.Equal("Sheer", MeasurementTableReader.SelectText([new("Sheel", .8, "a"), new("Sheet", .3, "b")], true)?.Text);
        Assert.Equal("Unknown", MeasurementTableReader.SelectText([new("Unknown", .8, "a")], true)?.Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GridDetectionPreservesRowsWhenOneDividerIsObscured(bool obscureDivider)
    {
        using var image = new Mat(500, 1000, MatType.CV_8UC3, Scalar.White);
        int[] xs = [50, 180, 310, 440, 570, 700, 830, 950];
        int[] ys = [100, 200, 270, 340];
        foreach (var x in xs) Cv2.Line(image, new Point(x, 100), new Point(x, 340), Scalar.Black, 3);
        foreach (var y in ys) Cv2.Line(image, new Point(50, y), new Point(950, y), Scalar.Black, 3);
        if (obscureDivider) Cv2.Line(image, new Point(185, 200), new Point(305, 200), Scalar.White, 9);
        var rows = MeasurementTableReader.DetectRows(image);
        Assert.Equal(3, rows.Count);
        Assert.All(rows, row => Assert.Equal(7, row.Length));
        Assert.True(rows[1][1].Y > 190 && rows[1][1].Bottom < 280);
    }

    [Fact]
    public void BlankImageDoesNotInventTableRows()
    {
        using var image = new Mat(500, 1000, MatType.CV_8UC3, Scalar.White);
        Assert.Empty(MeasurementTableReader.DetectRows(image));
    }
}
