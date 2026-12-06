"""Erzeugt die YFMirror-Logo-Dateien im selben Stil wie YFRemote (Monitor + gespiegeltes Smartphone).

Rendert per Edge headless (SVG -> PNG), skaliert mit Pillow und schreibt ICO + PNG.
Aufruf aus dem Repo-Root: python branding/render_icons.py
"""
import subprocess
import tempfile
import time
from pathlib import Path

from PIL import Image

ROOT = Path(__file__).resolve().parent.parent
EDGE = r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"
MASTER = 1024

DEFS = """<defs>
<linearGradient id="bg" x1="0" y1="0" x2="1" y2="1"><stop offset="0" stop-color="#16243C"/><stop offset="1" stop-color="#0B1220"/></linearGradient>
<linearGradient id="accent" x1="0" y1="0" x2="1" y2="1"><stop offset="0" stop-color="#38BDF8"/><stop offset="1" stop-color="#62E3C4"/></linearGradient>
<linearGradient id="screenGlow" x1="0" y1="0" x2="1" y2="1"><stop offset="0" stop-color="#38BDF8" stop-opacity="0.22"/><stop offset="1" stop-color="#62E3C4" stop-opacity="0.06"/></linearGradient>
</defs>"""

# Monitor im Akzentverlauf + Smartphone im Vordergrund (cleanes YF-Design).
GLYPH = """<rect x="86" y="108" width="268" height="190" rx="28" fill="url(#screenGlow)" stroke="url(#accent)" stroke-width="26"/>
<path d="M168 338 H272 M220 298 V338" fill="none" stroke="url(#accent)" stroke-width="26" stroke-linecap="round"/>
<rect x="278" y="176" width="144" height="236" rx="28" fill="#0F1828" stroke="#E8EEF8" stroke-width="24"/>
<rect x="304" y="210" width="92" height="146" rx="12" fill="url(#screenGlow)"/>"""

# Kraeftigere Linien fuer 16x16 px (Taskleiste / Titelleiste).
GLYPH_16 = """<rect x="78" y="102" width="276" height="196" rx="34" fill="url(#screenGlow)" stroke="url(#accent)" stroke-width="40"/>
<path d="M166 340 H266" fill="none" stroke="url(#accent)" stroke-width="38" stroke-linecap="round"/>
<rect x="272" y="172" width="156" height="246" rx="34" fill="#0F1828" stroke="#E8EEF8" stroke-width="36"/>"""

VARIANTS = {
    "tile": f'<rect width="512" height="512" rx="112" fill="url(#bg)"/>{GLYPH}',
    "tile16": f'<rect width="512" height="512" rx="112" fill="url(#bg)"/>{GLYPH_16}',
}


def svg(body: str, size: int | None = None) -> str:
    dims = f' width="{size}" height="{size}"' if size else ""
    return f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 512 512"{dims}>{DEFS}{body}</svg>\n'


def render(body: str, tmp: Path, name: str) -> Image.Image:
    src, out = tmp / f"{name}.svg", tmp / f"{name}.png"
    src.write_text(svg(body, MASTER), encoding="utf-8")
    subprocess.run(
        [EDGE, "--headless", "--disable-gpu", "--hide-scrollbars", f"--user-data-dir={tmp / 'edge'}",
         "--default-background-color=00000000", f"--window-size={MASTER},{MASTER}",
         f"--screenshot={out}", src.as_uri()],
        check=True, capture_output=True,
    )
    for _ in range(300):
        if out.exists() and out.stat().st_size > 0:
            break
        time.sleep(0.1)
    time.sleep(0.5)
    image = Image.open(out).convert("RGBA")
    assert image.size == (MASTER, MASTER), image.size
    return image


def main() -> None:
    (ROOT / "branding").mkdir(exist_ok=True)
    (ROOT / "branding" / "logo.svg").write_text(svg(VARIANTS["tile"]), encoding="utf-8")
    with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as tmp:
        img = {name: render(body, Path(tmp), name) for name, body in VARIANTS.items()}

    tile = img["tile"]
    tile.resize((256, 256), Image.LANCZOS).save(ROOT / "app/data/scrcpy.png", optimize=True)
    ico_sizes = [16, 32, 48, 128, 256]
    frames = [(img["tile16"] if s == 16 else tile).resize((s, s), Image.LANCZOS) for s in ico_sizes]
    frames[-1].save(
        ROOT / "app/data/icon.ico",
        format="ICO",
        sizes=[(s, s) for s in ico_sizes],
        append_images=frames[:-1],
    )
    print("Generated branding/logo.svg, app/data/scrcpy.png, app/data/icon.ico")


if __name__ == "__main__":
    main()
