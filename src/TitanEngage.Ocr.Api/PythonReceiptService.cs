using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace TitanEngage.Ocr.Api;

public sealed class PythonReceiptService(IConfiguration configuration, IWebHostEnvironment environment, ILogger<PythonReceiptService> logger)
{
    private readonly SemaphoreSlim gate = new(1);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<VisionOcrResult> ReadAsync(IReadOnlyList<IFormFile> files, CancellationToken cancellationToken)
    {
        if (files.Count is < 1 or > 5) throw new InvalidDataException("Upload 1 to 5 images.");
        var inputs = new List<object>();
        foreach (var file in files)
        {
            if (file.Length is < 1 or > 10 * 1024 * 1024)
                throw new InvalidDataException("Each image must be between 1 byte and 10 MB.");
            await using var stream = new MemoryStream();
            await file.CopyToAsync(stream, cancellationToken);
            var data = stream.ToArray();
            var jpeg = data.Length >= 3 && data[0] == 255 && data[1] == 216 && data[2] == 255;
            var png = data.Length >= 8 && data.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
            if (!jpeg && !png) throw new InvalidDataException("Only JPEG and PNG images are supported.");
            inputs.Add(new { name = Path.GetFileName(file.FileName), content = Convert.ToBase64String(data) });
        }

        await gate.WaitAsync(cancellationToken);
        try
        {
            var executable = configuration["PythonOcr:ExecutablePath"];
            if (string.IsNullOrWhiteSpace(executable))
                executable = OperatingSystem.IsWindows()
                    ? Path.GetFullPath("../../.venv/Scripts/python.exe", environment.ContentRootPath) : "python3";
            var start = new ProcessStartInfo(executable)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "Python", "receipt_reader.py"));
            start.Environment["PYTHONUTF8"] = "1";
            using var process = new Process { StartInfo = start };
            try { process.Start(); }
            catch (System.ComponentModel.Win32Exception)
            { throw new OcrUnavailableException("Python is unavailable. Configure PythonOcr:ExecutablePath and run scripts/Install-PythonOcr.ps1."); }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(files.Count * 120 + 60));
            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await process.StandardInput.WriteAsync(JsonSerializer.Serialize(new { files = inputs }).AsMemory(), timeout.Token);
                process.StandardInput.Close();
                await process.WaitForExitAsync(timeout.Token);
                var output = await stdout;
                var error = await stderr;
                if (process.ExitCode != 0)
                {
                    if (process.ExitCode == 137)
                        throw new OcrUnavailableException("The OCR worker was killed by the host (exit 137), usually because it exceeded the memory limit. The current PaddleOCR worker failed local tests with Render Free's 512 MB limit.");
                    if (process.ExitCode == 2)
                        throw new InvalidDataException("Invalid image. Upload decodable JPEG/PNG images under 10 MB and 24 million pixels.");
                    // Do not log model output or document contents.
                    logger.LogWarning("Python OCR exited with code {ExitCode}", process.ExitCode);
                    throw new OcrUnavailableException("PaddleOCR failed. Install the Python dependencies and preload the OCR models with scripts/Install-PythonOcr.ps1. See server logs for the exit code.");
                }
                try
                {
                    var result = JsonSerializer.Deserialize<VisionOcrResult>(output, JsonOptions);
                    if (result?.Pages?.Count != files.Count) throw new JsonException();
                    return result;
                }
                catch (JsonException) { throw new OcrUnavailableException("Python OCR returned an invalid result. No partial result was accepted."); }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            { throw new OcrUnavailableException("PaddleOCR timed out. Try fewer images per request or increase CPU resources."); }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync(CancellationToken.None);
                }
            }
        }
        finally { gate.Release(); }
    }
}
