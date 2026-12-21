"""PaddleOCR detection/recognition plus conservative spatial form parsing."""
import base64
import functools
import difflib
import os
import re

os.environ.setdefault('PADDLE_PDX_DISABLE_MODEL_SOURCE_CHECK', 'True')
os.environ.setdefault('OMP_NUM_THREADS', '2')

import cv2
import numpy as np


@functools.lru_cache(maxsize=1)
def engine():
    from paddleocr import PaddleOCR
    return PaddleOCR(device='cpu',
                     text_detection_model_name='PP-OCRv5_mobile_det',
                     text_recognition_model_name='PP-OCRv5_mobile_rec',
                     use_doc_orientation_classify=False, use_doc_unwarping=False,
                     use_textline_orientation=False, enable_mkldnn=False, cpu_threads=2,
                     text_det_limit_side_len=1600, text_det_limit_type='max')


def grid_rows(image):
    h, w = image.shape[:2]
    gray = cv2.cvtColor(image, cv2.COLOR_BGR2GRAY)
    binary = cv2.adaptiveThreshold(gray, 255, cv2.ADAPTIVE_THRESH_GAUSSIAN_C, cv2.THRESH_BINARY_INV, 41, 12)
    horizontal = cv2.morphologyEx(binary, cv2.MORPH_OPEN, np.ones((1, max(80, w // 8)), np.uint8))
    vertical = cv2.morphologyEx(binary, cv2.MORPH_OPEN, np.ones((max(60, h // 15), 1), np.uint8))
    grid = horizontal | vertical
    segments = cv2.HoughLinesP(binary, 1, np.pi / 1800, 60, minLineLength=max(80, w * .12), maxLineGap=35)
    for x1, y1, x2, y2 in ([] if segments is None else segments[:, 0]):
        dx, dy = int(x2-x1), int(y2-y1)
        length = max(1, np.hypot(dx, dy))
        if (abs(dy) < abs(dx)*.08 and length > w*.5) or (abs(dx) < abs(dy)*.15 and length > max(80, h*.2)):
            ex, ey = int(dx/length*12), int(dy/length*12)
            cv2.line(grid, (x1-ex, y1-ey), (x2+ex, y2+ey), 255, 3)
    grid = cv2.dilate(cv2.morphologyEx(grid, cv2.MORPH_CLOSE, np.ones((5, 5), np.uint8)), np.ones((5, 5), np.uint8))
    cv2.line(grid, (w-1, 0), (w-1, h-1), 255, 2)
    contours, _ = cv2.findContours(grid, cv2.RETR_LIST, cv2.CHAIN_APPROX_SIMPLE)
    boxes = []
    for contour in contours:
        x, y, cw, ch = cv2.boundingRect(contour)
        if w*.045 < cw < w*.3 and 25 < ch < min(h*.4, 220) and cv2.contourArea(contour) > cw*ch*.7:
            boxes.append((x, y, cw, ch))
    if not boxes:
        return []
    typical = np.median([b[3] for b in boxes])
    groups = []
    for box in sorted((b for b in boxes if b[3] < typical*1.8), key=lambda b: b[1]+b[3]/2):
        if not groups or abs(np.mean([b[1]+b[3]/2 for b in groups[-1]])-(box[1]+box[3]/2)) > box[3]*.4:
            groups.append([box])
        else:
            groups[-1].append(box)
    complete = [sorted(g) for g in groups if len(g) == 7]
    if not complete:
        return []
    rows = []
    for group in groups:
        if not 5 <= len(group) <= 7:
            continue
        cy = np.mean([b[1]+b[3]/2 for b in group])
        template = min(complete, key=lambda r: abs(np.mean([b[1]+b[3]/2 for b in r])-cy))
        mapped = {}
        for b in group:
            index = min(range(7), key=lambda i: abs(template[i][0]+template[i][2]/2-b[0]-b[2]/2))
            if index in mapped:
                mapped = {}; break
            mapped[index] = b
        if len(mapped) < 5:
            continue
        offset = np.mean([b[0]-template[i][0] for i, b in mapped.items()])
        xs = [b[0]+b[2]/2 for b in group]
        ys = [b[1]+b[3]/2 for b in group]
        slope = np.polyfit(xs, ys, 1)[0]
        height = int(np.median([b[3] for b in group]))
        row = []
        for i in range(7):
            x, _, cw, _ = template[i]
            x = int(x+offset)
            y = int(cy+slope*(x+cw/2-np.mean(xs))-height/2)
            row.append(mapped.get(i, (x, y, cw, height)))
        rows.append(row)
    return rows


def number(text):
    text = (text or '').strip()
    return float(text.replace(',', '.')) if re.fullmatch(r'\d+(?:[.,]\d+)?', text) else None


def select_dimension(original, original_confidence, reading):
    """Keep disagreements unresolved; crop recognition is evidence, not ground truth."""
    candidate = number(reading['text'].strip().rstrip('.'))
    if candidate is not None and reading['confidence'] >= .7:
        return candidate if original is None or original == candidate else None
    return original if original_confidence >= .85 else None


@functools.lru_cache(maxsize=1)
def cell_engine():
    from paddleocr import TextRecognition
    return TextRecognition(model_name='PP-OCRv5_mobile_rec', device='cpu',
                           enable_mkldnn=False, cpu_threads=2)


def read_cells(image, rows, lines):
    crops, boxes = [], []
    for row in rows:
        x, y, w, h = row[0]
        texts = [l['text'] for l in lines if y <= l['y']+l['height']/2 <= y+h
                 and x <= l['x']+l['width']/2 < row[3][0]]
        if not texts or any(re.search(r'blind|height|length', t, re.I) for t in texts):
            continue
        for box in row[:3]:
            x, y, w, h = box
            crop = image[max(0, y):y+h, max(0, x):x+w]
            if crop.size:
                crops.append(crop)
                boxes.append(tuple(box))
    if not crops:
        return {}
    readings = {}
    for box, prediction in zip(boxes, cell_engine().predict(crops, batch_size=1)):
        data = prediction.json['res']
        readings[box] = {'text': data['rec_text'], 'confidence': round(float(data['rec_score']), 3)}
    return readings


def parse(lines, rows, width, height, cell_readings=None):
    party = dict.fromkeys(['name', 'address', 'phone', 'email', 'website', 'taxNumber'])
    result = {'documentType': None, 'referenceNumber': None, 'date': None, 'vendor': party.copy(),
              'customer': party.copy(), 'billTo': None, 'measurementRows': [], 'lineItems': [],
              'amounts': dict.fromkeys(['currency', 'subtotal', 'tax', 'discount', 'total', 'deposit',
                                       'balanceDue', 'taxIncluded', 'installationIncluded']),
              'notes': [], 'additionalFields': [], 'uncertainFields': [], 'cellReadings': [],
              'rawText': '\n'.join(line['text'] for line in lines), 'ocrLines': lines, 'tableDetected': bool(rows)}
    def region(box):
        x, y, w, h = box
        return [line for line in lines if x <= line['x']+line['width']/2 <= x+w
                and y <= line['y']+line['height']/2 <= y+h]
    def text(items):
        return '\n'.join(line['text'] for line in sorted(items, key=lambda l: (l['y']//12, l['x']))) or None
    columns = ['typeOfBlind', 'lengthCm', 'heightCm', 'colour', 'hangingType', 'room', 'otherDescription']
    used = set()
    for row in rows:
        cells = [region(box) for box in row]
        values = [text(cell) for cell in cells]
        if not any(values[:3]) or any(re.search(r'type of blind|length|height', value or '', re.I) for value in values[:3]):
            continue
        item = dict(zip(columns, values))
        for name in ('lengthCm', 'heightCm'):
            value = item[name]
            item[name] = number(value)
            if value and item[name] is None:
                result['uncertainFields'].append(f'measurementRows[{len(result["measurementRows"])}].{name}')
        for col, box in enumerate(row[:3]):
            reading = (cell_readings or {}).get(tuple(box))
            if reading is None:
                continue
            name = columns[col]
            result['cellReadings'].append({'rowNumber': len(result['measurementRows'])+1,
                'column': name, **reading,
                'bounds': dict(zip(('x', 'y', 'width', 'height'), map(int, box)))})
            if col == 0:
                if reading['text'].strip() and reading['confidence'] >= .6:
                    item[name] = reading['text'].strip()
            else:
                original_confidence = min((l['confidence'] for l in cells[col]), default=0)
                item[name] = select_dimension(item[name], original_confidence, reading)
                if item[name] is None:
                    result['uncertainFields'].append(f'measurementRows[{len(result["measurementRows"])}].{name}')
        result['measurementRows'].append(item)
        used.update(id(line) for cell in cells for line in cell)

    top = min((b[1] for row in rows for b in row), default=height*.4)
    bottom = max((b[1]+b[3] for row in rows for b in row), default=height*.6)
    header = [line for line in lines if line['y'] < top]

    def labelled(pattern, candidates, right_limit=None):
        for line in candidates:
            match = re.search(pattern, line['text'], re.I)
            if not match:
                continue
            suffix = line['text'][match.end():].strip(' .:-')
            if suffix:
                return suffix
            others = [l for l in candidates if l is not line and l['x'] >= line['x']+line['width']-5
                      and (right_limit is None or l['x']+l['width'] < right_limit)
                      and not re.search(r'\b(contact|date|address|details)\b', l['text'], re.I)
                      and abs(l['y']+l['height']/2-line['y']-line['height']/2) < max(l['height'], line['height'])*.35]
            return text(sorted(others, key=lambda l: l['x']))
        return None

    for line in header:
        t = line['text']
        if re.search('measurement.*data.*sheet', t, re.I):
            result['documentType'] = t
        if re.fullmatch(r'\d{4,6}', t.strip()) and line['x'] > width*.65 and line['y'] > top-height*.12:
            result['referenceNumber'] = t.strip()
    result['customer']['name'] = labelled(r"client(?:['’]?s)?\s*name\s*[:.]?", header, width*.55)
    result['customer']['phone'] = labelled(r'contact\s*[:.]?', header)
    result['customer']['address'] = labelled(r'address\s*[:.]?', header, width*.55)
    result['date'] = labelled(r'\bdate\s*[:.]?', header)
    # Tolerate damaged printed labels only; never autocorrect the handwritten value.
    for field, label in (('name', 'clientsname'), ('phone', 'contact')):
        if result['customer'][field] is None:
            for line in header:
                words = line['text'].split(maxsplit=1)
                if len(words) == 2:
                    token = re.sub(r'[^a-z]', '', words[0].lower())
                    if (field != 'name' or len(token) >= 8) and difflib.SequenceMatcher(None, token, label).ratio() >= .7:
                        result['customer'][field] = words[1].strip()
                        result['uncertainFields'].append('customer.'+field)
                        break
    if result['customer']['address'] is None:
        labels = [l for l in header if re.search(r'\baddress\b', l['text'], re.I)]
        if labels:
            label = labels[0]
            below = [l for l in header if label['y']+label['height'] < l['y']+l['height']/2 < label['y']+height*.07
                     and l['x']+l['width'] < width*.55 and not re.search(r'details|date|contact', l['text'], re.I)]
            result['customer']['address'] = text(below)
    # A logo/name is often the large text at the top right of these forms.
    logo = [l for l in header if l['x'] > width*.5 and l['y'] < top*.6
            and len(re.findall(r'[A-Za-z]{2,}', l['text'])) >= 2
            and not re.search(r'contact|date|luxury|details', l['text'], re.I)]
    if logo:
        result['vendor']['name'] = max(logo, key=lambda l: l['height'])['text']
    footer = [line for line in lines if line['y'] > bottom]
    result['billTo'] = labelled(r'bill\s*to\s*[:.]?', footer, width*.5)
    for line in lines:
        t = line['text']
        if id(line) not in used:
            result['additionalFields'].append({'label': f'text@{line["x"]},{line["y"]}', 'value': t})
        if line['confidence'] < .8:
            result['uncertainFields'].append(f'ocrLines[{lines.index(line)}]')
        if line['y'] > bottom and re.search(r'exc|vat|install|terms|conditions', t, re.I):
            result['notes'].append(t)
        if re.search(r'exc\w*\s*vat', t, re.I): result['amounts']['taxIncluded'] = False
        if re.search(r'exc\w*\s*install|installation.*not included', t, re.I): result['amounts']['installationIncluded'] = False
        match = re.search(r'(€|EUR)\s*(\d+(?:[.,]\d{2})?)', t, re.I)
        if match and line['y'] > bottom and line['x'] > width*.65:
            result['amounts']['currency'] = 'EUR'
            result['amounts']['total'] = number(match[2])
        website = re.search(r'(?:www\.)?[a-z0-9-]+\.(?:com|mt|net|org)\b', t, re.I)
        if website: result['vendor']['website'] = website[0]
    for key in ('name', 'phone', 'address'):
        if result['customer'][key] is None: result['uncertainFields'].append('customer.'+key)
    if result['amounts']['total'] is None: result['uncertainFields'].append('amounts.total')
    if result['vendor']['name'] is None: result['uncertainFields'].append('vendor.name')
    return result


def extract(content):
    image = cv2.imdecode(np.frombuffer(base64.b64decode(content), dtype=np.uint8), cv2.IMREAD_COLOR)
    prediction = next(iter(engine().predict(image)))
    data = prediction.json
    if isinstance(data, str):
        import json
        data = json.loads(data)
    data = data.get('res', data)
    lines = []
    for text, score, polygon in zip(data['rec_texts'], data['rec_scores'], data['rec_polys']):
        if not text.strip(): continue
        points = np.array(polygon)
        x, y = points.min(axis=0)
        right, bottom = points.max(axis=0)
        lines.append({'text': text, 'confidence': round(float(score), 3), 'x': int(x), 'y': int(y),
                      'width': int(right-x), 'height': int(bottom-y)})
    lines.sort(key=lambda line: (line['y']//12, line['x']))
    rows = grid_rows(image)
    return parse(lines, rows, image.shape[1], image.shape[0], read_cells(image, rows, lines))
