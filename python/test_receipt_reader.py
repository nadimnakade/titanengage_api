import base64
import io
import json
import unittest
from unittest.mock import patch

from PIL import Image
from pydantic import ValidationError

from receipt_reader import Receipt, prepare_image, read_request, main


def receipt(reference, total):
    party = dict.fromkeys(['name', 'address', 'phone', 'email', 'website', 'taxNumber'])
    return Receipt.model_validate({
        'documentType': 'Quotation', 'referenceNumber': reference, 'date': None,
        'vendor': party, 'customer': {**party, 'name': 'Example Customer'}, 'billTo': None,
        'measurementRows': [], 'lineItems': [],
        'amounts': {**dict.fromkeys(['currency', 'subtotal', 'tax', 'discount', 'total',
                                   'deposit', 'balanceDue', 'taxIncluded', 'installationIncluded']),
                    'total': total},
        'notes': ['VAT excluded'], 'additionalFields': [], 'uncertainFields': []})


class ReceiptTests(unittest.TestCase):
    def test_server_recovers_after_invalid_image_without_restarting(self):
        output = io.StringIO()
        with patch('sys.argv', ['receipt_reader.py', '--serve']), \
             patch('sys.stdin', io.StringIO('{}\n{}\n{}\n')), patch('sys.stdout', output), \
             patch('receipt_reader.read_request', side_effect=[{'pages': [1]}, ValueError(), {'pages': [2]}]):
            main()
        self.assertEqual([json.loads(line) for line in output.getvalue().splitlines()],
                         [{'result': {'pages': [1]}}, {'invalidImage': True}, {'result': {'pages': [2]}}])

    def test_server_stops_after_model_failure(self):
        output = io.StringIO()
        with patch('sys.argv', ['receipt_reader.py', '--serve']), \
             patch('sys.stdin', io.StringIO('{}\n{}\n')), patch('sys.stdout', output), \
             patch('receipt_reader.read_request', side_effect=RuntimeError()) as read:
            main()
        self.assertEqual(read.call_count, 1)
        self.assertEqual(json.loads(output.getvalue()), {'workerFailed': True})

    def test_multiple_pages_preserve_independent_references_and_totals(self):
        with patch('receipt_reader.transcribe', side_effect=[receipt('A', 15), receipt('B', 90)]):
            result = read_request({'files': [{'name': 'a.jpg', 'content': 'a'},
                                             {'name': 'b.jpg', 'content': 'b'}]})
        self.assertEqual([page['referenceNumber'] for page in result['pages']], ['A', 'B'])
        self.assertEqual([page['amounts']['total'] for page in result['pages']], [15, 90])
        self.assertEqual(result['pages'][0]['customer']['name'], 'Example Customer')
        self.assertEqual(result['pages'][0]['notes'], ['VAT excluded'])
        self.assertIsNone(result['pages'][0]['date'])
        self.assertTrue(all(page['needsReview'] for page in result['pages']))

    def test_empty_or_excessive_uploads_do_not_call_model(self):
        with patch('receipt_reader.transcribe') as model:
            for files in ([], [{}] * 6):
                with self.assertRaises(ValueError):
                    read_request({'files': files})
            model.assert_not_called()

    def test_reject_non_image_input(self):
        with self.assertRaises(OSError):
            prepare_image(base64.b64encode(b'not an image').decode())

    def test_png_roundtrip(self):
        image = Image.new('RGB', (200, 100), 'white')
        buffer = io.BytesIO()
        image.save(buffer, 'PNG')
        encoded = prepare_image(base64.b64encode(buffer.getvalue()).decode())
        self.assertEqual(Image.open(io.BytesIO(base64.b64decode(encoded))).size, (200, 100))

    def test_model_output_must_match_schema(self):
        with self.assertRaises(ValidationError):
            Receipt.model_validate({'customer': 'invented text'})


if __name__ == '__main__':
    unittest.main()
