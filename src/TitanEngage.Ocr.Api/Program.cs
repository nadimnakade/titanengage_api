using TitanEngage.Ocr.Api;
using System.Threading.RateLimiting;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.AddProvider(new OcrFileLoggerProvider(
    Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, "..", "diagnostics"))));
builder.Logging.AddFilter<OcrFileLoggerProvider>("TitanEngage.Ocr.Api", LogLevel.Information);

builder.Services.AddControllers();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("ocr", _ => RateLimitPartition.GetFixedWindowLimiter("ocr", _ =>
        new FixedWindowRateLimiterOptions
        {
            PermitLimit = 5,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        }));
    options.OnRejected = async (context, cancellationToken) =>
    {
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
            context.HttpContext.Response.Headers.RetryAfter =
                Math.Ceiling(retryAfter.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture);
        await context.HttpContext.Response.WriteAsJsonAsync(
            new { error = "OCR rate limit exceeded. Maximum 5 requests per minute across all users. Try again later." },
            cancellationToken);
    };
});
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.DocInclusionPredicate((_, description) =>
        OperatingSystem.IsWindows() ||
        !string.Equals(description.RelativePath, "api/ocr/invoices/tesseract", StringComparison.OrdinalIgnoreCase));
});
builder.Services.AddSingleton<TesseractOcrService>();
builder.Services.AddSingleton<MeasurementTableReader>();
builder.Services.AddSingleton<PythonReceiptService>();
builder.Services.AddSingleton<OcrJobs>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<OcrJobs>());

var app = builder.Build();
app.Logger.LogInformation("OCR application started Pid={Pid}; direct diagnostic logging enabled", Environment.ProcessId);

app.Use(async (context, next) =>
{
    if (!context.Request.Path.StartsWithSegments("/api/ocr")) { await next(); return; }
    var timer = System.Diagnostics.Stopwatch.StartNew();
    var id = context.TraceIdentifier;
    context.Response.Headers["X-Request-ID"] = id;
    app.Logger.LogInformation("OCR HTTP start RequestId={RequestId} Bytes={Bytes}", id, context.Request.ContentLength);
    using var aborted = context.RequestAborted.Register(() =>
        app.Logger.LogWarning("OCR HTTP connection aborted RequestId={RequestId} ElapsedMs={ElapsedMs}", id, timer.ElapsedMilliseconds));
    try { await next(); }
    catch (Exception error)
    {
        app.Logger.LogError("OCR HTTP exception RequestId={RequestId} Type={Type}", id, error.GetType().Name);
        throw;
    }
    finally
    {
        app.Logger.LogInformation("OCR HTTP end RequestId={RequestId} Status={Status} Aborted={Aborted} ElapsedMs={ElapsedMs} WorkingSetMB={Memory}",
            id, context.Response.StatusCode, context.RequestAborted.IsCancellationRequested, timer.ElapsedMilliseconds,
            Environment.WorkingSet / 1024 / 1024);
    }
});

app.UseStaticFiles();
app.UseSwagger();
app.UseSwaggerUI(options =>
{
    options.InjectJavascript("./multi-file-upload.js");
    options.ConfigObject.AdditionalItems["plugins"] = new[] { "InvoiceMultiFilePlugin" };
});
app.UseRouting();
app.UseRateLimiter();
app.MapControllers();
app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.Run();
