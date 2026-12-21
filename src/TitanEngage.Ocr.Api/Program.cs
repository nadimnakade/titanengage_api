using TitanEngage.Ocr.Api;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddSingleton<TesseractOcrService>();
builder.Services.AddSingleton<MeasurementTableReader>();
builder.Services.AddSingleton<PythonReceiptService>();

var app = builder.Build();

app.UseStaticFiles();
app.UseSwagger();
app.UseSwaggerUI(options =>
{
    options.InjectJavascript("./multi-file-upload.js");
    options.ConfigObject.AdditionalItems["plugins"] = new[] { "InvoiceMultiFilePlugin" };
});
app.MapControllers();
app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.Run();
