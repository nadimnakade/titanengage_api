"""CPU PaddleOCR worker. No model server, cloud API, or sample-specific values."""
import base64
import io
import json
import os
import sys
import contextlib
import time
from pathlib import Path

from PIL import Image, ImageOps, UnidentifiedImageError
from pydantic import BaseModel, ConfigDict, Field


class StrictModel(BaseModel):
    model_config = ConfigDict(extra="forbid")


class Party(StrictModel):
    name: str | None
    address: str | None
    phone: str | None
    email: str | None
    website: str | None
    taxNumber: str | None


class Measurement(StrictModel):
    typeOfBlind: str | None
    lengthCm: float | None
    heightCm: float | None
    colour: str | None
    hangingType: str | None
    room: str | None
    otherDescription: str | None


class Item(StrictModel):
    description: str | None
    quantity: float | None
    unitPrice: float | None
    total: float | None


class Amounts(StrictModel):
    currency: str | None
    subtotal: float | None
    tax: float | None
    discount: float | None
    total: float | None
    deposit: float | None
    balanceDue: float | None
    taxIncluded: bool | None
    installationIncluded: bool | None


class AdditionalField(StrictModel):
    label: str
    value: str


class Receipt(StrictModel):
    documentType: str | None
    referenceNumber: str | None
    date: str | None
    vendor: Party
    customer: Party
    billTo: str | None
    measurementRows: list[Measurement] = Field(max_length=100)
    lineItems: list[Item] = Field(max_length=100)
    amounts: Amounts
    notes: list[str]
    additionalFields: list[AdditionalField]
    uncertainFields: list[str]
    rawText: str = ""
    ocrLines: list[dict] = []
    tableDetected: bool = False
    cellReadings: list[dict] = []


def prepare_image(content: str) -> str:
    data = base64.b64decode(content, validate=True)
    if not 0 < len(data) <= 10 * 1024 * 1024:
        raise ValueError("Each image must be between 1 byte and 10 MB.")
    with Image.open(io.BytesIO(data)) as image:
        if image.format not in ("JPEG", "PNG"):
            raise ValueError("Only JPEG and PNG images are supported.")
        if image.width * image.height > 24_000_000:
            raise ValueError("Images must have at most 24 million pixels.")
        image = ImageOps.exif_transpose(image).convert("RGB")
        image.thumbnail((2048, 2048))
        output = io.BytesIO()
        image.save(output, format="PNG")
    return base64.b64encode(output.getvalue()).decode("ascii")


def transcribe(content: str, model: str) -> Receipt:
    image = prepare_image(content)
    with contextlib.redirect_stdout(sys.stderr):
        from paddle_backend import extract
        result = extract(image)
    return Receipt.model_validate(result)


def read_request(request: dict) -> dict:
    files = request["files"]
    if not 1 <= len(files) <= 5:
        raise ValueError("Upload 1 to 5 JPEG or PNG images.")
    model = "PP-OCRv5"
    pages = []
    for number, file in enumerate(files, 1):
        started = time.perf_counter()
        print(f'OCR_PROGRESS page={number} phase=start elapsed_ms=0', file=sys.stderr, flush=True)
        receipt = transcribe(file["content"], model)
        print(f'OCR_PROGRESS page={number} phase=complete elapsed_ms={int((time.perf_counter()-started)*1000)}', file=sys.stderr, flush=True)
        pages.append({"pageNumber": number, "sourceFile": file["name"],
                      "needsReview": True, **receipt.model_dump()})
    return {"engine": f"paddleocr/{model}/cpu", "needsReview": True, "pages": pages,
            "warnings": [
                "Handwriting can be missed or misread. Verify all fields against the original images.",
                "Fields and totals are kept per page. Uploading pages together does not verify that they belong to one invoice.",
                "OCR confidence is not a guarantee of correctness. All recognized text is preserved in rawText and ocrLines; structured fields depend on recognized labels and table geometry."]}


def main():
    if sys.argv[1:] == ['--serve']:
        # One JSON line per request; retain cached models between requests.
        for line in sys.stdin:
            try:
                response = {'result': read_request(json.loads(line))}
            except (ValueError, UnidentifiedImageError, Image.DecompressionBombError):
                response = {'invalidImage': True}
            except Exception:
                response = {'workerFailed': True}
            print(json.dumps(response, ensure_ascii=True), flush=True)
            if response.get('workerFailed'):
                break
        return
    # File arguments are useful for repeatable local evaluations; API input uses stdin.
    if len(sys.argv) > 1:
        request = {"files": [{"name": Path(path).name,
                              "content": base64.b64encode(Path(path).read_bytes()).decode()}
                             for path in sys.argv[1:]]}
    else:
        request = json.load(sys.stdin)
    try:
        print(json.dumps(read_request(request), ensure_ascii=True))
    except (ValueError, OSError, RuntimeError, KeyError) as error:
        print(json.dumps({"error": str(error)}, ensure_ascii=True), file=sys.stderr)
        sys.exit(2 if isinstance(error, (ValueError, UnidentifiedImageError, Image.DecompressionBombError)) else 1)


if __name__ == "__main__":
    main()
