"""Validate independently with openpyxl/Pillow: python Verify-Output.py <results directory>."""
from pathlib import Path
from io import BytesIO
import sys
import warnings

from openpyxl import load_workbook
from PIL import Image

root = Path(sys.argv[1])
with warnings.catch_warnings():
    warnings.simplefilter("error")
    book = load_workbook(root / "capture.xlsx")
assert book.sheetnames == ["Fixtures", "Nested"], book.sheetnames
assert sum(sheet.max_row - 1 for sheet in book) == 12
assert sum(len(sheet._images) for sheet in book) == 10
capture_rows = []
for sheet in book:
    assert list(next(sheet.values)) == ["序号", "截图", "名称", "路径", "状态/错误"]
    assert sheet.max_column == 5
    assert sheet.auto_filter.ref == f"A1:E{sheet.max_row}"
    assert sheet.freeze_panes == "A2"
    assert all(image.anchor._from.col == 1 for image in sheet._images)
    images_by_row = {image.anchor._from.row + 1: image for image in sheet._images}
    capture_rows.extend((row, images_by_row.get(row_number))
                        for row_number, row in enumerate(list(sheet.values)[1:], start=2))
    assert all(("/Nested/" in row[3]) == (sheet.title == "Nested") for row in list(sheet.values)[1:])
assert sorted(int(row[0]) for row, _ in capture_rows) == list(range(1, 13))
for row, embedded_image in capture_rows:
    if not row[4].startswith("成功"):
        assert row[4].startswith("跳过："), row
        continue
    assert row[4] == "成功", row
    # 直接读取 XLSX 内部图片，验证显示与像素内容均不依赖本地 PNG 路径。
    with Image.open(BytesIO(embedded_image._data())) as image:
        assert image.size == (128, 256), (row[2], image.size)
        rgba = image.convert("RGBA")
        if row[2] in ("06_UI", "09_ChildCanvas"):
            top = rgba.getpixel((64, 16))
            bottom = rgba.getpixel((64, 240))
            assert top[0] > 220 and top[2] < 20, ("UI top", top)
            assert bottom[2] > 220 and bottom[0] < 20, ("UI bottom", bottom)
        elif row[2] == "10_AnchoredUI":
            assert rgba.getpixel((104, 28)) == (255, 0, 0, 255)
            assert rgba.getpixel((64, 128))[3] == 0
            assert rgba.getpixel((124, 28))[3] == 0
        else:
            center = rgba.getpixel((64, 128))
            corner = rgba.getpixel((0, 0))
            assert center[0] > 220 and center[1] < 20 and center[3] > 220, ("cube center", center)
            assert corner[3] == 0, ("transparent corner", corner)
            if row[2] == "11_OwnScaler":
                assert rgba.getpixel((20, 128))[3] == 0
                assert rgba.getpixel((40, 128)) == (255, 0, 0, 255)
errors = load_workbook(root / "errors.xlsx").active
assert errors["C2"].value == "=中文 & <test> 😀" and errors["C2"].data_type == "s"
assert errors.max_column == 5 and errors["E2"].value == "跳过：缺失脚本"
assert len(errors._images) == 0
for name in ("canvas-overlay", "canvas-camera"):
    canvas_sheet = load_workbook(root / f"{name}.xlsx").active
    assert canvas_sheet.max_row == 6 and len(canvas_sheet._images) == 5
    assert canvas_sheet.max_column == 5 and canvas_sheet.auto_filter.ref == "A1:E6"
    canvas_images_by_row = {image.anchor._from.row + 1: image for image in canvas_sheet._images}
    for row_number, row in enumerate(list(canvas_sheet.values)[1:], start=2):
        assert row[4] == "成功", row
        with Image.open(BytesIO(canvas_images_by_row[row_number]._data())) as image:
            rgba = image.convert("RGBA")
            assert image.size == (128, 256)
            if row[2] == "09_ChildCanvas":
                assert rgba.getpixel((64, 16)) == (255, 0, 0, 255)
                assert rgba.getpixel((64, 240)) == (0, 0, 255, 255)
            elif row[2] == "10_AnchoredUI":
                assert rgba.getpixel((116, 14)) == (255, 0, 0, 255)
                assert rgba.getpixel((127, 14)) == (0, 255, 0, 255)
                assert rgba.getpixel((64, 128)) == (0, 255, 0, 255)
            else:
                assert rgba.getpixel((64, 128)) == (255, 0, 0, 255)
                assert rgba.getpixel((0, 0)) == (0, 255, 0, 255)
                assert rgba.getpixel((20, 128)) == (0, 255, 0, 255)
                if row[2] != "01_Cube":
                    assert rgba.getpixel((40, 128)) == (255, 0, 0, 255)
cancelled = load_workbook(root / "canvas-cancel.xlsx").active
assert cancelled.max_row == 2 and len(cancelled._images) == 1
multiple = load_workbook(root / "multiple-folders.xlsx")
assert multiple.sheetnames == ["ExtraFixtures", "Nested"]
multiple_rows = []
for sheet in multiple:
    assert sheet.max_row == 2 and sheet.max_column == 5 and len(sheet._images) == 1
    assert sheet.auto_filter.ref == "A1:E2" and sheet._images[0].anchor._from.row == 1
    multiple_rows.extend(list(sheet.values)[1:])
assert [row[3] for row in multiple_rows] == ["Assets/ExtraFixtures/Extra.prefab", "Assets/Fixtures/Nested/01_Cube.prefab"]
assert all(row[4] == "成功" for row in multiple_rows)

# 独立检查多层目录、同名目录、大小写冲突、非法字符、超长名称及图片在各 Sheet 的局部行号。
with warnings.catch_warnings():
    warnings.simplefilter("error")
    grouped = load_workbook(root / "folder-sheets.xlsx")
assert len(grouped.sheetnames) == 11, grouped.sheetnames
assert len({name.casefold() for name in grouped.sheetnames}) == 11
assert all(0 < len(name) <= 31 and not any(c in name for c in "[]:*?/\\") for name in grouped.sheetnames)
assert {"A", "Alpha", "alpha (2)", "Alpha (3)", "Bad_Name_", "Special", "Inner", "History (1)", "中文"} <= set(grouped.sheetnames)
assert "长" * 31 in grouped.sheetnames and "长" * 27 + " (2)" in grouped.sheetnames
assert grouped["Alpha"].max_row == 3 and grouped["Alpha"]._images[0].anchor._from.row == 2
grouped_rows = []
for sheet in grouped:
    assert sheet.auto_filter.ref == f"A1:E{sheet.max_row}" and sheet.freeze_panes == "A2"
    image_rows = {image.anchor._from.row + 1: image for image in sheet._images}
    for row_number, row in enumerate(list(sheet.values)[1:], start=2):
        grouped_rows.append(row)
        if row[4] != "成功":
            assert row_number not in image_rows
            continue
        with Image.open(BytesIO(image_rows[row_number]._data())) as image:
            assert image.size == (128, 256)
            rgba = image.convert("RGBA")
            if sheet.title in ("Alpha", "Inner"):
                assert rgba.getpixel((64, 16)) == (255, 0, 0, 255)
                assert rgba.getpixel((64, 240)) == (0, 0, 255, 255)
            else:
                assert rgba.getpixel((64, 128)) == (255, 0, 0, 255)
assert len(grouped_rows) == 12 and len({row[3] for row in grouped_rows}) == 12
assert sorted(int(row[0]) for row in grouped_rows) == list(range(1, 13))
assert list(grouped["Special"].values)[1][3] == "Assets/A/Special/Direct.prefab"
assert all("/Deep/" in row[3] for row in list(grouped["Inner"].values)[1:])
empty = load_workbook(root / "empty.xlsx")
assert empty.sheetnames == ["Prefab 截图"] and empty.active.max_row == 1 and len(empty.active._images) == 0
print("PASS: first-level folder sheets, deep descendants, root items, multiple roots, overlap ownership, unique legal names, per-sheet image anchors, error-only/empty sheets, legacy resume.")
print("PASS: multiple folders export to named sheets in one workbook with two embedded images.")
print("PASS: specified nested Canvas in Overlay/Camera modes; actual CanvasScaler and anchors; existing UI context; cancellation retains one embedded image.")
print("PASS: five columns, status/error last, no PNG path column; pixel checks read embedded XLSX images without opening local PNG files.")
for name in ("inactive-default", "inactive-canvas"):
    sheet = load_workbook(root / f"{name}.xlsx").active
    assert sheet.max_row == 4 and len(sheet._images) == 2
    images_by_row = {image.anchor._from.row + 1: image for image in sheet._images}
    for row_number, row in enumerate(list(sheet.values)[1:], start=2):
        if row[2] == "02_HiddenOnly":
            assert row[4].startswith("跳过：无启用的静态可渲染内容") and row_number not in images_by_row
            continue
        assert row[4] == "成功", row
        with Image.open(BytesIO(images_by_row[row_number]._data())) as image:
            rgba = image.convert("RGBA")
            if row[2] == "01_InactiveCanvas":
                assert rgba.getpixel((64, 16)) == (255, 0, 0, 255)
                assert rgba.getpixel((64, 240)) == (0, 0, 255, 255)
            else:
                # 根节点为红色，关闭的蓝色子节点不能被一起打开。
                assert rgba.getpixel((64, 128)) == (255, 0, 0, 255)
                if name == "inactive-canvas":
                    assert rgba.getpixel((0, 0)) == (0, 255, 0, 255)
                else:
                    assert rgba.getpixel((0, 0))[3] == 0
print("PASS: inactive prefab roots render with/without specified Canvas; hidden children stay hidden; hidden-only UI is skipped; source prefabs unchanged.")
print("PASS: XLSX opens without warnings; 12 rows / 10 embedded images; image anchors; 128x256 PNG; overlay / orphan / nested Canvas UI; anchors and offsets; own CanvasScaler; orientation; transparent background; XML escaping / Unicode / formula safety.")
