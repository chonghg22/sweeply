"""Sweeply Windows 앱 아이콘(Sweeply.ico)을 SVG 원본에서 만든다.

    python assets/icon/make-icon.py [--png-dir DIR]

- 크기별 원본: 32px 이상은 sweeply.svg(맥 아이콘 make-icon.swift와 같은 그림),
  24px는 sweeply-small.svg(곡선을 굵게, 작은 반짝임은 뺌),
  20 · 16px는 sweeply-20.svg · sweeply-16.svg(그 크기의 픽셀 격자에 맞춰 다듬은 그림: 곡선 사이를 띄우고 반짝임은 픽셀 별).
- SVG를 픽셀로 바꾸는 일은 설치된 Chrome(또는 Edge)을 헤드리스로 띄워 canvas에 그린 뒤 RGBA를 받아 온다.
  그래서 파이썬 표준 라이브러리만 쓴다. 만든 Sweeply.ico는 저장소에 들어 있어 빌드 · CI는 이 스크립트를 부르지 않는다.
- .ico 안: 256px는 PNG, 나머지는 32비트 BMP(알파 + AND 마스크). 작은 크기 프레임을 앞에 둔다.
"""

from __future__ import annotations

import argparse
import base64
import json
import os
import shutil
import struct
import subprocess
import sys
import tempfile
import zlib
from pathlib import Path

HERE = Path(__file__).resolve().parent
SIZES = [16, 20, 24, 32, 40, 48, 64, 256]


def source_for(size: int) -> str:
    if size <= 16:
        return "sweeply-16.svg"
    if size <= 20:
        return "sweeply-20.svg"
    if size <= 24:
        return "sweeply-small.svg"
    return "sweeply.svg"


def find_browser() -> str:
    env = os.environ.get("SWEEPLY_CHROME")
    candidates = [env] if env else []
    for base in (os.environ.get("ProgramFiles"), os.environ.get("ProgramFiles(x86)"), os.environ.get("LocalAppData")):
        if base:
            candidates.append(os.path.join(base, "Google", "Chrome", "Application", "chrome.exe"))
            candidates.append(os.path.join(base, "Microsoft", "Edge", "Application", "msedge.exe"))
    for name in ("chrome", "google-chrome", "chromium", "msedge"):
        found = shutil.which(name)
        if found:
            candidates.append(found)
    for c in candidates:
        if c and os.path.isfile(c):
            return c
    sys.exit("Chrome 또는 Edge를 찾지 못했다(SWEEPLY_CHROME으로 경로를 줄 수 있다)")


def render(sizes: list[int]) -> dict[int, bytes]:
    """각 크기를 canvas에 그려 RGBA(위에서 아래로) 바이트를 돌려준다."""
    jobs = []
    for s in sizes:
        svg = (HERE / source_for(s)).read_text(encoding="utf-8")
        jobs.append({"size": s, "url": "data:image/svg+xml;base64," + base64.b64encode(svg.encode("utf-8")).decode("ascii")})
    page = """<!doctype html><meta charset="utf-8"><body><pre id="out">pending</pre><script>
const jobs = %s;
Promise.all(jobs.map(j => new Promise((ok, fail) => {
  const img = new Image();
  img.onload = () => {
    const c = document.createElement('canvas'); c.width = c.height = j.size;
    const g = c.getContext('2d'); g.drawImage(img, 0, 0, j.size, j.size);
    const d = g.getImageData(0, 0, j.size, j.size).data;
    let bin = ''; for (let i = 0; i < d.length; i++) bin += String.fromCharCode(d[i]);
    ok([j.size, btoa(bin)]);
  };
  img.onerror = () => fail(new Error('load ' + j.size));
  img.src = j.url;
}))).then(r => { out.textContent = JSON.stringify(Object.fromEntries(r)); },
          e => { out.textContent = 'error ' + e.message; });
</script>""" % json.dumps(jobs)
    with tempfile.TemporaryDirectory() as tmp:
        html = Path(tmp) / "render.html"
        html.write_text(page, encoding="utf-8")
        profile = Path(tmp) / "profile"
        out = subprocess.run(
            [find_browser(), "--headless=new", "--disable-gpu", "--no-first-run", "--no-default-browser-check",
             "--force-color-profile=srgb", f"--user-data-dir={profile}", "--virtual-time-budget=10000",
             "--dump-dom", html.as_uri()],
            capture_output=True, text=True, encoding="utf-8", timeout=120,
        ).stdout
    start, end = out.find('<pre id="out">'), out.find("</pre>")
    text = out[start + len('<pre id="out">'):end] if start >= 0 else ""
    if not text.startswith("{"):
        sys.exit(f"렌더링 실패: {text[:200]!r}")
    data = json.loads(text)
    result = {int(k): base64.b64decode(v) for k, v in data.items()}
    for s, px in result.items():
        if len(px) != s * s * 4:
            sys.exit(f"{s}px 픽셀 수가 맞지 않음")
    return result


def png(size: int, rgba: bytes) -> bytes:
    raw = b"".join(b"\x00" + rgba[y * size * 4:(y + 1) * size * 4] for y in range(size))

    def chunk(kind: bytes, body: bytes) -> bytes:
        return struct.pack(">I", len(body)) + kind + body + struct.pack(">I", zlib.crc32(kind + body) & 0xFFFFFFFF)

    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", size, size, 8, 6, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(raw, 9)) + chunk(b"IEND", b""))


def bmp(size: int, rgba: bytes) -> bytes:
    """ICO용 DIB: BITMAPINFOHEADER(높이 2배) + 아래에서 위로 BGRA + 1비트 AND 마스크."""
    header = struct.pack("<IiiHHIIiiII", 40, size, size * 2, 1, 32, 0, 0, 0, 0, 0, 0)
    pixels = bytearray()
    mask = bytearray()
    stride = ((size + 31) // 32) * 4
    for y in range(size - 1, -1, -1):
        row = rgba[y * size * 4:(y + 1) * size * 4]
        bits = bytearray(stride)
        for x in range(size):
            r, g, b, a = row[x * 4:x * 4 + 4]
            pixels += bytes((b, g, r, a))
            if a == 0:
                bits[x // 8] |= 0x80 >> (x % 8)
        mask += bits
    return header + bytes(pixels) + bytes(mask)


def ico(images: dict[int, bytes]) -> bytes:
    order = sorted(images)
    blobs = [png(s, images[s]) if s >= 256 else bmp(s, images[s]) for s in order]
    out = struct.pack("<HHH", 0, 1, len(order))
    offset = 6 + 16 * len(order)
    for s, blob in zip(order, blobs):
        dim = 0 if s >= 256 else s
        out += struct.pack("<BBBBHHII", dim, dim, 0, 0, 1, 32, len(blob), offset)
        offset += len(blob)
    return out + b"".join(blobs)


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--png-dir", type=Path, help="크기별 PNG도 여기에 쓴다(확인용)")
    ap.add_argument("--out", type=Path, default=HERE / "Sweeply.ico")
    args = ap.parse_args()
    images = render(SIZES)
    args.out.write_bytes(ico(images))
    print(f"{args.out} ({args.out.stat().st_size:,} bytes): {', '.join(map(str, sorted(images)))}px")
    if args.png_dir:
        args.png_dir.mkdir(parents=True, exist_ok=True)
        for s, px in images.items():
            (args.png_dir / f"sweeply-{s}.png").write_bytes(png(s, px))


if __name__ == "__main__":
    main()
