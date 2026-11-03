"""Rasterize hand-authored branding SVGs; create ICOs, local previews and hashes.
No downloads, application integration or Shell operations.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import struct
import subprocess
import xml.etree.ElementTree as ET

from PIL import Image, ImageDraw, ImageFont, __version__ as pillow_version

ROOT = Path(__file__).resolve().parents[1]
BRANDING = ROOT / 'assets' / 'branding'
CANDIDATES = ('a-lanes', 'b-chevron', 'c-stack')
CHANNELS = ('stable', 'dev')
PREVIEW_SIZES = (16, 32, 64, 256, 1024)
ICO_SIZES = (16, 20, 24, 32, 40, 48, 64, 128, 256)
RECOMMENDED = 'a-lanes'
ACCENTS = {'stable': '#63B3FF', 'dev': '#FFB15B'}


def sha256(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def write_manifest():
    # A checksum file cannot contain its own checksum.
    paths = [p for p in BRANDING.rglob('*') if p.is_file() and p.name != 'SHA256SUMS.txt']
    paths += [Path(__file__).resolve(), ROOT / 'docs' / 'branding' / 'icon-design.md']
    lines = [f'{sha256(p)}  {p.relative_to(ROOT).as_posix()}' for p in sorted(paths)]
    (BRANDING / 'SHA256SUMS.txt').write_text('\n'.join(lines) + '\n', encoding='utf-8')
    return len(paths)


def check_sources():
    for candidate in CANDIDATES:
        normalized = []
        for channel in CHANNELS:
            path = BRANDING / 'candidates' / f'icon-{channel}-{candidate}.svg'
            source = path.read_text(encoding='utf-8')
            tree = ET.fromstring(source)
            assert tree.attrib['viewBox'] == '0 0 64 64'
            for element in tree.iter():
                assert element.tag.split('}')[-1] in {'svg', 'rect', 'path'}
                assert set(element.attrib) <= {'width', 'height', 'viewBox', 'x', 'y', 'rx', 'fill',
                    'stroke', 'stroke-width', 'stroke-linecap', 'stroke-linejoin', 'd'}
                assert all('url(' not in value.lower() and '://' not in value for value in element.attrib.values())
            normalized.append(source.replace(ACCENTS[channel], 'ACCENT'))
        assert normalized[0] == normalized[1], f'Channel geometry differs: {candidate}'


def make_ico(channel):
    folder = BRANDING / 'final'
    frames = [(folder / f'icon-{channel}-{size}.png').read_bytes() for size in ICO_SIZES]
    offset = 6 + 16 * len(frames)
    entries = []
    for size, frame in zip(ICO_SIZES, frames):
        entries.append(struct.pack('<BBBBHHII', size % 256, size % 256, 0, 0, 1, 32, len(frame), offset))
        offset += len(frame)
    path = folder / f'icon-{channel}.ico'
    path.write_bytes(struct.pack('<HHH', 0, 1, len(frames)) + b''.join(entries) + b''.join(frames))
    # Independent PNG/frame decoding through Pillow's ICO reader.
    with Image.open(path) as icon:
        assert icon.ico.sizes() == {(size, size) for size in ICO_SIZES}
        for size in ICO_SIZES:
            decoded = icon.ico.getimage((size, size)).convert('RGBA')
            with Image.open(folder / f'icon-{channel}-{size}.png') as expected:
                assert decoded.tobytes() == expected.convert('RGBA').tobytes()
    return path


def make_sheet(font_path):
    canvas = Image.new('RGB', (1600, 1260), '#EDF1F6')
    draw = ImageDraw.Draw(canvas)
    fonts = {size: ImageFont.truetype(str(font_path), size) for size in (15, 18, 22, 28, 36)}
    draw.text((48, 30), 'JumpList Launcher / オリジナルアイコン候補', font=fonts[36], fill='#182536')
    draw.text((50, 89), '同じ形・色違い。透明PNGを明暗背景で比較 / 小アイコンは実ピクセル表示', font=fonts[18], fill='#536173')
    labels = [('A / リスト・ゲート', '推奨：選択行から起動'), ('B / 選択レール', '独立した起動シェブロン'), ('C / 段差スタック', '整理した3段の項目')]
    for row, (candidate, label) in enumerate(zip(CANDIDATES, labels)):
        y = 158 + row * 350
        draw.text((50, y + 28), label[0], font=fonts[22], fill='#182536')
        draw.text((50, y + 73), label[1], font=fonts[18], fill='#536173')
        draw.text((50, y + 120), 'Stable: 青', font=fonts[18], fill='#365B80')
        draw.text((50, y + 155), 'Dev: オレンジ', font=fonts[18], fill='#8A551E')
        for panel_x, background, ink, caption in ((310, '#FFFFFF', '#253447', 'LIGHT'), (940, '#131B26', '#E8EFF8', 'DARK')):
            draw.rounded_rectangle((panel_x, y, panel_x + 600, y + 320), radius=18, fill=background)
            draw.text((panel_x + 20, y + 14), caption, font=fonts[15], fill=ink)
            for col, channel in enumerate(CHANNELS):
                x = panel_x + col * 300
                draw.text((x + 192, y + 13), channel.title(), font=fonts[15], fill=ink)
                png = BRANDING / 'candidates' / f'icon-{channel}-{candidate}-256.png'
                with Image.open(png) as icon:
                    canvas.paste(icon.resize((128, 128), Image.Resampling.LANCZOS), (x + 80, y + 54), icon.resize((128, 128), Image.Resampling.LANCZOS))
                for size, dx in ((64, 22), (32, 110), (16, 166)):
                    with Image.open(BRANDING / 'candidates' / f'icon-{channel}-{candidate}-{size}.png') as icon:
                        canvas.paste(icon, (x + dx, y + 214 + (64 - size) // 2), icon)
                    draw.text((x + dx, y + 284), str(size), font=fonts[15], fill=ink)
                with Image.open(BRANDING / 'candidates' / f'icon-{channel}-{candidate}-16.png') as icon:
                    zoom = icon.resize((64, 64), Image.Resampling.NEAREST)
                    canvas.paste(zoom, (x + 218, y + 214), zoom)
                draw.text((x + 205, y + 284), '16 ×4', font=fonts[15], fill=ink)
    draw.text((50, 1220), '出自：新規のSVG図形のみ / 外部画像・既存ロゴ・画像生成AIなし', font=fonts[18], fill='#536173')
    canvas.save(BRANDING / 'preview-sheet.png')


def verify_pngs():
    count = 0
    for path in BRANDING.rglob('icon-*.png'):
        size = int(path.stem.rsplit('-', 1)[1])
        with Image.open(path) as image:
            assert image.size == (size, size)
            assert image.mode == 'RGBA'
            assert image.getpixel((0, 0))[3] == 0
            assert image.getpixel((size // 2, size // 2))[3] == 255
        count += 1
    return count


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--node', default=shutil.which('node') or 'node')
    parser.add_argument('--node-modules', default='')
    parser.add_argument('--font', type=Path, default=Path(os.environ.get('WINDIR', 'C:/Windows')) / 'Fonts' / 'YuGothM.ttc')
    parser.add_argument('--manifest-only', action='store_true')
    args = parser.parse_args()
    if args.manifest_only:
        print(json.dumps({'checksums': write_manifest()}))
        return
    check_sources()
    jobs = []
    final = BRANDING / 'final'
    final.mkdir(exist_ok=True)
    for candidate in CANDIDATES:
        for channel in CHANNELS:
            source = BRANDING / 'candidates' / f'icon-{channel}-{candidate}.svg'
            for size in PREVIEW_SIZES:
                jobs.append({'source': str(source), 'output': str(source.with_name(f'{source.stem}-{size}.png')), 'size': size})
    for channel in CHANNELS:
        source = BRANDING / 'candidates' / f'icon-{channel}-{RECOMMENDED}.svg'
        shutil.copyfile(source, final / f'icon-{channel}.svg')
        for size in sorted(set(ICO_SIZES) | set(PREVIEW_SIZES)):
            jobs.append({'source': str(source), 'output': str(final / f'icon-{channel}-{size}.png'), 'size': size})
    # SVG is the sole source. Rasterize each size at 4x, then downsample with Lanczos.
    javascript = r'''
const fs = require('node:fs');
const input = JSON.parse(fs.readFileSync(0, 'utf8'));
const sharp = require(input.modules ? require.resolve('sharp', {paths: [input.modules]}) : 'sharp');
(async () => {
  for (const job of input.jobs) {
    await sharp(fs.readFileSync(job.source), {density: 72 * job.size * 4 / 64})
      .resize(job.size, job.size, {kernel: 'lanczos3'})
      .ensureAlpha().png({compressionLevel: 9, palette: false}).toFile(job.output);
  }
  process.stdout.write(JSON.stringify(sharp.versions));
})().catch(e => { console.error(e); process.exitCode = 1; });
'''
    result = subprocess.run([args.node, '-e', javascript], input=json.dumps({'modules': args.node_modules, 'jobs': jobs}),
                            capture_output=True, text=True, check=True)
    versions = {'Pillow': pillow_version, 'renderer': json.loads(result.stdout), 'supersampling': 4,
                'icoFrames': list(ICO_SIZES), 'fontForPreviewLabelsOnly': args.font.name}
    (BRANDING / 'tool-versions.json').write_text(json.dumps(versions, indent=2) + '\n', encoding='utf-8')
    for channel in CHANNELS:
        make_ico(channel)
    make_sheet(args.font)
    count = verify_pngs()
    print(json.dumps({'pngsVerified': count, 'icoFramesPerChannel': len(ICO_SIZES), 'checksums': write_manifest()}))


if __name__ == '__main__':
    main()
