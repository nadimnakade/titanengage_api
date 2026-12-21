import unittest
from paddle_backend import number, parse, select_dimension


def line(text, x, y, w=70, h=20, confidence=.95):
    return dict(text=text, x=x, y=y, width=w, height=h, confidence=confidence)


class SpatialParserTests(unittest.TestCase):
    def test_cell_reading_recovers_missing_number_but_not_conflicts(self):
        self.assertEqual(select_dimension(None, 0, {'text': '142.', 'confidence': .9}), 142)
        self.assertIsNone(select_dimension(142, .95, {'text': '147', 'confidence': .9}))
        self.assertIsNone(select_dimension(100, .72, {'text': '1%0', 'confidence': .72}))
        self.assertIsNone(select_dimension(None, 0, {'text': '142', 'confidence': .4}))

    def test_merged_text_is_split_using_cell_evidence_and_original_is_retained(self):
        row = [(i*100, 200, 99, 80) for i in range(7)]
        lines = [line('Roller142', 10, 220, 150), line('220', 210, 220)]
        readings = {row[0]: {'text': 'Roller', 'confidence': .9},
                    row[1]: {'text': '142', 'confidence': .9}}
        result = parse(lines, [row], 700, 600, readings)
        self.assertEqual(result['measurementRows'][0]['typeOfBlind'], 'Roller')
        self.assertEqual(result['measurementRows'][0]['lengthCm'], 142)
        self.assertIn('Roller142', result['rawText'])
        self.assertEqual(result['cellReadings'][1]['column'], 'lengthCm')

    def test_values_stay_in_printed_columns_and_raw_text_is_preserved(self):
        row = [(i*100, 200, 99, 80) for i in range(7)]
        lines = [line('Sheer', 10, 220), line('130', 110, 220), line('230', 210, 220),
                 line('Bed 2', 410, 220), line('unmapped note', 10, 400)]
        result = parse(lines, [row], 700, 600)
        self.assertEqual(result['measurementRows'][0]['hangingType'], 'Bed 2')
        self.assertIsNone(result['measurementRows'][0]['room'])
        self.assertEqual(result['measurementRows'][0]['lengthCm'], 130)
        self.assertIn('unmapped note', result['rawText'])
        self.assertIn('unmapped note', [f['value'] for f in result['additionalFields']])

    def test_labels_extract_customer_without_using_sample_values(self):
        lines = [line("CLIENT'S NAME: Alice Example", 20, 20, 200), line('CONTACT: 12345678', 400, 20, 200)]
        result = parse(lines, [], 700, 600)
        self.assertEqual(result['customer']['name'], 'Alice Example')
        self.assertEqual(result['customer']['phone'], '12345678')
        self.assertIsNone(result['referenceNumber'])

    def test_non_numeric_and_missing_values_are_not_guessed(self):
        self.assertIsNone(number('l30'))
        result = parse([], [], 700, 600)
        self.assertEqual(result['measurementRows'], [])
        self.assertIsNone(result['amounts']['total'])
        self.assertFalse(result['tableDetected'])

    def test_contact_to_right_is_not_customer_address(self):
        lines = [line('ADDRESS', 20, 40), line('CONACr 12345678', 450, 65, 200)]
        result = parse(lines, [], 700, 600)
        self.assertIsNone(result['customer']['address'])
        self.assertEqual(result['customer']['phone'], '12345678')

    def test_section_heading_is_not_a_customer_name(self):
        result = parse([line('CLIENT DETAILS', 20, 20)], [], 700, 600)
        self.assertIsNone(result['customer']['name'])

    def test_tall_name_does_not_leak_into_address(self):
        lines = [line('CLIENTS NAME', 90, 232, 118, 25),
                 line('Alice', 252, 210, 149, 66), line('Example', 407, 211, 146, 67),
                 line('ADDRESS', 92, 265, 82, 25), line('Any Town', 266, 287, 155, 65),
                 line('CONTACT', 599, 258, 82, 29)]
        result = parse(lines, [], 1200, 1600)
        self.assertEqual(result['customer']['address'], 'Any Town')
