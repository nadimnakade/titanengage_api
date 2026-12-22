using System.Text.Json;
using Microsoft.AspNetCore.Mvc;

namespace TitanEngage.Ocr.Api;

[ApiController]
[Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("ocr")]
[Route("api/ocr/invoices")]
public sealed class InvoicesController(TesseractOcrService ocr, MeasurementTableReader tableReader, PythonReceiptService python) : ControllerBase
{
    private const int MaxFiles = 5;
    private const long MaxFileBytes = 10 * 1024 * 1024;

    /// <summary>Read receipt text and structured fields with Python PaddleOCR on CPU.</summary>
    [HttpPost]
    [Consumes("multipart/form-data")]
    [ProducesResponseType<BlindDetailsResult>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    [RequestSizeLimit(55 * 1024 * 1024)]
    public async Task<IActionResult> ReadReceipt([FromForm] List<IFormFile> files, [FromQuery] bool download = false,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var extracted = await python.ReadAsync(files, cancellationToken);
            var result = new BlindDetailsResult(extracted.Pages
                .Select(page => new BlindDetailsPage(page.PageNumber, page.MeasurementRows)).ToArray());
            if (!download) return Ok(result);
            return File(JsonSerializer.SerializeToUtf8Bytes(result,
                new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }),
                "application/json", "receipt-ocr.json");
        }
        catch (InvalidDataException exception) { return BadRequest(new { error = exception.Message }); }
        catch (OcrUnavailableException exception)
        { return StatusCode(StatusCodes.Status503ServiceUnavailable, new { error = exception.Message }); }
    }

    /// <summary>Legacy Tesseract reader (limited handwriting accuracy).</summary>
    [HttpPost("tesseract")]
    [Consumes("multipart/form-data")]
    [ProducesResponseType<BlindDetailsResult>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    [RequestSizeLimit(55 * 1024 * 1024)]
    public async Task<IActionResult> Read([FromForm] List<IFormFile> files, [FromQuery] bool download = false,
        CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { error = "The legacy Tesseract route is Windows-only. Use POST /api/ocr/invoices for PaddleOCR." });
        if (files.Count is < 1 or > MaxFiles)
            return BadRequest(new { error = $"Upload 1 to {MaxFiles} images of the same invoice." });

        var pages = new List<OcrPage>();
        for (var index = 0; index < files.Count; index++)
        {
            var file = files[index];
            if (file.Length is < 1 or > MaxFileBytes)
                return BadRequest(new { error = $"Each image must be between 1 byte and {MaxFileBytes / 1024 / 1024} MB." });

            await using var stream = new MemoryStream();
            await file.CopyToAsync(stream, cancellationToken);
            var signature = new byte[8];
            stream.Position = 0;
            if (await stream.ReadAsync(signature, cancellationToken) < signature.Length || !IsSupportedImage(signature))
                return BadRequest(new { error = "Only JPEG and PNG images are supported." });
            stream.Position = 0;

            try
            {
                var page = await ocr.ReadAsync(stream, index + 1, Path.GetFileName(file.FileName), cancellationToken);
                pages.Add(await tableReader.ReadAsync(stream.ToArray(), page, cancellationToken));
            }
            catch (InvalidDataException exception)
            {
                return BadRequest(new { error = exception.Message });
            }
            catch (OcrUnavailableException exception)
            {
                return StatusCode(StatusCodes.Status503ServiceUnavailable, new { error = exception.Message });
            }
        }

        var result = new BlindDetailsResult(pages.Select(page => new BlindDetailsPage(page.PageNumber,
            page.MeasurementRows.Select(row => new ReceiptMeasurement(row.TypeOfBlind, row.LengthCm,
                row.HeightCm, row.Colour, row.HangingType, row.Room, row.OtherDescription)).ToArray())).ToArray());
        if (!download) return Ok(result);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(result, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
        return File(bytes, "application/json", "invoice-ocr.json");
    }

    private static bool IsSupportedImage(byte[] signature) =>
        (signature[0] == 0xFF && signature[1] == 0xD8 && signature[2] == 0xFF)
        || signature.AsSpan().SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
}
