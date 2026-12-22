# Titan Engage receipt OCR

ASP.NET Core 10 + Swagger, with a Python **PaddleOCR** CPU worker. No Ollama, external model server, or cloud OCR key is required. Up to five JPEG/PNG images are submitted together and returned in one JSON response/file.

## Render deployment

This repository includes `Dockerfile`, `.dockerignore`, and `render.yaml`.

1. Push the project to your Git repository.
2. On Render, create a Blueprint using `render.yaml`, or create a Web Service with **Docker** as the runtime.
3. The Blueprint selects **Free ($0)** at the user's request. **The current PaddleOCR worker does not fit this plan:** a local 512 MB container test killed the worker for exceeding memory and returned HTTP 503, including with smaller detection images and recognition batch size 1. Swagger and health can run, but OCR is not usable on Free with this worker. Free instances also sleep when idle. Running OCR for free requires a different, smaller inference implementation or an external OCR service; neither is configured here.
4. Use `/health` for the health check. The entrypoint binds to `0.0.0.0:$PORT` (default 10000).
5. Open `https://YOUR-SERVICE.onrender.com/swagger`.

The Docker build installs CPU PaddlePaddle/PaddleOCR and downloads both OCR models into the image. Uploads and results are not persisted, so a Render disk is not required. A restart retains the baked-in models. No receipt images are included in the image. Runtime recognition happens inside the container.

```powershell
docker build -t titan-engage-ocr .
docker run --rm -p 10000:10000 titan-engage-ocr
```

## Local Windows setup

Python 3.12 is recommended (PaddlePaddle does not support the installed Python 3.14).

```powershell
uv venv --python 3.12 .venv
uv pip install --python .venv/Scripts/python.exe -r python/requirements.txt
.venv/Scripts/python.exe python/preload_models.py
dotnet run --project src/TitanEngage.Ocr.Api --urls http://localhost:5267
```

The API locates `.venv/Scripts/python.exe` locally. Override `PythonOcr__ExecutablePath` for another installation; the container sets `/opt/venv/bin/python`. The Python worker files are copied during .NET publish.

## Swagger

### Background jobs (recommended for multiple images)

1. `POST /api/ocr/jobs` with multipart `files` returns HTTP 202 with `jobId`, `statusUrl`, and `resultUrl`.
2. Poll `GET /api/ocr/jobs/{jobId}` every five seconds until `completed` or `failed`.
3. Fetch `GET /api/ocr/jobs/{jobId}/result`; use `download=true` for a JSON file. Pending results return 202, failed jobs 422, and missing/expired jobs 404.

Results contain only `pages[].pageNumber` and `pages[].blindDetails`, with the seven blind-table columns. Missing readings remain null. Both legacy synchronous endpoints now use this same simplified response schema; the detailed extraction fields described below remain internal to the Python worker.

Jobs run in memory with one consumer, two waiting slots, and at most 20 retained job records. Results expire 30 minutes after completion. IIS restarts/recycles lose jobs and results; use a single application worker process. Queue capacity returns 503. Submission endpoints share a limit of five requests per minute per process; polling is excluded. Job IDs are private bearer references, not user authentication.

Python stays loaded between requests to avoid repeated model startup. Upload disconnection after acceptance does not cancel background OCR. The old synchronous endpoint still depends on its HTTP connection remaining open.

Diagnostics are written to `../diagnostics/ocr-application.log` relative to the application content root. Grant the app pool Modify access to that folder. Logs rotate at approximately 10 MB with two backups and contain timing, job IDs, and worker progress, not receipt contents. IIS stdout capture is not required.

Local background-job verification: three images accepted in 0.32 seconds, completed in approximately 106 seconds, returning 14 rows (3/8/3). Pending-result, download, unknown-job, and invalid-image failure responses were checked. This does not measure improved OCR accuracy.

Use **POST /api/ocr/invoices**, **Try it out**, then **Choose Files**. Hold Ctrl/Shift to select multiple images and click **Execute**. Set `download=true` for `receipt-ocr.json`.

Each image is a separate `pages[]` entry. Page references and totals are not merged or summed, so unrelated receipts can be uploaded together without conflating their fields.

- `rawText` and `ocrLines`: every recognized text fragment, OCR confidence and its bounding box.
- `measurementRows`: the seven-column measurement form, mapped using detected cell geometry.
- `cellReadings`: independent cropped-cell readings for blind type, length, and height, with confidence and bounds. Original whole-page readings remain in `ocrLines`. Conflicting numeric readings remain null for review.
- `customer`, `vendor`, `referenceNumber`, `date`, `billTo`, `amounts`, `notes`, `additionalFields`: values mapped from recognized labels/positions when available.
- `uncertainFields` and `needsReview`: review indicators. An empty uncertainty list is not an accuracy guarantee.

**Limitations:** PaddleOCR recognizes text; it does not automatically understand arbitrary invoice schemas. This parser targets the supplied measurement-sheet layout. Generic receipt text is preserved even when it cannot be mapped. Some optional structured fields and line-item layouts are not mapped yet and remain null/empty. Handwriting, product codes, faint text, perspective, and crossed table boundaries may be wrong or missing. Review every field against the photo. Confidence scores are engine estimates, not probabilities of correctness. The system cannot promise every value from every photo.

## Limits and errors

- 1–5 images, 10 MB and 24 million pixels per image; overall request limit 55 MB.
- JPEG/PNG only. Unsupported/invalid uploads return 400.
- Missing dependencies/models, OCR failure, or timeout returns 503.
- One OCR request runs at a time per instance. Runtime depends on CPU and image content.
- `/health` checks the HTTP process; it does not run an OCR inference.
- Legacy **POST /api/ocr/invoices/tesseract** remains available on Windows only. Render uses the PaddleOCR route.

## Verification

The 2026-12-22 cell-reading update was evaluated on the same three photos: **26 of 28 dimensions correct, 2 unresolved, 0 incorrect**. The unresolved fields are page 2, row 1 height (190 in the photo) and row 6 height (255 in the photo). This does not measure name, product-code, or total accuracy; those still contain errors. The third photo's total remains missing. 13 Python tests and 12 .NET tests pass.

The updated Linux container returned the same results via the ASP.NET upload endpoint: HTTP 200 in 86.6 seconds with a 2 CPU / 2 GiB limit, approximately 1.1 GB peak memory. This timing is not directly comparable to the older 1 CPU benchmark. The actual response is saved locally at `output/paddle-cell-api-three.json`.

### Previous whole-page reader baseline

Tested on 2026-12-21 in the Linux Docker image, limited to 1 CPU and 2 GiB RAM:

- All three supplied photos in one multipart request: HTTP 200, downloadable JSON, 134 seconds.
- Peak container memory: approximately 1.0 GB. Actual Render performance may differ.
- Dimensions against manual sample labels: 20 correct, 7 missing, 1 incorrect out of 28. The earlier Tesseract baseline had 7 correct.
- First photo: all six dimensions correct and EUR 450 extracted. Third photo's total was not extracted. Names and product codes still contain errors.
- 11 Python tests and 12 .NET tests passed. Invalid upload returned 400; health and Swagger returned 200.

This is a three-photo evaluation, not a general accuracy guarantee. The application has not been deployed to Render. The actual container response is saved locally at `output/paddle-render-three.json`.

```powershell
.venv/Scripts/python.exe -m unittest discover -s python -v
dotnet test tests/TitanEngage.Ocr.Tests
.venv/Scripts/python.exe python/receipt_reader.py 'path/to/page1.jpg' 'path/to/page2.jpg'
python python/evaluate_samples.py output/paddle-all-three.json
```

`evaluate_samples.py` contains manual dimension labels for the three supplied photos, used only for evaluation. Production OCR never imports those labels. Local test outputs under `output/` are excluded from source control and Docker builds.

Sources: [PaddleOCR](https://github.com/PaddlePaddle/PaddleOCR), [CPU inference](https://www.paddleocr.ai/main/en/version3.x/pipeline_usage/OCR.html), [Render Docker deployment](https://render.com/docs/docker).
