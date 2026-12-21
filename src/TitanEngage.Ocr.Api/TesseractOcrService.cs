using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace TitanEngage.Ocr.Api;

public sealed class TesseractOcrService(IConfiguration configuration, IWebHostEnvironment environment)
{
    private readonly string _executable = configuration["Tesseract:ExecutablePath"] ?? "tesseract";
    private readonly string _modelDirectory = Path.GetFullPath(configuration["Tesseract:TessdataDirectory"] ?? "../../.local/tessdata", environment.ContentRootPath);
    private readonly SemaphoreSlim _processSlots = new(2);
    public bool HasEnhancedModel => File.Exists(Path.Combine(_modelDirectory, "eng.traineddata"));

    public async Task<OcrPage> ReadAsync(Stream image, int pageNumber, string sourceFile, CancellationToken cancellationToken,
        int segmentationMode = 11, bool digitsOnly = false, bool useEnhancedModel = true)
    {
        await _processSlots.WaitAsync(cancellationToken);
        var tempPath = Path.Combine(Path.GetTempPath(), $"titan-ocr-{Guid.NewGuid():N}.img");
        try
        {
            await using (var output = File.Create(tempPath))
                await image.CopyToAsync(output, cancellationToken);

            using var process = new Process();
            process.StartInfo = new ProcessStartInfo
            {
                FileName = _executable,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            foreach (var argument in new[] { tempPath, "stdout", "-l", "eng", "--psm", segmentationMode.ToString(CultureInfo.InvariantCulture) })
                process.StartInfo.ArgumentList.Add(argument);
            if (useEnhancedModel && HasEnhancedModel)
            {
                process.StartInfo.ArgumentList.Add("--tessdata-dir");
                process.StartInfo.ArgumentList.Add(_modelDirectory);
            }
            if (digitsOnly)
            {
                process.StartInfo.ArgumentList.Add("-c");
                process.StartInfo.ArgumentList.Add("tessedit_char_whitelist=0123456789.");
            }
            process.StartInfo.ArgumentList.Add("-c");
            process.StartInfo.ArgumentList.Add("tessedit_create_tsv=1");

            try { process.Start(); }
            catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or FileNotFoundException)
            {
                throw new OcrUnavailableException("Tesseract executable was not found. Set Tesseract:ExecutablePath.", exception);
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            try
            {
                var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
                var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
                var tsv = await stdout;
                var error = await stderr;
                if (process.ExitCode != 0)
                    throw new OcrUnavailableException($"Tesseract failed: {error.Trim()}");
                var lines = ParseTsv(tsv);
                return new OcrPage(pageNumber, sourceFile, string.Join('\n', lines.Select(line => line.Text)), lines);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                throw new OcrUnavailableException("Tesseract timed out after 45 seconds.");
            }
            catch
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                throw;
            }
        }
        finally
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); }
            finally { _processSlots.Release(); }
        }
    }

    public static IReadOnlyList<OcrLine> ParseTsv(string tsv)
    {
        var words = new List<(string Key, string Text, double Confidence, int X, int Y, int Width, int Height)>();
        foreach (var row in tsv.Split('\n').Skip(1))
        {
            var columns = row.TrimEnd('\r').Split('\t', 12);
            if (columns.Length != 12 || columns[0] != "5" || string.IsNullOrWhiteSpace(columns[11])) continue;
            if (!double.TryParse(columns[10], NumberStyles.Float, CultureInfo.InvariantCulture, out var confidence) || confidence < 0) continue;
            if (!int.TryParse(columns[6], out var x) || !int.TryParse(columns[7], out var y)
                || !int.TryParse(columns[8], out var width) || !int.TryParse(columns[9], out var height)) continue;
            words.Add(($"{columns[1]}:{columns[2]}:{columns[3]}:{columns[4]}", columns[11].Trim(), confidence, x, y, width, height));
        }

        return words.GroupBy(word => word.Key)
            .Select(group =>
            {
                var ordered = group.OrderBy(word => word.X).ToArray();
                var x = ordered.Min(word => word.X);
                var y = ordered.Min(word => word.Y);
                return new OcrLine(
                    string.Join(' ', ordered.Select(word => word.Text)),
                    Math.Round(ordered.Average(word => word.Confidence) / 100, 3),
                    x, y,
                    ordered.Max(word => word.X + word.Width) - x,
                    ordered.Max(word => word.Y + word.Height) - y);
            })
            .OrderBy(line => line.Y).ThenBy(line => line.X).ToArray();
    }
}

public sealed class OcrUnavailableException(string message, Exception? inner = null) : Exception(message, inner);
