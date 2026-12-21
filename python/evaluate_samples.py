"""Manual sample labels for evaluation only; never imported by the OCR service."""
import json
import sys
from pathlib import Path

# Transcribed from the supplied photos. This is a small fixture, not a general accuracy claim.
EXPECTED = {
    'WhatsApp Image 2026-12-21 at 7.13.27 PM (1).jpeg': [(130, 230), (126, 264), (190, 155)],
    'WhatsApp Image 2026-12-21 at 7.13.27 PM (2).jpeg': [(115, 190), (115, 190), (122, 100), (198, 160),
                                                     (286, 270), (128, 255), (110, 255), (90, 150)],
    'WhatsApp Image 2026-12-21 at 7.13.27 PM.jpeg': [(120, 120), (170, 240), (119, 210)],
}


def evaluate(result):
    report = []
    for page in result['pages']:
        expected = EXPECTED.get(page['sourceFile'])
        if expected is None:
            continue
        rows = page['measurementRows']
        correct = missing = incorrect = 0
        differences = []
        for index, dimensions in enumerate(expected):
            for field, wanted in zip(('lengthCm', 'heightCm'), dimensions):
                actual = rows[index].get(field) if index < len(rows) else None
                if actual == wanted:
                    correct += 1
                elif actual is None:
                    missing += 1
                else:
                    incorrect += 1
                if actual != wanted:
                    differences.append({'row': index + 1, 'field': field, 'expected': wanted, 'actual': actual})
        report.append({'sourceFile': page['sourceFile'], 'expectedRows': len(expected), 'actualRows': len(rows),
                       'correctDimensions': correct, 'missingDimensions': missing, 'incorrectDimensions': incorrect,
                       'differences': differences})
    return report


if __name__ == '__main__':
    print(json.dumps(evaluate(json.loads(Path(sys.argv[1]).read_text(encoding='utf-8-sig'))), indent=2))
