# Crops each gump out of a screenshot run and tiles them four to a contact sheet for review.
#   python -I tools/gump-screenshots/sheets.py <shots-dir> <out-dir> [--scale 0.6]
# The scene opens every gump in the flat black area right of the game viewport, so the crop is that area
# trimmed to its non-black bounding box. Needs Pillow.
import argparse, glob, os
from PIL import Image, ImageDraw

p = argparse.ArgumentParser()
p.add_argument('shots')
p.add_argument('out')
p.add_argument('--scale', type=float, default=0.6)
p.add_argument('--left', type=int, default=925, help='screen x where the black area starts')
a = p.parse_args()

os.makedirs(a.out, exist_ok=True)
crops = []
for path in sorted(glob.glob(os.path.join(a.shots, '*_gpu_screen.png'))):
    im = Image.open(path).convert('RGB')
    im = im.crop((a.left, 40, im.width, im.height))
    bbox = im.point(lambda v: 255 if v > 24 else 0).convert('L').getbbox()
    crops.append((os.path.basename(path).replace('_gpu_screen.png', ''), im.crop(bbox) if bbox else im))

for start in range(0, len(crops), 4):
    group = [(name, im.resize((int(im.width * a.scale), int(im.height * a.scale)))) for name, im in crops[start:start + 4]]
    cell_w = max(im.width for _, im in group) + 10
    cell_h = max(im.height for _, im in group) + 30
    sheet = Image.new('RGB', (cell_w * 2, cell_h * 2), (40, 40, 60))
    draw = ImageDraw.Draw(sheet)
    for i, (name, im) in enumerate(group):
        x, y = (i % 2) * cell_w, (i // 2) * cell_h
        draw.text((x + 4, y + 4), name, fill=(255, 255, 0))
        sheet.paste(im, (x + 4, y + 22))
    path = os.path.join(a.out, f'sheet{start // 4 + 1}.png')
    sheet.save(path)
    print(path, [name for name, _ in group])
