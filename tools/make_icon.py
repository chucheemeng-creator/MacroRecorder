from PIL import Image, ImageDraw, ImageFilter
import struct, io, math

SS = 4  # supersampling

def lerp(a, b, t): return tuple(int(round(a[i] + (b[i]-a[i])*t)) for i in range(len(a)))

def rrect_mask(size, box, r):
    m = Image.new('L', size, 0)
    ImageDraw.Draw(m).rounded_rectangle(box, r, fill=255)
    return m

def vgrad(size, box, c1, c2):
    w, h = size
    g = Image.new('RGBA', size, (0,0,0,0))
    d = ImageDraw.Draw(g)
    y0, y1 = box[1], box[3]
    for y in range(int(y0), int(y1)+1):
        t = (y - y0) / max(1, (y1 - y0))
        d.line([(box[0], y), (box[2], y)], fill=lerp(c1, c2, t) + (255,))
    return g

def sparkle(d, cx, cy, R, r, fill):
    pts = []
    for i in range(8):
        a = math.pi/2 * (i//2) + (0 if i % 2 == 0 else math.pi/4) - math.pi/2
        rad = R if i % 2 == 0 else r
        pts.append((cx + rad*math.cos(a), cy + rad*math.sin(a)))
    d.polygon(pts, fill=fill)

def draw(px, detail=True):
    S = px * SS
    k = S / 256.0
    def b(x0, y0, x1, y1): return (x0*k, y0*k, x1*k, y1*k)
    img = Image.new('RGBA', (S, S), (0,0,0,0))
    # 陰影
    if detail:
        sh = Image.new('RGBA', (S, S), (0,0,0,0))
        ImageDraw.Draw(sh).rounded_rectangle(b(28, 52, 236, 248), 48*k, fill=(0,0,0,90))
        sh = sh.filter(ImageFilter.GaussianBlur(8*k))
        img.alpha_composite(sh)
    # 鍵帽側面（深藍）
    base = Image.new('RGBA', (S, S), (0,0,0,0))
    ImageDraw.Draw(base).rounded_rectangle(b(20, 30, 236, 238), 46*k, fill=(22, 66, 128, 255))
    img.alpha_composite(base)
    # 鍵帽頂面（漸層）
    top_box = b(34, 22, 222, 196)
    face = vgrad((S, S), top_box, (96, 160, 238), (44, 108, 196))
    face.putalpha(rrect_mask((S, S), top_box, 38*k))
    img.alpha_composite(face)
    # 頂面上緣高光
    if detail:
        hl = Image.new('RGBA', (S, S), (0,0,0,0))
        ImageDraw.Draw(hl).rounded_rectangle(b(46, 30, 210, 92), 30*k, fill=(255,255,255,46))
        img.alpha_composite(hl)
    # 播放三角形（白）
    d = ImageDraw.Draw(img)
    cx, cy = 128, 110
    tri = [(cx-34, cy-50), (cx-34, cy+50), (cx+50, cy)]
    if not detail:  # 小尺寸：三角形大一點
        tri = [(cx-40, cy-58), (cx-40, cy+58), (cx+58, cy)]
    d.polygon([(x*k, y*k) for x, y in tri], fill=(255,255,255,255))
    # 精靈的閃光（黃）
    if detail:
        sparkle(d, 214*k, 42*k, 46*k, 13*k, (255, 205, 60, 255))
        sparkle(d, 214*k, 42*k, 30*k, 8*k, (255, 236, 150, 255))
        sparkle(d, 176*k, 20*k, 16*k, 5*k, (255, 215, 90, 255))
    return img.resize((px, px), Image.LANCZOS)

sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
imgs = {s: draw(s, detail=s >= 32) for s in sizes}

def dib(im):
    w, h = im.size
    hdr = struct.pack('<IiiHHIIiiII', 40, w, h*2, 1, 32, 0, 0, 0, 0, 0, 0)
    px = im.convert('RGBA').load()
    rows = []
    for y in range(h-1, -1, -1):
        rows.append(b''.join(struct.pack('BBBB', px[x,y][2], px[x,y][1], px[x,y][0], px[x,y][3]) for x in range(w)))
    stride = ((w + 31)//32)*4
    mask = b''
    for y in range(h-1, -1, -1):
        bits = bytearray(stride)
        for x in range(w):
            if px[x,y][3] == 0: bits[x//8] |= 0x80 >> (x % 8)
        mask += bytes(bits)
    return hdr + b''.join(rows) + mask

entries = []
for s in sizes:
    if s >= 256:
        bio = io.BytesIO(); imgs[s].save(bio, 'PNG'); data = bio.getvalue()
    else:
        data = dib(imgs[s])
    entries.append((s, data))
out = struct.pack('<HHH', 0, 1, len(entries))
offset = 6 + 16*len(entries)
dirs = b''; blobs = b''
for s, data in entries:
    dirs += struct.pack('<BBBBHHII', s % 256, s % 256, 0, 0, 1, 32, len(data), offset)
    offset += len(data); blobs += data
open('app.ico', 'wb').write(out + dirs + blobs)

# 預覽：各尺寸 + 淺色 / 深色背景
W = 900
prev = Image.new('RGBA', (W, 420), (245, 246, 248, 255))
dark = Image.new('RGBA', (W, 210), (32, 34, 38, 255))
prev.alpha_composite(dark, (0, 210))
x = 20
for s in [256, 128, 64, 48, 32, 24, 16]:
    for row, y0 in ((0, 0), (1, 210)):
        y = y0 + (210 - s)//2 if s <= 190 else y0 + 10
        im = imgs[s] if s != 256 else imgs[256].resize((190, 190), Image.LANCZOS)
        prev.alpha_composite(im, (x, y0 + (210 - im.size[1])//2))
    x += (190 if s == 256 else s) + 30
prev.convert('RGB').save('preview.png')
# 16 / 32 放大看像素
zoom = Image.new('RGBA', (16*12 + 32*6 + 60, 220), (255,255,255,255))
zoom.alpha_composite(imgs[16].resize((192,192), Image.NEAREST), (10, 14))
zoom.alpha_composite(imgs[32].resize((192,192), Image.NEAREST), (222, 14))
zoom.convert('RGB').save('zoom.png')
print('ok')
