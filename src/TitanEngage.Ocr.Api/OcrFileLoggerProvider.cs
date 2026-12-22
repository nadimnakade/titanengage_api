namespace TitanEngage.Ocr.Api;

// Dedicated diagnostics outside the web root; never record request/response bodies.
public sealed class OcrFileLoggerProvider(string directory) : ILoggerProvider
{
    private readonly object sync = new();
    private bool reportedFailure;

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);
    public void Dispose() { }

    private void Write(string category, LogLevel level, string message)
    {
        lock (sync)
        {
            try
            {
                Directory.CreateDirectory(directory);
                var path = Path.Combine(directory, "ocr-application.log");
                if (File.Exists(path) && new FileInfo(path).Length >= 10 * 1024 * 1024)
                {
                    if (File.Exists(path + ".1")) File.Move(path + ".1", path + ".2", overwrite: true);
                    File.Move(path, path + ".1", overwrite: true);
                }
                File.AppendAllText(path, $"{DateTimeOffset.UtcNow:O} [{level}] {category}: {message}{Environment.NewLine}");
                reportedFailure = false;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                if (!reportedFailure)
                    Console.Error.WriteLine($"OCR file logging failed: {error.GetType().Name}. Check diagnostics folder permissions.");
                reportedFailure = true;
            }
        }
    }

    private sealed class FileLogger(OcrFileLoggerProvider owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => level >= LogLevel.Information && level != LogLevel.None &&
            category.StartsWith("TitanEngage.Ocr.Api", StringComparison.Ordinal);
        public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(level)) owner.Write(category, level, formatter(state, exception));
        }
    }
}
