#!/usr/bin/env python3
"""Generate the synthetic PDF test corpus plus manifest.json.

Usage:  python make_corpus.py [OUTPUT_DIR]        (default: ./out next to this file)
        python make_corpus.py OUT --only simple_text.pdf thousand_pages.pdf

Needs PyMuPDF and Pillow. All content is synthetic. Output is byte-identical
between runs with the same library versions, except for the encrypted files
(random salts/IVs); the manifest marks those "deterministic": false.

Page sizes in the manifest are in points *as displayed*: CropBox applied, then
/Rotate. Rects are [x0, y0, x1, y1]; raw boxes use PDF (bottom-left) coordinates.
"""
import argparse
import hashlib
import io
import json
import random
from pathlib import Path

import pymupdf
from PIL import Image, ImageDraw, ImageFont

SEED = 20240101
FIXED_DATE = "D:20240101000000Z"
A4 = (595, 842)
LETTER = (612, 792)
WORDS = ("amber birch cobalt delta ember fjord garnet harbor indigo juniper "
         "kelp linen marble nickel onyx pebble quartz russet slate timber "
         "umber velvet willow yarrow zinc").split()
BUILDERS = []


def corpus(name):
    def deco(fn):
        BUILDERS.append((name, fn))
        return fn
    return deco


def sentence(rng, n=11):
    return " ".join(rng.choice(WORDS) for _ in range(n)).capitalize() + "."


def finish(doc, path, title, **kw):
    doc.set_metadata({"title": title, "author": "Corpus Generator",
                      "producer": "make_corpus.py", "creator": "make_corpus.py",
                      "creationDate": FIXED_DATE, "modDate": FIXED_DATE})
    opts = dict(garbage=3, deflate=True, no_new_id=True)
    opts.update(kw)
    doc.save(str(path), **opts)
    doc.close()


def text_page(doc, rng, label, size=A4, lines=40):
    page = doc.new_page(width=size[0], height=size[1])
    page.insert_text((72, 60), label, fontsize=16, fontname="hebo")
    page.insert_text((72, 90), [sentence(rng) for _ in range(lines)],
                     fontsize=10, fontname="helv", lineheight=1.5)
    return page


def raw_contents(doc, page, data):
    """Replace the page content with a hand-written stream."""
    xref = doc.get_new_xref()
    doc.update_object(xref, "<<>>")
    doc.update_stream(xref, data)
    page.set_contents(xref)


# ---------------------------------------------------------------- text

@corpus("simple_text.pdf")
def simple_text(path):
    rng = random.Random(SEED)
    doc = pymupdf.open()
    for i in range(1, 6):
        text_page(doc, rng, f"Simple page {i} of 5")
    finish(doc, path, "Simple text")
    return {"page_count": 5, "page_sizes": [list(A4)] * 5,
            "text": {str(i): f"Simple page {i} of 5" for i in range(1, 6)},
            "metadata": {"title": "Simple text", "author": "Corpus Generator"}}


@corpus("thousand_pages.pdf")
def thousand_pages(path):
    rng = random.Random(SEED + 1)
    doc = pymupdf.open()
    for i in range(1, 1001):
        text_page(doc, rng, f"Marker PAGE-{i:04d}")
        if i == 777:
            doc[-1].insert_text((72, 780), "UNIQUENEEDLE777", fontsize=10)
    finish(doc, path, "Thousand pages")
    return {"page_count": 1000, "uniform_page_size": list(A4),
            "text": {str(i): f"Marker PAGE-{i:04d}" for i in (1, 2, 500, 777, 1000)},
            "search": [{"query": "UNIQUENEEDLE777", "hits": 1, "pages": [777]},
                       {"query": "Marker PAGE-", "hits": 1000}]}


@corpus("unicode_text.pdf")
def unicode_text(path):
    font = pymupdf.Font("cjk")
    samples = {
        "1": ["Latin: Žluťoučký kůň, naïve façade, 5 €",
              "Кириллица: Съешь ещё этих мягких булок",
              "Greek: Ξεσκεπάζω την ψυχοφθόρα"],
        "2": ["简体中文：测试文档", "日本語：文書のテスト", "한국어: 문서 시험"],
    }
    doc = pymupdf.open()
    for lines in samples.values():
        page = doc.new_page(width=A4[0], height=A4[1])
        tw = pymupdf.TextWriter(page.rect)
        for n, line in enumerate(lines):
            tw.append((72, 100 + 40 * n), line, font=font, fontsize=16)
        tw.write_text(page)
    page = doc.new_page(width=A4[0], height=A4[1])
    page.insert_text((72, 100), "未嵌入字体", fontsize=16, fontname="china-s")
    finish(doc, path, "Юникод 文档")
    return {"page_count": 3, "page_sizes": [list(A4)] * 3, "text": {**samples, "3": "未嵌入字体"},
            "metadata": {"title": "Юникод 文档"},
            "notes": "Pages 1-2 use an embedded font; page 3 uses a non-embedded CJK "
                     "font and exercises font substitution."}


# ---------------------------------------------------------------- images / vectors

def scan_image(rng, number, size, dpi, colour=False):
    w, h = size
    tile = Image.frombytes("L", (256, 256), bytes(236 + b % 20 for b in rng.randbytes(65536)))
    img = Image.new("L", size)
    for y in range(0, h, 256):
        for x in range(0, w, 256):
            img.paste(tile, (x, y))
    draw = ImageDraw.Draw(img)
    font = ImageFont.load_default(size=dpi // 7)
    draw.text((dpi, dpi // 2), f"Scanned sheet {number}", fill=20, font=font)
    for y in range(dpi, h - dpi, dpi // 4):
        draw.text((dpi, y), sentence(rng, 9), fill=rng.randint(20, 70), font=font)
    if colour:
        img = Image.merge("RGB", (img, img.point(lambda v: int(v * .96)), img.point(lambda v: int(v * .85))))
        ImageDraw.Draw(img).ellipse((w - 3 * dpi, h - 3 * dpi, w - dpi, h - dpi),
                                    outline=(180, 30, 30), width=12)
    buf = io.BytesIO()
    img.save(buf, "JPEG", quality=75, dpi=(dpi, dpi))
    return buf.getvalue()


@corpus("scan_images.pdf")
def scan_images(path):
    rng = random.Random(SEED + 2)
    doc = pymupdf.open()
    for i in range(1, 21):
        colour = i % 5 == 0
        dpi, size = (300, (2480, 3508)) if colour else (200, (1654, 2339))
        page = doc.new_page(width=A4[0], height=A4[1])
        page.insert_image(page.rect, stream=scan_image(rng, i, size, dpi, colour), keep_proportion=False)
    finish(doc, path, "Scan-like images")
    return {"page_count": 20, "page_sizes": [list(A4)] * 20, "extractable_text": False,
            "images_per_page": 1, "notes": "200 dpi grey JPEG; every fifth page 300 dpi RGB."}


@corpus("vector_heavy.pdf")
def vector_heavy(path):
    rng = random.Random(SEED + 3)
    ops = ["0.3 w"]
    for _ in range(60000):
        x, y = rng.uniform(20, 1170), rng.uniform(20, 820)
        c = [f"{rng.random():.2f}" for _ in range(3)]
        pts = " ".join(f"{v + rng.uniform(-25, 25):.1f}" for v in (x, y, x, y, x, y))
        ops.append(f"{' '.join(c)} RG {x:.1f} {y:.1f} m {pts} c S")
    doc = pymupdf.open()
    page = doc.new_page(width=1191, height=842)
    raw_contents(doc, page, "\n".join(ops).encode())
    finish(doc, path, "Vector heavy")
    return {"page_count": 1, "page_sizes": [[1191, 842]], "path_count": 60000}


# ---------------------------------------------------------------- geometry

@corpus("mixed_geometry.pdf")
def mixed_geometry(path):
    doc = pymupdf.open()
    # MediaBox, CropBox, Rotate
    specs = [
        ([0, 0, 595, 842], None, 0), ([0, 0, 595, 842], None, 90),
        ([0, 0, 595, 842], None, 180), ([0, 0, 595, 842], None, 270),
        ([0, 0, 612, 792], None, 0), ([0, 0, 842, 1191], None, 0),
        ([0, 0, 298, 420], None, 0), ([0, 0, 842, 595], None, 0),
        ([0, 0, 612, 792], [72, 100, 540, 700], 0),
        ([-100, -50, 512, 742], None, 0),
        ([200, 300, 812, 1092], [250, 400, 750, 1000], 90),
    ]
    pages, text = [], {}
    for n, (mb, cb, rot) in enumerate(specs, 1):
        box = cb or mb
        x0, y0, x1, y1 = box
        page = doc.new_page(width=mb[2] - mb[0], height=mb[3] - mb[1])
        page.insert_font(fontname="helv")
        label = f"Geometry {n} rotate {rot}"
        # Frame 5 pt inside the visible box; red square marks its unrotated lower-left.
        raw_contents(doc, page, (
            f"q 1 w {x0 + 5} {y0 + 5} {x1 - x0 - 10} {y1 - y0 - 10} re S "
            f"1 0 0 rg {x0 + 10} {y0 + 10} 20 20 re f Q "
            f"BT /helv 14 Tf {x0 + 40} {(y0 + y1) / 2} Td ({label}) Tj ET").encode())
        doc.xref_set_key(page.xref, "MediaBox", "[%s]" % " ".join(map(str, mb)))
        if cb:
            doc.xref_set_key(page.xref, "CropBox", "[%s]" % " ".join(map(str, cb)))
        doc.xref_set_key(page.xref, "Rotate", str(rot))
        w, h = x1 - x0, y1 - y0
        pages.append({"mediabox": mb, "cropbox": box, "rotate": rot,
                      "display_size": [h, w] if rot in (90, 270) else [w, h]})
        text[str(n)] = label
    finish(doc, path, "Mixed geometry")
    return {"page_count": len(specs), "page_sizes": [p["display_size"] for p in pages],
            "page_boxes": pages, "text": text}


@corpus("big_dimensions.pdf")
def big_dimensions(path):
    sizes = [(2384, 3370), (14400, 14400), (14400, 200)]
    doc = pymupdf.open()
    for n, (w, h) in enumerate(sizes, 1):
        page = doc.new_page(width=w, height=h)
        fs = min(w, h) / 12
        page.draw_rect(pymupdf.Rect(10, 10, w - 10, h - 10), color=(0, 0, 1), width=fs / 10)
        page.insert_text((w * .05, h * .5), f"Big sheet {n}", fontsize=fs)
    finish(doc, path, "Big dimensions")
    return {"page_count": 3, "page_sizes": [list(s) for s in sizes],
            "text": {str(n): f"Big sheet {n}" for n in (1, 2, 3)},
            "notes": "A0, the 200 x 200 inch limit, and an extreme banner. Rendering must "
                     "not allocate a full-page bitmap at high zoom."}


# ---------------------------------------------------------------- navigation

@corpus("bookmarks_nested.pdf")
def bookmarks_nested(path):
    rng = random.Random(SEED + 4)
    doc = pymupdf.open()
    toc = []
    for i in range(1, 13):
        text_page(doc, rng, f"Outline target {i}")
    page = 1
    for c in range(1, 4):
        toc.append([1, f"Chapter {c}", page])
        for s in range(1, 3):
            toc.append([2, f"Section {c}.{s}", page])
            toc.append([3, f"Topic {c}.{s}.1", page + 1])
            toc.append([4, f"Detail {c}.{s}.1.a", page + 1])
            page += 2
    toc.append([1, "Приложение 附录", 12])
    doc.set_toc(toc, collapse=2)
    finish(doc, path, "Nested bookmarks")
    return {"page_count": 12, "bookmark_count": len(toc), "bookmark_max_depth": 4,
            "bookmarks": [{"level": a, "title": b, "page": c} for a, b, c in toc]}


@corpus("links.pdf")
def links(path):
    rng = random.Random(SEED + 5)
    doc = pymupdf.open()
    for i in range(1, 4):
        text_page(doc, rng, f"Links page {i}", lines=3)
    R = pymupdf.Rect
    items = [
        (0, {"kind": pymupdf.LINK_GOTO, "from": R(72, 200, 300, 220), "page": 2,
             "to": pymupdf.Point(72, 60)}, "Go to page 3"),
        (0, {"kind": pymupdf.LINK_URI, "from": R(72, 240, 300, 260),
             "uri": "https://example.com/corpus"}, "External web link"),
        (0, {"kind": pymupdf.LINK_URI, "from": R(72, 280, 300, 300),
             "uri": "mailto:nobody@example.com"}, "Mail link"),
        (0, {"kind": pymupdf.LINK_LAUNCH, "from": R(72, 320, 300, 340),
             "file": "does-not-exist.exe"}, "Launch action: must be blocked"),
        (2, {"kind": pymupdf.LINK_GOTO, "from": R(72, 200, 300, 220), "page": 0,
             "to": pymupdf.Point(0, 0)}, "Back to page 1"),
    ]
    for pno, link, label in items:
        r = link["from"]
        doc[pno].insert_text((r.x0, r.y1 - 5), label, color=(0, 0, 1))
        doc[pno].insert_link(link)
    finish(doc, path, "Links")
    return {"page_count": 3, "link_count": 5, "links": [
        {"page": 1, "type": "goto", "target_page": 3},
        {"page": 1, "type": "uri", "uri": "https://example.com/corpus"},
        {"page": 1, "type": "uri", "uri": "mailto:nobody@example.com"},
        {"page": 1, "type": "launch", "file": "does-not-exist.exe"},
        {"page": 3, "type": "goto", "target_page": 1}]}


@corpus("attachments.pdf")
def attachments(path):
    rng = random.Random(SEED + 6)
    doc = pymupdf.open()
    page = text_page(doc, rng, "Document with attachments", lines=3)
    # Name-tree keys must be sorted; the UTF-16 one (FE FF ...) sorts last.
    files = {"blob.bin": rng.randbytes(4096), "notes.txt": b"Synthetic attachment.\n",
             "данные.csv": b"a,b\n1,2\n"}
    for name, data in files.items():
        doc.embfile_add(name, data, filename=name, ufilename=name, desc=f"Test {name}")
    # Fixed dates keep the output deterministic.
    for x in range(1, doc.xref_length()):
        if doc.xref_get_key(x, "Params")[0] == "dict":
            for k in ("CreationDate", "ModDate"):
                doc.xref_set_key(x, f"Params/{k}", f"({FIXED_DATE})")
    annot = page.add_file_annot((300, 300), b"Annotation payload", "pinned.txt")
    fix_annots(doc, page)
    finish(doc, path, "Attachments")
    return {"page_count": 1, "attachments": [
        {"name": n, "size": len(d), "sha256": hashlib.sha256(d).hexdigest()}
        for n, d in files.items()], "file_annotations": ["pinned.txt"]}


# ---------------------------------------------------------------- annotations / forms

def fix_annots(doc, page):
    for n, annot in enumerate(page.annots(), 1):
        for key in ("CreationDate", "M"):
            doc.xref_set_key(annot.xref, key, f"({FIXED_DATE})")
        doc.xref_set_key(annot.xref, "NM", f"(annot-{page.number}-{n})")


@corpus("annotations.pdf")
def annotations(path):
    rng = random.Random(SEED + 7)
    doc = pymupdf.open()
    page = text_page(doc, rng, "Annotation showcase", lines=12)
    R, P = pymupdf.Rect, pymupdf.Point
    lines = [w for w in page.get_text("blocks")][-1]
    x0, y0 = lines[0], lines[1]
    band = lambda n: R(x0, y0 + n * 15, x0 + 250, y0 + n * 15 + 13)
    made = [
        page.add_highlight_annot(band(0)), page.add_underline_annot(band(2)),
        page.add_strikeout_annot(band(4)), page.add_squiggly_annot(band(6)),
        page.add_text_annot((500, 100), "Sticky note body"),
        page.add_freetext_annot(R(72, 320, 260, 350), "Free text body", fontsize=12),
        page.add_line_annot(P(72, 380), P(250, 420)),
        page.add_rect_annot(R(280, 320, 380, 370)),
        page.add_circle_annot(R(400, 320, 500, 370)),
        page.add_polygon_annot([(300, 400), (380, 400), (340, 450)]),
        page.add_polyline_annot([(400, 400), (440, 440), (480, 400), (520, 440)]),
        page.add_ink_annot([[(72, 480), (100, 500), (130, 470), (160, 500), (200, 480)]]),
        page.add_stamp_annot(R(280, 480, 460, 530), stamp=0),
        page.add_caret_annot((480, 480)),
        page.add_file_annot((520, 480), b"payload", "annot.txt"),
    ]
    types = []
    for a in made:
        kind = a.type[1]
        types.append(kind)
        a.set_info(title="Reviewer", content=a.info["content"] or f"{kind} comment")
        a.update()
    fix_annots(doc, page)  # before new_page(), which invalidates `page`
    page2 = text_page(doc, rng, "Redaction marked, not applied", lines=2)
    page2.add_redact_annot(R(72, 85, 300, 100))
    types.append("Redact")
    fix_annots(doc, page2)
    finish(doc, path, "Annotations")
    return {"page_count": 2, "annotation_count": len(types), "annotation_types": types,
            "annotation_author": "Reviewer"}


@corpus("acroform.pdf")
def acroform(path):
    doc = pymupdf.open()
    page = doc.new_page(width=A4[0], height=A4[1])
    page.insert_text((72, 60), "Synthetic form", fontsize=16)
    R = pymupdf.Rect
    specs = [
        ("full_name", "Text", R(200, 90, 450, 112), "Sample Value", {}),
        ("comments", "Text", R(200, 130, 450, 200), "Line one\nLine two",
         {"field_flags": pymupdf.PDF_TX_FIELD_IS_MULTILINE}),
        ("subscribe", "CheckBox", R(200, 220, 216, 236), True, {}),
        ("terms", "CheckBox", R(200, 250, 216, 266), False, {}),
        ("colour", "ComboBox", R(200, 330, 350, 352), "Green",
         {"choice_values": ["Red", "Green", "Blue"]}),
        ("fruit", "ListBox", R(200, 370, 350, 430), "Pear",
         {"choice_values": ["Apple", "Pear", "Plum", "Quince"]}),
    ]
    fields = []
    for name, kind, rect, value, extra in specs:
        page.insert_text((72, rect.y0 + 13), name)
        w = pymupdf.Widget()
        w.field_name, w.rect, w.field_value = name, rect, value
        w.field_type = getattr(pymupdf, "PDF_WIDGET_TYPE_" + kind.upper())
        w.border_color, w.border_width, w.text_fontsize = (0, 0, 0), 1, 11
        for k, v in extra.items():
            setattr(w, k, v)
        page.add_widget(w)
        f = {"name": name, "type": kind, "value": value}
        if "choice_values" in extra:
            f["options"] = extra["choice_values"]
        if name == "comments":
            f["multiline"] = True
        fields.append(f)

    # Radio group as one parent field with three kids (PyMuPDF cannot group them).
    def form_xobject(ops):
        x = doc.get_new_xref()
        doc.update_object(x, "<</Type/XObject/Subtype/Form/BBox[0 0 16 16]/Resources<<>>>>")
        doc.update_stream(x, ops)
        return x
    page.insert_text((72, 303), "size")
    off = form_xobject(b"1 w 1 1 14 14 re S")
    on = form_xobject(b"1 w 1 1 14 14 re S 4 4 8 8 re f")
    parent = doc.get_new_xref()
    kids = []
    for i, opt in enumerate(("Small", "Medium", "Large")):
        x = 200 + 80 * i
        page.insert_text((x + 20, 303), opt)
        kid = doc.get_new_xref()
        state = opt if opt == "Medium" else "Off"
        y = A4[1] - 306
        doc.update_object(kid, f"<</Type/Annot/Subtype/Widget/F 4/Parent {parent} 0 R/P {page.xref} 0 R"
                               f"/Rect[{x} {y} {x + 16} {y + 16}]/AS/{state}/MK<</CA(l)>>"
                               f"/AP<</N<</{opt} {on} 0 R/Off {off} 0 R>>>>>>")
        kids.append(f"{kid} 0 R")
    doc.update_object(parent, "<</FT/Btn/Ff 49152/T(size)/V/Medium/Kids[%s]>>" % " ".join(kids))
    kind, annots = doc.xref_get_key(page.xref, "Annots")
    assert kind == "array", kind
    doc.xref_set_key(page.xref, "Annots", annots[:-1] + " " + " ".join(kids) + "]")
    cat = doc.pdf_catalog()
    kind, val = doc.xref_get_key(cat, "AcroForm")
    owner, key = (int(val.split()[0]), "Fields") if kind == "xref" else (cat, "AcroForm/Fields")
    kind, arr = doc.xref_get_key(owner, key)
    if kind == "xref":
        arr = doc.xref_object(int(arr.split()[0]), compressed=True)
    doc.xref_set_key(owner, key, arr.rstrip()[:-1] + f" {parent} 0 R]")
    fields.append({"name": "size", "type": "RadioButton", "value": "Medium",
                   "options": ["Small", "Medium", "Large"]})
    finish(doc, path, "AcroForm")
    return {"page_count": 1, "field_count": 7, "widget_count": 9, "fields": fields}


# ---------------------------------------------------------------- security / structure

def encrypted(path, label, user, owner, perms, method):
    rng = random.Random(SEED + 8)
    doc = pymupdf.open()
    for i in (1, 2):
        text_page(doc, rng, f"{label} page {i}")
    finish(doc, path, label, encryption=method, user_pw=user, owner_pw=owner, permissions=perms)
    return {"page_count": 2, "encrypted": True, "deterministic": False,
            "owner_password": owner, "text": {"1": f"{label} page 1"}}


@corpus("encrypted_user_aes256.pdf")
def encrypted_user(path):
    f = encrypted(path, "User locked", "user-pässword", "owner-secret",
                  pymupdf.PDF_PERM_PRINT | pymupdf.PDF_PERM_COPY, pymupdf.PDF_ENCRYPT_AES_256)
    return {**f, "needs_password": True, "user_password": "user-pässword",
            "wrong_password": "nope", "algorithm": "AES-256",
            "permissions": {"print": True, "copy": True, "modify": False, "annotate": False}}


@corpus("encrypted_user_rc4.pdf")
def encrypted_rc4(path):
    f = encrypted(path, "Legacy locked", "legacy", "owner-secret", -1, pymupdf.PDF_ENCRYPT_RC4_128)
    return {**f, "needs_password": True, "user_password": "legacy", "algorithm": "RC4-128"}


@corpus("encrypted_owner_only.pdf")
def encrypted_owner(path):
    f = encrypted(path, "Owner restricted", "", "owner-secret",
                  pymupdf.PDF_PERM_ACCESSIBILITY, pymupdf.PDF_ENCRYPT_AES_128)
    return {**f, "needs_password": False, "user_password": "", "algorithm": "AES-128",
            "permissions": {"print": False, "copy": False, "modify": False, "annotate": False}}


@corpus("object_streams.pdf")
def object_streams(path):
    rng = random.Random(SEED + 9)
    doc = pymupdf.open()
    for i in range(1, 51):
        text_page(doc, rng, f"Compressed page {i}")
    finish(doc, path, "Object streams", use_objstms=1)
    data = path.read_bytes()
    assert b"/ObjStm" in data and b"/XRef" in data and b"\ntrailer" not in data
    return {"page_count": 50, "xref_stream": True, "object_streams": True,
            "text": {"50": "Compressed page 50"}}


def simple_bytes(path):
    tmp = path.with_suffix(".tmp")
    simple_text(tmp)
    data = tmp.read_bytes()
    tmp.unlink()
    return data


@corpus("damaged_truncated.pdf")
def damaged_truncated(path):
    data = simple_bytes(path)
    path.write_bytes(data[:len(data) * 6 // 10])
    return {"valid": False, "damage": "last 40% missing",
            "expected": "no crash; clear error or partial recovery"}


@corpus("damaged_startxref.pdf")
def damaged_startxref(path):
    data = simple_bytes(path)
    i = data.rindex(b"startxref")
    path.write_bytes(data[:i] + b"startxref\n99999999\n%%EOF\n")
    return {"valid": False, "damage": "startxref points past EOF", "recoverable": True, "page_count": 5,
            "expected": "opens through xref rebuild"}


def tiny_pdf(objs):
    out, offs = b"%PDF-1.7\n", []
    for n, o in enumerate(objs, 1):
        offs.append(len(out))
        out += b"%d 0 obj\n%s\nendobj\n" % (n, o)
    x = len(out)
    out += b"xref\n0 %d\n0000000000 65535 f \n" % (len(objs) + 1)
    out += b"".join(b"%010d 00000 n \n" % o for o in offs)
    return out + b"trailer\n<</Size %d/Root 1 0 R>>\nstartxref\n%d\n%%%%EOF\n" % (len(objs) + 1, x)


@corpus("damaged_page_tree_loop.pdf")
def damaged_loop(path):
    path.write_bytes(tiny_pdf([
        b"<</Type/Catalog/Pages 2 0 R>>",
        b"<</Type/Pages/Count 100000/Kids[3 0 R 2 0 R]>>",
        b"<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 200]>>"]))
    return {"valid": False, "damage": "page tree refers to itself and claims 100000 pages",
            "expected": "no hang, no stack overflow, bounded memory"}


@corpus("zero_byte.pdf")
def zero_byte(path):
    path.write_bytes(b"")
    return {"valid": False, "damage": "empty file", "expected": "clear error"}


@corpus("not_a_pdf.pdf")
def not_a_pdf(path):
    buf = io.BytesIO()
    Image.new("RGB", (64, 64), (10, 120, 200)).save(buf, "PNG")
    path.write_bytes(buf.getvalue())
    return {"valid": False, "damage": "PNG image renamed to .pdf", "expected": "clear error"}


# ---------------------------------------------------------------- driver

def verify(path, facts):
    """Check the declared facts by reading the file back."""
    if not facts["valid"]:
        return
    doc = pymupdf.open(str(path))
    if facts.get("encrypted"):
        assert bool(doc.needs_pass) == facts["needs_password"]
        if doc.needs_pass:
            assert not doc.authenticate("nope")
            assert doc.authenticate(facts["user_password"])
    assert doc.page_count == facts["page_count"]
    for n, size in enumerate(facts.get("page_sizes", [])):
        r = doc[n].rect
        assert abs(r.width - size[0]) < .1 and abs(r.height - size[1]) < .1, (n + 1, r, size)
    for n, want in facts.get("text", {}).items():
        got = doc[int(n) - 1].get_text()
        for snippet in [want] if isinstance(want, str) else want:
            assert snippet in got, (path.name, n, snippet, got[:200])
    for s in facts.get("search", []):
        assert sum(len(p.search_for(s["query"])) for p in doc) == s["hits"], s
    if "bookmarks" in facts:
        assert [[b["level"], b["title"], b["page"]] for b in facts["bookmarks"]] == doc.get_toc()
    if "links" in facts:
        assert sum(len(p.get_links()) for p in doc) == facts["link_count"]
    if "attachments" in facts:
        # PyMuPDF returns non-ASCII names as UTF-8 bytes read as Latin-1.
        names = [n.encode("latin-1").decode("utf-8") for n in doc.embfile_names()]
        assert names == [a["name"] for a in facts["attachments"]], names
    if "annotation_types" in facts:
        assert [a.type[1] for p in doc for a in p.annots()] == facts["annotation_types"]
    if "fields" in facts:
        widgets = list(doc[0].widgets())
        assert len(widgets) == facts["widget_count"]
        assert {w.field_name for w in widgets} == {f["name"] for f in facts["fields"]}
    doc.close()


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("out", nargs="?", type=Path, default=Path(__file__).resolve().parent / "out")
    ap.add_argument("--only", nargs="+", metavar="NAME", help="generate just these files (no manifest)")
    args = ap.parse_args()
    args.out.mkdir(parents=True, exist_ok=True)
    entries = {}
    for name, fn in BUILDERS:
        if args.only and name not in args.only:
            continue
        path = args.out / name
        facts = {"valid": True, "deterministic": True, **fn(path)}
        verify(path, facts)
        data = path.read_bytes()
        facts["bytes"] = len(data)
        if facts["deterministic"]:
            facts["sha256"] = hashlib.sha256(data).hexdigest()
        entries[name] = facts
        print(f"{name:32}{len(data):>12,} bytes", flush=True)
    if not args.only:
        manifest = {"schema": 1, "generator": f"PyMuPDF {pymupdf.__version__}", "page_numbers": "1-based",
                    "units": "points", "files": entries}
        (args.out / "manifest.json").write_text(
            json.dumps(manifest, ensure_ascii=False, indent=1) + "\n", encoding="utf-8")


if __name__ == "__main__":
    main()
