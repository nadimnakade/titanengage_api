using System.Threading.Channels;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace TitanEngage.Ocr.Api;

public sealed record OcrJobStatus(string JobId, string Status, DateTimeOffset CreatedAt, string? Error);
public sealed record OcrJobAccepted(string JobId, string Status, string StatusUrl, string ResultUrl);

public sealed class OcrJobs(PythonReceiptService python, ILogger<OcrJobs> logger) : BackgroundService
{
    private sealed class Job(string id, List<(string Name, byte[] Bytes)> files)
    {
        public string Id { get; } = id;
        public DateTimeOffset Created { get; } = DateTimeOffset.UtcNow;
        public DateTimeOffset? Finished { get; set; }
        public string Status { get; set; } = "queued";
        public string? Error { get; set; }
        public BlindDetailsResult? Result { get; set; }
        public List<(string Name, byte[] Bytes)> Files { get; } = files;
    }

    private readonly object sync = new();
    private readonly Dictionary<string, Job> jobs = [];
    private readonly Channel<Job> queue = Channel.CreateBounded<Job>(new BoundedChannelOptions(2)
    { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });

    public string? Submit(List<(string Name, byte[] Bytes)> files)
    {
        lock (sync)
        {
            Prune();
            if (jobs.Count >= 20) return null;
            var job = new Job(Guid.NewGuid().ToString("N"), files);
            if (!queue.Writer.TryWrite(job)) return null;
            jobs.Add(job.Id, job);
            logger.LogInformation("OCR job queued JobId={JobId} Pages={Pages}", job.Id, files.Count);
            return job.Id;
        }
    }

    public (OcrJobStatus Status, BlindDetailsResult? Result)? Find(string id)
    {
        lock (sync)
        {
            Prune();
            return jobs.TryGetValue(id, out var job)
                ? (new OcrJobStatus(job.Id, job.Status, job.Created, job.Error), job.Result) : null;
        }
    }

    private void Prune()
    {
        foreach (var id in jobs.Values.Where(j => j.Finished < DateTimeOffset.UtcNow.AddMinutes(-30))
                     .Select(j => j.Id).ToArray()) jobs.Remove(id);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var job in queue.Reader.ReadAllAsync(stoppingToken))
        {
            lock (sync) job.Status = "processing";
            logger.LogInformation("OCR job processing JobId={JobId}", job.Id);
            var streams = new List<MemoryStream>();
            try
            {
                var files = job.Files.Select(file =>
                {
                    var stream = new MemoryStream(file.Bytes, writable: false);
                    streams.Add(stream);
                    return (IFormFile)new FormFile(stream, 0, stream.Length, "files", file.Name);
                }).ToList();
                // Deliberately use application shutdown, not the upload connection's cancellation token.
                var extracted = await python.ReadAsync(files, stoppingToken);
                lock (sync)
                {
                    job.Result = new BlindDetailsResult(extracted.Pages.Select(p =>
                        new BlindDetailsPage(p.PageNumber, p.MeasurementRows)).ToArray());
                    job.Status = "completed";
                }
                logger.LogInformation("OCR job completed JobId={JobId}", job.Id);
            }
            catch (Exception error)
            {
                lock (sync)
                {
                    job.Status = "failed";
                    job.Error = error is InvalidDataException ? "Invalid or unsupported image."
                        : "OCR failed or was interrupted. Submit again; check server diagnostics.";
                }
                logger.LogWarning("OCR job failed JobId={JobId} Type={Type}", job.Id, error.GetType().Name);
            }
            finally
            {
                foreach (var stream in streams) stream.Dispose();
                lock (sync)
                {
                    job.Files.Clear();
                    job.Finished = DateTimeOffset.UtcNow;
                }
            }
        }
    }
}

[ApiController]
[Route("api/ocr/jobs")]
public sealed class OcrJobsController(OcrJobs jobs) : ControllerBase
{
    [HttpPost]
    [EnableRateLimiting("ocr")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(55 * 1024 * 1024)]
    [ProducesResponseType<OcrJobAccepted>(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Submit([FromForm] List<IFormFile> files, CancellationToken cancellationToken)
    {
        if (files.Count is < 1 or > 5) return BadRequest(new { error = "Upload 1 to 5 images." });
        var copies = new List<(string Name, byte[] Bytes)>();
        foreach (var file in files)
        {
            if (file.Length is < 1 or > 10 * 1024 * 1024)
                return BadRequest(new { error = "Each image must be between 1 byte and 10 MB." });
            using var stream = new MemoryStream();
            await file.CopyToAsync(stream, cancellationToken);
            var data = stream.ToArray();
            if (!(data.Length >= 3 && data[0] == 255 && data[1] == 216 && data[2] == 255) &&
                !(data.Length >= 8 && data.AsSpan(0, 8).SequenceEqual(new byte[] {137,80,78,71,13,10,26,10})))
                return BadRequest(new { error = "Only JPEG and PNG images are supported." });
            copies.Add((Path.GetFileName(file.FileName), data));
        }
        var id = jobs.Submit(copies);
        if (id is null)
        {
            Response.Headers.RetryAfter = "30";
            return StatusCode(503, new { error = "OCR job capacity reached. Try again later." });
        }
        var url = $"{Request.PathBase}/api/ocr/jobs/{id}";
        return Accepted(url, new OcrJobAccepted(id, "queued", url, url + "/result"));
    }

    [HttpGet("{jobId}")]
    [ProducesResponseType<OcrJobStatus>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public IActionResult Status(string jobId)
    {
        Response.Headers.CacheControl = "no-store";
        var job = jobs.Find(jobId);
        return job is null ? NotFound(new { error = "Job not found, expired, or cleared by application restart." }) : Ok(job.Value.Status);
    }

    [HttpGet("{jobId}/result")]
    [ProducesResponseType<BlindDetailsResult>(StatusCodes.Status200OK)]
    [ProducesResponseType<OcrJobStatus>(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    public IActionResult Result(string jobId, [FromQuery] bool download = false)
    {
        Response.Headers.CacheControl = "no-store";
        var job = jobs.Find(jobId);
        if (job is null) return NotFound(new { error = "Job not found, expired, or cleared by application restart." });
        if (job.Value.Status.Status == "failed") return UnprocessableEntity(job.Value.Status);
        if (job.Value.Result is null)
        {
            Response.Headers.RetryAfter = "5";
            return Accepted($"{Request.PathBase}/api/ocr/jobs/{jobId}", job.Value.Status);
        }
        if (!download) return Ok(job.Value.Result);
        return File(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(job.Value.Result,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web) { WriteIndented = true }),
            "application/json", "blind-details.json");
    }
}
