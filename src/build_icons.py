# Generates the icon pack. Normally run by build.ps1, which also downloads the sources.
# Usage: python build_icons.py [--no-libraries] <work folder> <new output folder>
#   <work folder> must contain dl\emoji (microsoft/fluentui-emoji) and dl\sys (microsoft/fluentui-system-icons).
from __future__ import annotations

import argparse
import ctypes
import functools
import io
import json
import os
import struct
import subprocess
import threading
from collections.abc import Callable
from concurrent.futures import Future, ThreadPoolExecutor
from ctypes import wintypes as W
from pathlib import Path

import resvg_py
from PIL import Image, ImageDraw, ImageFont

WINDIR = os.environ.get('WINDIR', r'C:\Windows')
CSC = os.path.join(WINDIR, r'Microsoft.NET\Framework64\v4.0.30319\csc.exe')
IMAGERES = os.path.join(WINDIR, r'SystemResources\imageres.dll.mun')
SHELL32 = os.path.join(WINDIR, r'SystemResources\shell32.dll.mun')
FOLDER_RESOURCE_ID = 3

# Windows 11 Explorer DPI ladder (100%-250%), including 96px for Large icons (100%) and Tiles/Picker (150%-200%).
SIZES = (16, 20, 24, 32, 40, 48, 64, 96, 256)

# name: (hue 0-360 or None, saturation multiplier, value gamma, value multiplier)
COLORS = {
    'Yellow': None,
    'Orange': (26, 1.1, 1, 1),
    'Red': (2, 0.95, 1, 0.96),
    'Pink': (335, 0.75, 0.8, 1),
    'Purple': (265, 0.72, 1, 0.97),
    'Blue': (210, 1.0, 1, 0.98),
    'Teal': (180, 0.95, 1, 0.86),
    'Green': (130, 0.78, 1, 0.84),
    'Brown': (25, 0.85, 1, 0.66),
    'Gray': (215, 0.12, 1, 0.84),
    'White': (215, 0.05, 0.35, 1),
    'Black': (220, 0.12, 1, 0.36),
}

DEFAULT_INK = (255, 255, 255)
INK = {'Yellow': (150, 98, 0), 'White': (95, 105, 120)}

SYMBOLS = {
    'Documents': 'document_text', 'Pictures': 'image', 'Photos-Camera': 'camera', 'Videos': 'video',
    'Movies': 'filmstrip', 'Music': 'music_note_2', 'Downloads': 'arrow_download', 'Uploads': 'arrow_upload',
    'Code': 'code', 'Scripts': 'braces', 'Games': 'xbox_controller', 'Apps': 'apps', 'Tools': 'wrench',
    'Settings': 'settings', 'Work': 'briefcase', 'School': 'hat_graduation', 'Books': 'book_open',
    'Notes': 'note', 'Finance': 'wallet', 'Money': 'money', 'Receipts': 'receipt', 'Shopping': 'shopping_bag',
    'Home': 'home', 'Personal': 'person', 'Family': 'people', 'Health': 'heart', 'Fitness': 'run',
    'Food': 'food', 'Travel': 'airplane', 'Car': 'vehicle_car', 'Important': 'star', 'Favorite-Heart': 'heart_pulse',
    'Locked': 'lock_closed', 'Security': 'shield', 'Passwords': 'key', 'Archive': 'archive', 'Backup': 'arrow_sync',
    'Cloud': 'cloud', 'Internet': 'globe', 'Server': 'server', 'Database': 'database', 'Drive': 'hard_drive',
    'Mail': 'mail', 'Chat': 'chat', 'Calendar': 'calendar', 'Ideas': 'lightbulb', 'Design': 'paint_brush',
    'Art': 'color', '3D': 'cube', 'Electronics': 'developer_board', 'AI': 'bot', 'Science': 'beaker',
    'Projects': 'rocket', 'Pets': 'animal_paw_print', 'Garden': 'leaf_two', 'Trash': 'delete', 'Done': 'checkmark_circle',
    'Pending': 'clock', 'Temp': 'timer', 'Gifts': 'gift', 'Fonts': 'text_font', 'Print': 'print', 'Phone': 'phone',
}

k = ctypes.WinDLL('kernel32', use_last_error=True)
k.LoadLibraryExW.restype = W.HMODULE
k.LoadLibraryExW.argtypes = [W.LPCWSTR, W.HANDLE, W.DWORD]
k.FreeLibrary.restype = W.BOOL
k.FreeLibrary.argtypes = [W.HMODULE]
ENUM = ctypes.WINFUNCTYPE(W.BOOL, W.HMODULE, ctypes.c_void_p, ctypes.c_void_p, ctypes.c_void_p)
k.EnumResourceNamesW.restype = W.BOOL
k.EnumResourceNamesW.argtypes = [W.HMODULE, ctypes.c_void_p, ENUM, ctypes.c_void_p]
k.FindResourceW.restype = W.HANDLE
k.FindResourceW.argtypes = [W.HMODULE, ctypes.c_void_p, ctypes.c_void_p]
k.LoadResource.restype = W.HANDLE
k.LoadResource.argtypes = [W.HMODULE, W.HANDLE]
k.LockResource.restype = ctypes.c_void_p
k.LockResource.argtypes = [W.HANDLE]
k.SizeofResource.restype = W.DWORD
k.SizeofResource.argtypes = [W.HMODULE, W.HANDLE]


_BAD_PATH_CHARS = set('/\\:<>|?*"')
_RESERVED_NAMES = frozenset({
    'CON', 'PRN', 'AUX', 'NUL',
    *(f'COM{i}' for i in range(1, 10)),
    *(f'LPT{i}' for i in range(1, 10)),
})


def safe_segment(value: str, label: str) -> str:
    if not isinstance(value, str) or not value or not value.strip():
        raise ValueError(f'Invalid {label}: must be a non-empty string')
    if value in ('.', '..') or '..' in value:
        raise ValueError(f'Invalid {label} (path traversal): {value!r}')
    if value[-1] in ('.', ' '):
        raise ValueError(f'Invalid {label} (trailing dot or space): {value!r}')
    if any(ord(ch) < 32 or ord(ch) == 127 or ch in _BAD_PATH_CHARS for ch in value):
        raise ValueError(f'Invalid {label} (disallowed character): {value!r}')
    if value.split('.', 1)[0].rstrip(' ').upper() in _RESERVED_NAMES:
        raise ValueError(f'Invalid {label} (reserved Windows device name): {value!r}')
    return value


def ensure_child(base: Path, name: str, resolved_base: Path | None = None) -> Path:
    safe_segment(name, 'path segment')
    base_res = resolved_base if resolved_base is not None else base.resolve()
    base_str = os.path.normpath(str(base_res))
    if os.path.dirname(os.path.normpath(os.path.join(base_str, name))) != base_str:
        raise ValueError(f'Path escapes base directory {base}: {name!r}')
    return base / name


def res(h, typ, name):
    r = k.FindResourceW(h, name, typ)
    if not r:
        raise LookupError(f'Win32 resource not found (type={typ}, name={name!r})')
    loaded = k.LoadResource(h, r)
    if not loaded:
        raise ctypes.WinError(ctypes.get_last_error())
    ptr = k.LockResource(loaded)
    if not ptr:
        raise RuntimeError(f'LockResource returned NULL (type={typ}, name={name!r})')
    size = k.SizeofResource(h, r)
    if size == 0:
        raise RuntimeError(f'SizeofResource returned 0 (type={typ}, name={name!r})')
    return ctypes.string_at(ptr, size)


def extract_group(h, name):
    g = res(h, 14, name)
    if len(g) < 6:
        raise ValueError(f'Icon group header too short ({len(g)} bytes) for resource {name!r}')
    count = struct.unpack_from('<H', g, 4)[0]
    if len(g) < 6 + 14 * count:
        raise ValueError(f'Icon group truncated ({len(g)} < {6 + 14 * count} bytes) for resource {name!r}')
    best = {}
    for j in range(count):
        w, _, _, _, _, bits, _, rid = struct.unpack_from('<BBBBHHIH', g, 6 + 14 * j)
        w = w or 256
        if w not in best or bits > best[w][0]:
            best[w] = (bits, rid)
    return {w: (b, res(h, 3, r)) for w, (b, r) in best.items()}


def native_by_id(path: str, res_id: int):
    h = k.LoadLibraryExW(path, None, 0x22)
    if not h:
        raise ctypes.WinError(ctypes.get_last_error())
    try:
        try:
            return extract_group(h, res_id)
        except LookupError as exc:
            raise RuntimeError(f'Expected icon group resource ID {res_id} not found in {path}') from exc
    finally:
        k.FreeLibrary(h)


def native(path: str):
    """Yield (index, {size: (bits, PNG/BMP payload)}) for each icon group, best depth per size."""
    h = k.LoadLibraryExW(path, None, 0x22)
    if not h:
        raise ctypes.WinError(ctypes.get_last_error())
    try:
        names = []

        def cb(m, t, n, p):
            names.append(n if n < 65536 else ctypes.create_unicode_buffer(ctypes.wstring_at(n)))
            return True

        if not k.EnumResourceNamesW(h, 14, ENUM(cb), None):
            err = ctypes.get_last_error()
            raise ctypes.WinError(err) if err else RuntimeError(f'EnumResourceNamesW failed for {path}')
        for i, n in enumerate(names):
            yield i, extract_group(h, n)
    finally:
        k.FreeLibrary(h)


def decode(w: int, bits: int, data: bytes) -> Image.Image:
    if data[:4] == b'\x89PNG':
        with Image.open(io.BytesIO(data)) as im:
            return im.convert('RGBA')
    one = struct.pack('<HHHBBBBHHII', 0, 1, 1, w % 256, w % 256, 0, 0, 1, bits, len(data), 22) + data
    with Image.open(io.BytesIO(one)) as im:
        return im.convert('RGBA')


def png(im: Image.Image) -> bytes:
    b = io.BytesIO()
    im.save(b, 'PNG', compress_level=6)
    return b.getvalue()


_NONZERO_LUT = [0] + [255] * 255


def zero_transparent_rgb(im: Image.Image) -> Image.Image:
    """Zero RGB where alpha == 0 while preserving all alpha > 0 pixels bit-for-bit."""
    mask = im.getchannel('A').point(_NONZERO_LUT)
    out = Image.new('RGBA', im.size, (0, 0, 0, 0))
    out.paste(im, (0, 0), mask)
    return out


def resize_rgba(im: Image.Image, size: int) -> Image.Image:
    """Premultiplied-alpha Lanczos resize to prevent dark fringes on transparent edges."""
    if im.size == (size, size):
        return im
    return im.convert('RGBa').resize((size, size), Image.Resampling.LANCZOS).convert('RGBA')


def write_ico(path: Path, frames: dict[int, tuple[int, bytes]]) -> None:
    ordered = sorted(frames.items())
    off = 6 + 16 * len(ordered)
    head = bytearray(struct.pack('<HHH', 0, 1, len(ordered)))
    for w, (bits, d) in ordered:
        head.extend(struct.pack('<BBBBHHII', w % 256, w % 256, 0, 0, 1, bits, len(d), off))
        off += len(d)
    with path.open('wb') as f:
        f.write(head)
        for _, (_, d) in ordered:
            f.write(d)


def from_image(im: Image.Image, raw_png_256: bytes | None = None) -> tuple[dict[int, tuple[int, bytes]], Image.Image]:
    passthrough = raw_png_256 is not None and im.size == (256, 256) and im.mode == 'RGBA'
    if im.mode != 'RGBA':
        im = im.convert('RGBA')
    if im.width != im.height:
        side = max(im.size)
        sq = Image.new('RGBA', (side, side))
        sq.paste(im, ((side - im.width) // 2, (side - im.height) // 2))
    else:
        sq = im
    clean_sq = None if passthrough else zero_transparent_rgb(sq)
    premul = sq.convert('RGBa')
    frames: dict[int, tuple[int, bytes]] = {}
    thumb64: Image.Image | None = None
    for s in SIZES:
        if s == 256 and passthrough:
            assert raw_png_256 is not None
            frames[256] = (32, raw_png_256)
            continue
        if s == sq.width and clean_sq is not None:
            resized = clean_sq
        else:
            resized = premul.resize((s, s), Image.Resampling.LANCZOS).convert('RGBA')
        if s == 64:
            thumb64 = resized
        frames[s] = (32, png(resized))
    assert thumb64 is not None
    return frames, thumb64


def make_dll(path: Path, icons: list[dict[int, tuple[int, bytes]]], work: Path) -> None:
    def append_entry(buf: bytearray, typ: int, name: int, data: bytes | bytearray) -> None:
        buf.extend(struct.pack('<IIHHHHIHHII', len(data), 32, 0xFFFF, typ, 0xFFFF, name, 0, 0x1030, 0, 0, 0))
        buf.extend(data)
        pad = -len(data) % 4
        if pad:
            buf.extend(b'\x00' * pad)

    blob = bytearray(struct.pack('<IIHHHHIHHII', 0, 32, 0xFFFF, 0, 0xFFFF, 0, 0, 0, 0, 0, 0))
    rid = 1
    for gid, frames in enumerate(icons, 1):
        grp = bytearray(struct.pack('<HHH', 0, 1, len(frames)))
        for w, (bits, d) in sorted(frames.items()):
            append_entry(blob, 3, rid, d)
            grp.extend(struct.pack('<BBBBHHIH', w % 256, w % 256, 0, 0, 1, bits, len(d), rid))
            rid += 1
        append_entry(blob, 14, gid, grp)
    if rid >= 65536:
        raise ValueError(f'Too many icon frames for Win32 DLL ({rid} >= 65536): {path}')
    res_file = work / f'{path.stem}.res'
    res_file.write_bytes(blob)
    src = work / 'empty.cs'
    if not src.exists():
        src.write_text('', encoding='utf-8')
    try:
        subprocess.run(
            [CSC, '/nologo', '/target:library', f'/win32res:{res_file}', f'/out:{path}', str(src)],
            check=True,
        )
    finally:
        res_file.unlink(missing_ok=True)


def sheet(
    path: Path,
    items: list[tuple[str, dict[int, tuple[int, bytes]]]],
    thumbs: dict[str, Image.Image] | None = None,
) -> None:
    font = ImageFont.truetype('segoeui.ttf', 11)
    cols = 12
    cw, ch = 96, 92
    rows = max(1, (len(items) + cols - 1) // cols)
    im = Image.new('RGB', (cols * cw, rows * ch), (249, 249, 249))
    d = ImageDraw.Draw(im)
    for i, (name, frames) in enumerate(items):
        x, y = i % cols * cw, i // cols * ch
        ic = thumbs.get(name) if thumbs is not None else None
        if ic is None:
            w = min(frames, key=lambda s: abs(s - 64))
            ic = decode(w, *frames[w])
        if ic.size != (64, 64):
            ic = resize_rgba(ic, 64)
        im.paste(ic, (x + 16, y + 6), ic)
        d.text((x + 48, y + 80), name[:16], fill=(30, 30, 30), font=font, anchor='mm')
    im.save(path, compress_level=6)


@functools.lru_cache(maxsize=32)
def color_luts(spec: tuple[float, float, float, float]) -> tuple[list[int], list[int], list[int]]:
    hue, sm, gam, vm = spec
    base_h = 44  # hue of the stock yellow; keep its shading spread
    h_shift = (hue - base_h) * 255 / 360
    h_lut = [int(x + h_shift) % 256 for x in range(256)]
    s_lut = [min(255, int(x * sm)) for x in range(256)]
    v_lut = [min(255, int(255 * (x / 255) ** gam * vm)) for x in range(256)]
    return h_lut, s_lut, v_lut


def recolor(
    im: Image.Image,
    c: tuple[float, float, float, float] | None,
    luts: tuple[list[int], list[int], list[int]] | None = None,
) -> Image.Image:
    if not c:
        return zero_transparent_rgb(im)
    h_lut, s_lut, v_lut = luts if luts is not None else color_luts(c)
    h, s, v = im.convert('RGB').convert('HSV').split()
    h = h.point(h_lut)
    s = s.point(s_lut)
    v = v.point(v_lut)
    out = Image.merge('HSV', (h, s, v)).convert('RGBA')
    out.putalpha(im.getchannel('A'))
    # Zero RGB of fully transparent pixels for cleaner compression without quantizing alpha > 0.
    return zero_transparent_rgb(out)


def index_symbols(sys_assets: Path, needed_slugs: set[str] | None = None) -> dict[str, dict[int, Path]]:
    index: dict[str, dict[int, Path]] = {}
    if not sys_assets.is_dir():
        return index
    prefix = 'ic_fluent_'
    prefix_len = len(prefix)
    suffixes = (('_24_filled.svg', 24), ('_48_filled.svg', 48))
    with os.scandir(sys_assets) as entries:
        for entry in entries:
            if not entry.is_dir():
                continue
            svg_dir = os.path.join(entry.path, 'SVG')
            try:
                with os.scandir(svg_dir) as svg_entries:
                    for svg_entry in svg_entries:
                        name = svg_entry.name
                        if not name.startswith(prefix):
                            continue
                        for suffix, size in suffixes:
                            if name.endswith(suffix):
                                slug = name[prefix_len:-len(suffix)]
                                if needed_slugs is None or slug in needed_slugs:
                                    index.setdefault(slug, {})[size] = Path(svg_entry.path)
                                break
            except OSError:
                continue
    return index


def _find_3d_png(dir_path: str) -> Path | None:
    for rel in ('3D', os.path.join('Default', '3D')):
        sub = os.path.join(dir_path, rel)
        try:
            with os.scandir(sub) as entries:
                pngs = [e.path for e in entries if e.name.lower().endswith('.png') and e.is_file()]
        except OSError:
            continue
        if pngs:
            if len(pngs) > 1:
                pngs.sort()
            return Path(pngs[0])
    return None


def discover_emoji(entry: tuple[str, str]) -> tuple[str, str, Path] | None:
    dir_name, dir_path = entry
    png_path = _find_3d_png(dir_path)
    if png_path is None:
        return None
    meta_path = os.path.join(dir_path, 'metadata.json')
    try:
        with open(meta_path, 'rb') as f:
            raw_group = json.load(f)['group']
    except FileNotFoundError:
        return None
    g = safe_segment(raw_group.replace('&', 'and'), 'emoji group')
    emoji_name = safe_segment(dir_name, 'emoji directory name')
    return g, emoji_name, png_path


def glyph_size(w: int) -> int:
    return round(w * (0.56 if w < 32 else 0.40))


def pick_svg(svg_texts: dict[tuple[str, int], str], slug: str, size: int) -> str:
    # Prefer optically tuned 24px SVG for small sizes (<=24px) and 48px SVG for larger sizes.
    preferred = (24, 48) if size <= 24 else (48, 24)
    return next(svg_texts[slug, s] for s in preferred if (slug, s) in svg_texts)


def render_glyph(svg_text: str, size: int) -> Image.Image:
    data = resvg_py.svg_to_bytes(svg_string=svg_text, width=size, height=size)
    buf = data if isinstance(data, (bytes, bytearray, memoryview)) else bytes(data)
    return Image.open(io.BytesIO(buf)).convert('RGBA').getchannel('A')


def stamp(im: Image.Image, glyph: Image.Image) -> Image.Image:
    w = im.width
    size = glyph.width
    box = ((w - size) // 2, round(w * 0.57 - size / 2))
    out = im.copy()
    out.alpha_composite(glyph, box)
    return out


def submit_bg(
    bg_pool: ThreadPoolExecutor | None,
    pending: list[Future[None]] | None,
    bg_sem: threading.BoundedSemaphore | None,
    fn: Callable[[], None],
) -> None:
    if bg_pool is not None and pending is not None:
        if bg_sem is not None:
            bg_sem.acquire()

        def run() -> None:
            try:
                fn()
            finally:
                if bg_sem is not None:
                    bg_sem.release()

        try:
            pending.append(bg_pool.submit(run))
        except BaseException:
            if bg_sem is not None:
                bg_sem.release()
            raise
    else:
        fn()


def save_set(
    out: Path,
    work: Path,
    folder: Path,
    dllname: str,
    items: list[tuple[str, dict[int, tuple[int, bytes]]]],
    sheetname: str | None = None,
    thumbs: dict[str, Image.Image] | None = None,
    io_pool: ThreadPoolExecutor | None = None,
    bg_pool: ThreadPoolExecutor | None = None,
    pending: list[Future[None]] | None = None,
    *,
    build_libraries: bool = True,
    already_written: bool = False,
    resolved_folder: Path | None = None,
    resolved_libraries: Path | None = None,
    resolved_previews: Path | None = None,
    bg_sem: threading.BoundedSemaphore | None = None,
) -> None:
    if not already_written:
        folder.mkdir(parents=True, exist_ok=True)
        res_folder = resolved_folder if resolved_folder is not None else folder.resolve()
        ico_jobs = [(ensure_child(folder, f'{name}.ico', res_folder), frames) for name, frames in items]
        if io_pool is not None:
            list(io_pool.map(lambda job: write_ico(job[0], job[1]), ico_jobs))
        else:
            for ico_path, frames in ico_jobs:
                write_ico(ico_path, frames)

    dll_path = ensure_child(out / 'Libraries', f'{dllname}.dll', resolved_libraries) if build_libraries else None
    sheet_path = ensure_child(out / 'Previews', f'{sheetname}.png', resolved_previews) if sheetname else None
    count = len(items)

    if dll_path is None and sheet_path is None:
        print(dllname, count, flush=True)
        return

    icons = [f for _, f in items] if dll_path is not None else None
    if sheet_path is None:
        sheet_items = None
    elif dll_path is None and thumbs is not None:
        sheet_items = [(n, {}) if n in thumbs else (n, f) for n, f in items]
    else:
        sheet_items = items

    def finalize() -> None:
        if dll_path is not None:
            assert icons is not None
            make_dll(dll_path, icons, work)
        if sheet_path is not None:
            assert sheet_items is not None
            sheet(sheet_path, sheet_items, thumbs)
        print(dllname, count, flush=True)

    submit_bg(bg_pool, pending, bg_sem, finalize)


def main() -> None:
    parser = argparse.ArgumentParser(
        prog='build_icons.py',
        description='Generate the Windows Icon Pack.',
    )
    parser.add_argument(
        '--no-libraries',
        action='store_true',
        help='Skip building Libraries\\*.dll files.',
    )
    parser.add_argument('work_folder', help='Work folder containing dl\\emoji and dl\\sys.')
    parser.add_argument('output_folder', help='New output folder to create.')
    args = parser.parse_args()

    work_root = Path(args.work_folder)
    dl = work_root / 'dl'
    work = work_root / 'work'
    out = Path(args.output_folder)
    build_libraries = not args.no_libraries

    previews_dir = out / 'Previews'
    previews_dir.mkdir(parents=True)
    previews_resolved = previews_dir.resolve()

    libraries_resolved: Path | None = None
    if build_libraries:
        work.mkdir(parents=True, exist_ok=True)
        (work / 'empty.cs').write_text('', encoding='utf-8')
        libraries_dir = out / 'Libraries'
        libraries_dir.mkdir()
        libraries_resolved = libraries_dir.resolve()

    workers = min(os.cpu_count() or 4, 8)
    bg_workers = min(os.cpu_count() or 4, 4)
    bg_sem = threading.BoundedSemaphore(bg_workers * 2)

    # --- Windows 11 folders (explicitly select resource ID 3, not positional index)
    folder_frames = native_by_id(IMAGERES, FOLDER_RESOURCE_ID)
    base = {w: decode(w, *f) for w, f in folder_frames.items()}
    largest_w = max(base)
    for s in SIZES:
        if s not in base and largest_w >= s:
            base[s] = resize_rgba(base[largest_w], s)

    symbol_svgs = index_symbols(dl / 'sys' / 'assets', set(SYMBOLS.values()))
    missing = [name for name, slug in SYMBOLS.items() if slug not in symbol_svgs]
    print('missing symbols:', missing, flush=True)
    if missing:
        raise SystemExit(f'Missing required symbols ({len(missing)}): {", ".join(missing)}')

    sorted_symbols = sorted(SYMBOLS.items())
    colored_base: dict[str, dict[int, Image.Image]] = {}
    for c, spec in COLORS.items():
        luts = color_luts(spec) if spec is not None else None
        colored_base[c] = {w: recolor(im, spec, luts) for w, im in base.items()}
    needed_glyph_sizes = sorted({glyph_size(w) for w in base})

    # Pre-read each needed symbol SVG file once into memory before rendering.
    svg_texts: dict[tuple[str, int], str] = {}
    for _, slug in sorted_symbols:
        for sz, svg_path in symbol_svgs[slug].items():
            svg_texts[slug, sz] = svg_path.read_text(encoding='utf-8')

    # Pre-render all unique (slug, size) SVG alpha masks single-threaded (resvg_py contends on the GIL).
    glyph_masks = {
        (slug, sz): render_glyph(pick_svg(svg_texts, slug, sz), sz)
        for _, slug in sorted_symbols
        for sz in needed_glyph_sizes
    }

    # Pre-build colored RGBA glyphs for the 3 distinct ink RGBs instead of per-color in stamp().
    ink_rgbs = {DEFAULT_INK, *INK.values()}
    glyph_rgba: dict[tuple[str, int, tuple[int, int, int]], Image.Image] = {}
    for (slug, sz), alpha_mask in glyph_masks.items():
        for rgb in ink_rgbs:
            g_im = Image.new('RGBA', alpha_mask.size, (*rgb, 255))
            g_im.putalpha(alpha_mask)
            glyph_rgba[slug, sz, rgb] = g_im

    with ThreadPoolExecutor(max_workers=workers) as pool, ThreadPoolExecutor(max_workers=bg_workers) as bg_pool:
        pending: list[Future[None]] = []

        def plain_frames(
            color: str, folder: Path, resolved_folder: Path
        ) -> tuple[str, dict[int, tuple[int, bytes]], Image.Image]:
            frames = {w: (32, png(im)) for w, im in colored_base[color].items()}
            write_ico(ensure_child(folder, f'{color}.ico', resolved_folder), frames)
            thumb_w = 64 if 64 in colored_base[color] else min(colored_base[color], key=lambda s: abs(s - 64))
            return color, frames, colored_base[color][thumb_w]

        def symbol_frames(
            color: str,
            item: tuple[str, str],
            keep_thumb: bool,
            folder: Path,
            resolved_folder: Path,
        ) -> tuple[str, dict[int, tuple[int, bytes]], Image.Image | None]:
            name, slug = item
            rgb = INK.get(color, DEFAULT_INK)
            frames: dict[int, tuple[int, bytes]] = {}
            thumb: Image.Image | None = None
            for w, im in colored_base[color].items():
                stamped = stamp(im, glyph_rgba[slug, glyph_size(w), rgb])
                if keep_thumb and w == 64:
                    thumb = stamped
                frames[w] = (32, png(stamped))
            write_ico(ensure_child(folder, f'{name}.ico', resolved_folder), frames)
            return name, frames, thumb

        w11 = out / '1 Win11 Folders'
        w11.mkdir(parents=True, exist_ok=True)
        w11_resolved = w11.resolve()

        plain_dir = ensure_child(w11, 'Plain colors', w11_resolved)
        plain_dir.mkdir(parents=True, exist_ok=True)
        plain_resolved = plain_dir.resolve()
        plain_res = list(pool.map(lambda c: plain_frames(c, plain_dir, plain_resolved), COLORS))
        plain_items = [(n, f) for n, f, _ in plain_res]
        plain_thumbs = {n: t for n, _, t in plain_res}
        save_set(
            out, work, plain_dir, 'Folders - Plain colors', plain_items,
            'Folders - Plain colors', plain_thumbs, pool, bg_pool, pending,
            build_libraries=build_libraries, already_written=True,
            resolved_folder=plain_resolved, resolved_libraries=libraries_resolved,
            resolved_previews=previews_resolved, bg_sem=bg_sem,
        )
        for c in COLORS:
            want_sheet = c in ('Yellow', 'Blue')
            col_dir = ensure_child(w11, c, w11_resolved)
            col_dir.mkdir(parents=True, exist_ok=True)
            col_resolved = col_dir.resolve()
            sym_res = list(
                pool.map(
                    lambda item, col=c, kt=want_sheet, fd=col_dir, rf=col_resolved: symbol_frames(
                        col, item, kt, fd, rf
                    ),
                    sorted_symbols,
                )
            )
            items = [(n, f) for n, f, _ in sym_res]
            thumbs = {n: t for n, _, t in sym_res if t is not None} if want_sheet else None
            save_set(
                out, work, col_dir, f'Folders - {c}', items,
                f'Folders - {c}' if want_sheet else None, thumbs, pool, bg_pool, pending,
                build_libraries=build_libraries, already_written=True,
                resolved_folder=col_resolved, resolved_libraries=libraries_resolved,
                resolved_previews=previews_resolved, bg_sem=bg_sem,
            )

        # --- Emoji 3D
        groups: dict[str, list[tuple[str, Path]]] = {}
        emoji_assets = dl / 'emoji' / 'assets'
        if emoji_assets.is_dir():
            with os.scandir(emoji_assets) as entries:
                emoji_dirs = [(e.name, e.path) for e in entries if e.is_dir()]
            for discovered in pool.map(discover_emoji, emoji_dirs):
                if discovered is not None:
                    g, emoji_name, png_path = discovered
                    groups.setdefault(g, []).append((emoji_name, png_path))

        def emoji_frames(
            entry: tuple[str, Path], folder: Path, resolved_folder: Path
        ) -> tuple[str, dict[int, tuple[int, bytes]], Image.Image]:
            name, p = entry
            raw_bytes = p.read_bytes()
            with Image.open(io.BytesIO(raw_bytes)) as raw:
                is_passthrough = raw.size == (256, 256) and raw.mode == 'RGBA' and raw.format == 'PNG'
                im = raw if raw.mode == 'RGBA' else raw.convert('RGBA')
                frames, thumb64 = from_image(im, raw_png_256=raw_bytes if is_passthrough else None)
            write_ico(ensure_child(folder, f'{name}.ico', resolved_folder), frames)
            return name, frames, thumb64

        emoji_root = out / '2 Colorful 3D'
        emoji_root.mkdir(parents=True, exist_ok=True)
        emoji_root_resolved = emoji_root.resolve()
        for g, entries in sorted(groups.items()):
            group_dir = ensure_child(emoji_root, g, emoji_root_resolved)
            group_dir.mkdir(parents=True, exist_ok=True)
            group_resolved = group_dir.resolve()
            em_res = list(
                pool.map(
                    lambda entry, fd=group_dir, rf=group_resolved: emoji_frames(entry, fd, rf),
                    sorted(entries),
                )
            )
            items = [(n, f) for n, f, _ in em_res]
            thumbs = {n: t for n, _, t in em_res}
            save_set(
                out, work, group_dir, f'3D - {g}', items,
                f'3D - {g}', thumbs, pool, bg_pool, pending,
                build_libraries=build_libraries, already_written=True,
                resolved_folder=group_resolved, resolved_libraries=libraries_resolved,
                resolved_previews=previews_resolved, bg_sem=bg_sem,
            )

        # --- Windows' own icons as browsable files (preserve exact native frames and positional filenames)
        for label, path in [('imageres', IMAGERES), ('shell32', SHELL32)]:
            d = out / '3 Windows Native' / label
            d.mkdir(parents=True)
            d_resolved = d.resolve()
            items = [(f'{label} {i:03}', f) for i, f in native(path)]
            list(
                pool.map(
                    lambda item, fd=d, rf=d_resolved: write_ico(ensure_child(fd, f'{item[0]}.ico', rf), item[1]),
                    items,
                )
            )
            sheet_path = ensure_child(previews_dir, f'Windows - {label}.png', previews_resolved)
            submit_bg(
                bg_pool,
                pending,
                bg_sem,
                lambda sp=sheet_path, it=items, lb=label: (sheet(sp, it), print(lb, len(it), flush=True)),
            )

        for fut in pending:
            fut.result()


if __name__ == '__main__':
    main()
