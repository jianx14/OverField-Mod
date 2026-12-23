"""Render recorded production IMGUI calls as a labelled offline layout preview.

Pillow approximates font layout and Unity's nine-slice rendering. This is not a
Unity screenshot and does not validate the live renderer or Windows mouse input.
Run the DoudizhuUIVerification fixture to regenerate the draw export first.
"""
import argparse
import base64
import json
from functools import lru_cache
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

ROOT = Path(__file__).resolve().parent.parent
SOURCE = ROOT / 'tools/DoudizhuUIVerification/playing-draw.json'
TARGET = ROOT / 'artifacts/ddz140-ui-preview.png'


@lru_cache(maxsize=64)
def font(size, bold=False):
    name = 'msyhbd.ttc' if bold else 'msyh.ttc'
    return ImageFont.truetype(str(Path('C:/Windows/Fonts') / name), max(1, size))


def background(texture, size, border):
    width, height = size
    if not border or not any(border):
        return texture.resize(size, Image.Resampling.BILINEAR)
    left, right, top, bottom = map(int, border)
    tw, th = texture.size
    left, right = min(left, width // 2), min(right, width // 2)
    top, bottom = min(top, height // 2), min(bottom, height // 2)
    sx, sy = [0, left, tw - right, tw], [0, top, th - bottom, th]
    dx, dy = [0, left, width - right, width], [0, top, height - bottom, height]
    result = Image.new('RGBA', size)
    for row in range(3):
        for col in range(3):
            w, h = dx[col + 1] - dx[col], dy[row + 1] - dy[row]
            if w > 0 and h > 0:
                tile = texture.crop((sx[col], sy[row], sx[col + 1], sy[row + 1]))
                result.paste(tile.resize((w, h), Image.Resampling.BILINEAR), (dx[col], dy[row]))
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--source', type=Path, default=SOURCE)
    parser.add_argument('--target', type=Path, default=TARGET)
    args = parser.parse_args()
    data = json.loads(args.source.read_text(encoding='utf-8-sig'))
    width, height = data['width'], data['height']
    canvas = Image.new('RGBA', (width, height + 62), (12, 25, 32, 255))
    textures = [Image.frombytes('RGBA', (t['width'], t['height']),
                base64.b64decode(t['rgba'])).transpose(Image.Transpose.FLIP_TOP_BOTTOM)
                for t in data['textures']]
    for call in data['calls']:
        x, y, w, h = map(round, call['rect'])
        if w <= 0 or h <= 0:
            continue
        if call['texture'] >= 0:
            tile = background(textures[call['texture']], (w, h), call['border'])
            canvas.alpha_composite(tile, (x, y))
        if not call['text'] or not call['fontSize']:
            continue
        layer = Image.new('RGBA', (w, h))
        draw = ImageDraw.Draw(layer)
        face = font(call['fontSize'], call['bold'])
        color = tuple(round(v * 255) for v in call['color'])
        align = call['align'] or 'MiddleLeft'
        if align == 'MiddleCenter':
            point, anchor = (w / 2, h / 2), 'mm'
        elif align == 'MiddleRight':
            point, anchor = (w, h / 2), 'rm'
        elif align == 'UpperCenter':
            point, anchor = (w / 2, 0), 'mt'
        else:
            point, anchor = (0, h / 2), 'lm'
        draw.text(point, call['text'], font=face, fill=color, anchor=anchor,
                  spacing=0, align='center')
        canvas.alpha_composite(layer, (x, y))
    draw = ImageDraw.Draw(canvas)
    draw.line((28, height + 3, width - 28, height + 3), fill=(60, 84, 86), width=1)
    draw.text((width // 2, height + 30),
              '布局预览 · 非 Unity 实机截图 · 真实头像需游戏内加载' if data.get('avatarResources') else
              '布局预览 · 按新版绘图指令生成，非 Unity 实机截图',
              fill=(175, 194, 193), font=font(18), anchor='mm')
    args.target.parent.mkdir(parents=True, exist_ok=True)
    canvas.convert('RGB').save(args.target)
    print(args.target)


if __name__ == '__main__':
    main()
