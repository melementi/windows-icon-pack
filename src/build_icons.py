# Generates the icon pack. Normally run by build.ps1, which also downloads the sources.
# Usage: python build_icons.py <work folder> <new output folder>
#   <work folder> must contain dl\emoji (microsoft/fluentui-emoji) and dl\sys (microsoft/fluentui-system-icons).
import ctypes, io, json, re, shutil, struct, subprocess, sys
from ctypes import wintypes as W
from pathlib import Path
from PIL import Image, ImageDraw, ImageFilter, ImageFont
import resvg_py

S = Path(sys.argv[1]); DL = S/'dl'; OUT = Path(sys.argv[2])
(S/'work').mkdir(exist_ok=True)
k = ctypes.WinDLL('kernel32', use_last_error=True)
k.LoadLibraryExW.restype = W.HMODULE; k.LoadLibraryExW.argtypes = [W.LPCWSTR, W.HANDLE, W.DWORD]
ENUM = ctypes.WINFUNCTYPE(W.BOOL, W.HMODULE, ctypes.c_void_p, ctypes.c_void_p, ctypes.c_void_p)
k.EnumResourceNamesW.argtypes = [W.HMODULE, ctypes.c_void_p, ENUM, ctypes.c_void_p]
k.FindResourceW.restype = W.HANDLE; k.FindResourceW.argtypes = [W.HMODULE, ctypes.c_void_p, ctypes.c_void_p]
k.LoadResource.restype = W.HANDLE; k.LoadResource.argtypes = [W.HMODULE, W.HANDLE]
k.LockResource.restype = ctypes.c_void_p; k.LockResource.argtypes = [W.HANDLE]
k.SizeofResource.argtypes = [W.HMODULE, W.HANDLE]
k.BeginUpdateResourceW.restype = W.HANDLE; k.BeginUpdateResourceW.argtypes = [W.LPCWSTR, W.BOOL]
k.UpdateResourceW.argtypes = [W.HANDLE, ctypes.c_void_p, ctypes.c_void_p, W.WORD, ctypes.c_char_p, W.DWORD]
k.EndUpdateResourceW.argtypes = [W.HANDLE, W.BOOL]

def res(h, typ, name):
    r = k.FindResourceW(h, name, typ)
    return ctypes.string_at(k.LockResource(k.LoadResource(h, r)), k.SizeofResource(h, r))

def native(path):
    """Yield (index, {size: PNG/BMP payload}) for each icon group, best depth per size."""
    h = k.LoadLibraryExW(path, None, 0x22)
    names = []
    def cb(m, t, n, p):
        names.append(n if n < 65536 else ctypes.create_unicode_buffer(ctypes.wstring_at(n))); return True
    k.EnumResourceNamesW(h, 14, ENUM(cb), None)
    for i, n in enumerate(names):
        g = res(h, 14, n); best = {}
        for j in range(struct.unpack_from('<H', g, 4)[0]):
            w, _, _, _, _, bits, _, rid = struct.unpack_from('<BBBBHHIH', g, 6+14*j)
            w = w or 256
            if w not in best or bits > best[w][0]: best[w] = (bits, rid)
        yield i, {w: (b, res(h, 3, r)) for w, (b, r) in best.items()}

def decode(w, bits, data):
    one = struct.pack('<HHHBBBBHHII', 0, 1, 1, w % 256, w % 256, 0, 0, 1, bits, len(data), 22) + data
    return Image.open(io.BytesIO(one)).convert('RGBA')

def png(im):
    b = io.BytesIO(); im.save(b, 'PNG'); return b.getvalue()

def write_ico(path, frames):
    off = 6 + 16*len(frames); head = struct.pack('<HHH', 0, 1, len(frames)); body = b''
    for w, (bits, d) in sorted(frames.items()):
        head += struct.pack('<BBBBHHII', w % 256, w % 256, 0, 0, 1, bits, len(d), off); off += len(d); body += d
    path.write_bytes(head + body)

SIZES = [16, 20, 24, 32, 40, 48, 64, 256]
def from_image(im):
    side = max(im.size); sq = Image.new('RGBA', (side, side)); sq.paste(im, ((side-im.width)//2, (side-im.height)//2))
    return {s: (32, png(sq.resize((s, s), Image.LANCZOS))) for s in SIZES}

csc = r'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
def make_dll(path, icons):
    def entry(typ, name, d):
        return struct.pack('<IIHHHHIHHII', len(d), 32, 0xFFFF, typ, 0xFFFF, name, 0, 0x1030, 0, 0, 0) + d + bytes(-len(d) % 4)
    blob = struct.pack('<IIHHHHIHHII', 0, 32, 0xFFFF, 0, 0xFFFF, 0, 0, 0, 0, 0, 0); rid = 1
    for gid, frames in enumerate(icons, 1):
        grp = struct.pack('<HHH', 0, 1, len(frames))
        for w, (bits, d) in sorted(frames.items()):
            blob += entry(3, rid, d)
            grp += struct.pack('<BBBBHHIH', w % 256, w % 256, 0, 0, 1, bits, len(d), rid); rid += 1
        blob += entry(14, gid, grp)
    assert rid < 65536
    res_file = S/'work'/'icons.res'; res_file.write_bytes(blob)
    src = S/'work'/'empty.cs'; src.write_text('')
    subprocess.run([csc, '/nologo', '/target:library', f'/win32res:{res_file}', f'/out:{path}', str(src)], check=True)

def sheet(path, items):
    font = ImageFont.truetype('segoeui.ttf', 11); cols = 12; cw, ch = 96, 92
    im = Image.new('RGB', (cols*cw, ((len(items)+cols-1)//cols)*ch), (249, 249, 249)); d = ImageDraw.Draw(im)
    for i, (name, frames) in enumerate(items):
        x, y = i % cols*cw, i//cols*ch
        w = min(frames, key=lambda s: abs(s-64)); ic = decode(w, *frames[w]).resize((64, 64), Image.LANCZOS)
        im.paste(ic, (x+16, y+6), ic); d.text((x+48, y+80), name[:16], fill=(30, 30, 30), font=font, anchor='mm')
    im.save(path)

def save_set(folder, dllname, items, sheetname=None):
    folder.mkdir(parents=True, exist_ok=True)
    for name, frames in items: write_ico(folder/f'{name}.ico', frames)
    make_dll(OUT/'Libraries'/f'{dllname}.dll', [f for _, f in items])
    if sheetname: sheet(OUT/'Previews'/f'{sheetname}.png', items)
    print(dllname, len(items), flush=True)

(OUT/'Libraries').mkdir(parents=True); (OUT/'Previews').mkdir()

# --- Windows 11 folders
imageres = r'C:\Windows\SystemResources\imageres.dll.mun'
allres = list(native(imageres))
base = {w: decode(w, *f) for w, f in allres[3][1].items()}

# name: (hue 0-360 or None, saturation multiplier, value gamma, value multiplier)
COLORS = {'Yellow': None, 'Orange': (26, 1.1, 1, 1), 'Red': (2, .95, 1, .96), 'Pink': (335, .75, .8, 1),
          'Purple': (265, .72, 1, .97), 'Blue': (210, 1.0, 1, .98), 'Teal': (180, .95, 1, .86),
          'Green': (130, .78, 1, .84), 'Brown': (25, .85, 1, .66), 'Gray': (215, .12, 1, .84),
          'White': (215, .05, .35, 1), 'Black': (220, .12, 1, .36)}

def recolor(im, c):
    if not c: return im.copy()
    hue, sm, gam, vm = c
    h, s, v = im.convert('RGB').convert('HSV').split()
    base_h = 44  # hue of the stock yellow; keep its shading spread
    h = h.point(lambda x: int((x + (hue-base_h)*255/360)) % 256)
    s = s.point(lambda x: min(255, int(x*sm)))
    v = v.point(lambda x: min(255, int(255*(x/255)**gam*vm)))
    out = Image.merge('HSV', (h, s, v)).convert('RGBA'); out.putalpha(im.getchannel('A')); return out

def symbol_path(n):
    for size in (48, 24):
        hit = list((DL/'sys'/'assets').glob(f'*/SVG/ic_fluent_{n}_{size}_filled.svg'))
        if hit: return hit[0]

_cache = {}
def glyph(n, size):
    if (n, size) not in _cache:
        svg = symbol_path(n).read_text()
        data = resvg_py.svg_to_bytes(svg_string=svg, width=size, height=size)
        _cache[n, size] = Image.open(io.BytesIO(bytes(data))).convert('RGBA').getchannel('A')
    return _cache[n, size]

INK = {'Yellow': (150, 98, 0), 'White': (95, 105, 120)}
def stamp(im, n, color):
    w = im.width; size = round(w*(.56 if w < 32 else .40))
    a = glyph(n, size); box = ((w-size)//2, round(w*.57-size/2))
    out = im.copy(); layer = Image.new('RGBA', im.size)
    layer.paste(Image.new('RGBA', a.size, INK.get(color, (255, 255, 255))+(255,)), box, a)
    out.alpha_composite(layer); return out

def frames_of(color, sym=None):
    out = {}
    for w, im in base.items():
        x = recolor(im, COLORS[color])
        if sym: x = stamp(x, sym, color)
        out[w] = (32, png(x))
    return out

SYMBOLS = {'Documents': 'document_text', 'Pictures': 'image', 'Photos-Camera': 'camera', 'Videos': 'video',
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
 'Pending': 'clock', 'Temp': 'timer', 'Gifts': 'gift', 'Fonts': 'text_font', 'Print': 'print', 'Phone': 'phone'}
missing = [k_ for k_, v in SYMBOLS.items() if not symbol_path(v)]
print('missing symbols:', missing)
SYMBOLS = {a: b for a, b in SYMBOLS.items() if a not in missing}

W11 = OUT/'1 Win11 Folders'
save_set(W11/'Plain colors', 'Folders - Plain colors', [(c, frames_of(c)) for c in COLORS], 'Folders - Plain colors')
for c in COLORS:
    save_set(W11/c, f'Folders - {c}', [(n, frames_of(c, s)) for n, s in sorted(SYMBOLS.items())],
             f'Folders - {c}' if c in ('Yellow', 'Blue') else None)

# --- Emoji 3D
groups = {}
for meta in (DL/'emoji'/'assets').glob('*/metadata.json'):
    d = meta.parent
    p = list(d.glob('3D/*.png')) or list(d.glob('Default/3D/*.png'))
    if p:
        g = json.loads(meta.read_text(encoding='utf-8'))['group']
        groups.setdefault(g.replace('&', 'and'), []).append((d.name, p[0]))
for g, items in sorted(groups.items()):
    save_set(OUT/'2 Colorful 3D'/g, f'3D - {g}', [(n, from_image(Image.open(p).convert('RGBA'))) for n, p in sorted(items)], f'3D - {g}')

# --- Windows' own icons as browsable files
for label, path in [('imageres', imageres), ('shell32', r'C:\Windows\SystemResources\shell32.dll.mun')]:
    d = OUT/'3 Windows Native'/label; d.mkdir(parents=True)
    items = [(f'{label} {i:03}', f) for i, f in native(path)]
    for n, f in items: write_ico(d/f'{n}.ico', f)
    sheet(OUT/'Previews'/f'Windows - {label}.png', items); print(label, len(items))
