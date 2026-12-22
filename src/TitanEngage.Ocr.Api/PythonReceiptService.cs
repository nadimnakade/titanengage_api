using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace TitanEngage.Ocr.Api;

public sealed class PythonReceiptService(IConfiguration configuration, IWebHostEnvironment environment, ILogger<PythonReceiptService> logger) : IDisposable
{
    private readonly SemaphoreSlim gate = new(1);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private Process? worker;
    private Task? stderrDrain;

    public async Task<VisionOcrResult> ReadAsync(IReadOnlyList<IFormFile> files, CancellationToken cancellationToken)
    {
        var timer = Stopwatch.StartNew();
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
            logger.LogInformation("OCR acquired worker Pages={Pages} WaitAndValidationMs={ElapsedMs}", files.Count, timer.ElapsedMilliseconds);
            var process = GetWorker();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(files.Count * 120 + 60));
            try
            {
                await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { files = inputs }).AsMemory(), timeout.Token);
                await process.StandardInput.FlushAsync(timeout.Token);
                var output = await process.StandardOutput.ReadLineAsync(timeout.Token);
                if (output is null) throw new IOException("OCR worker exited.");
                using var response = JsonDocument.Parse(output);
                if (response.RootElement.TryGetProperty("invalidImage", out _))
                    throw new InvalidDataException("Invalid image. Upload decodable JPEG/PNG images under 10 MB and 24 million pixels.");
                if (!response.RootElement.TryGetProperty("result", out var resultElement))
                    throw new JsonException();
                var result = resultElement.Deserialize<VisionOcrResult>(JsonOptions);
                if (result?.Pages?.Count != files.Count) throw new JsonException();
                logger.LogInformation("OCR worker completed Pages={Pages} ElapsedMs={ElapsedMs}", files.Count, timer.ElapsedMilliseconds);
                return result;
            }
            catch (OperationCanceledException)
            {
                logger.LogWarning("OCR canceled ClientAborted={ClientAborted} ElapsedMs={ElapsedMs}", cancellationToken.IsCancellationRequested, timer.ElapsedMilliseconds);
                StopWorker();
                if (cancellationToken.IsCancellationRequested) throw;
                throw new OcrUnavailableException("PaddleOCR timed out. Try fewer images per request or increase CPU resources.");
            }
            catch (Exception exception) when (exception is not InvalidDataException &&
                exception is IOException or JsonException or InvalidOperationException)
            {
                logger.LogWarning("Python OCR worker failed Type={Type} ExitCode={ExitCode} ElapsedMs={ElapsedMs}",
                    exception.GetType().Name, process.HasExited ? process.ExitCode : (int?)null, timer.ElapsedMilliseconds);
                StopWorker();
                throw new OcrUnavailableException("PaddleOCR worker failed. Check Python dependencies, models and available memory; retry the request.");
            }
        }
        finally { gate.Release(); }
    }

    private Process GetWorker()
    {
        if (worker is { HasExited: false }) return worker;
        StopWorker();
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
        start.ArgumentList.Add("--serve");
        start.Environment["PYTHONUTF8"] = "1";
        var process = new Process { StartInfo = start };
        try { process.Start(); }
        catch (System.ComponentModel.Win32Exception)
        {
            process.Dispose();
            throw new OcrUnavailableException("Python is unavailable. Check PythonOcr:ExecutablePath.");
        }
        worker = process;
        logger.LogInformation("OCR worker started Pid={Pid}", process.Id);
        stderrDrain = DrainErrorsAsync(process.StandardError);
        return process;
    }

    private async Task DrainErrorsAsync(StreamReader reader)
    {
        // Consume diagnostics without retaining or logging receipt contents.
        try
        {
            while (await reader.ReadLineAsync() is { } line)
                if (System.Text.RegularExpressions.Regex.IsMatch(line, @"^OCR_PROGRESS page=\d+ phase=(start|complete) elapsed_ms=\d+$"))
                    logger.LogInformation("OCR worker progress {Progress}", line);
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException) { }
    }

    private void StopWorker()
    {
        if (worker is null) return;
        try
        {
            if (!worker.HasExited) worker.Kill(entireProcessTree: true);
            worker.WaitForExit();
            stderrDrain?.GetAwaiter().GetResult();
        }
        finally
        {
            worker.Dispose();
            worker = null;
            stderrDrain = null;
        }
    }

    public void Dispose() => StopWorker();
}
