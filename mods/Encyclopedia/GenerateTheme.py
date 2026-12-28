"""Create the original, small raster skin and pictogram atlas used by the mod."""
from pathlib import Path
from PIL import Image, ImageDraw
import math
import random

DATA = Path(__file__).parent / 'data'
S = 3


def surface(name, base, rim, ornate=False, wood=False, size=(128, 48), overlay=False):
    w, h = size
    rng = random.Random(name)
    if overlay:
        im = Image.new('RGBA', size, base)
    else:
        low = Image.new('L', (max(12, w//8), max(8, h//8)))
        low.putdata([rng.randrange(76, 158) for _ in range(low.width * low.height)])
        low = low.resize(size, Image.Resampling.BICUBIC)
        grain = Image.new('L', size)
        grain.putdata([rng.randrange(0, 256) for _ in range(w * h)])
        pixels = []
        for y in range(h):
            for x in range(w):
                v = (low.getpixel((x, y)) - 118) * .075 + (grain.getpixel((x, y)) - 128) * .016
                if wood:
                    v += 1.6 * math.sin(y * .48 + math.sin(x * .03) * 1.5)
                v += 1.5 * (1 - 2 * y / h)
                pixels.append(tuple(max(0, min(255, int(c + v))) for c in base) + (255,))
        im = Image.new('RGBA', size)
        im.putdata(pixels)
    d = ImageDraw.Draw(im)
    if rim:
        d.rounded_rectangle((0, 0, w - 1, h - 1), radius=7, outline=(14, 11, 8), width=2)
        d.rounded_rectangle((2, 2, w - 3, h - 3), radius=6, outline=rim, width=1)
        d.rounded_rectangle((4, 4, w - 5, h - 5), radius=4, outline=tuple(int(c * .44) for c in rim), width=1)
        if ornate:
            for ox, oy, sx, sy in [(4, 4, 1, 1), (w-5, 4, -1, 1), (4, h-5, 1, -1), (w-5, h-5, -1, -1)]:
                def line(coords, fill=rim):
                    d.line([(ox+x*sx, oy+y*sy) for x,y in coords], fill=fill, width=1)
                line([(0,23),(0,12),(5,7),(7,5),(12,0),(23,0)])
                line([(5,16),(5,10),(10,5),(16,5)])
                line([(5,10),(8,13),(13,8),(10,5)])
                line([(0,21),(3,18),(0,15)])
                line([(21,0),(18,3),(15,0)])
    im.save(DATA / f'theme-{name}.png', optimize=True)


def tile():
    """Periodic 256px grain. Interpolation wraps at both axes, including the edges."""
    size = 256
    rng = random.Random('valheim-encyclopedia-background')
    def field(n, amplitude):
        samples = [[rng.uniform(-amplitude, amplitude) for _ in range(n)] for _ in range(n)]
        def at(x, y):
            x, y = x*n/size, y*n/size
            ix, iy = int(x), int(y)
            fx, fy = x-ix, y-iy
            fx, fy = fx*fx*(3-2*fx), fy*fy*(3-2*fy)
            a = samples[iy%n][ix%n]*(1-fx) + samples[iy%n][(ix+1)%n]*fx
            b = samples[(iy+1)%n][ix%n]*(1-fx) + samples[(iy+1)%n][(ix+1)%n]*fx
            return a*(1-fy)+b*fy
        return at
    coarse, fine, small = field(9, 4.5), field(31, 2.8), field(64, 1.6)
    im = Image.new('RGB', (size, size))
    pixels = []
    for y in range(size):
        for x in range(size):
            v = coarse(x,y) + fine(x,y) + small(x,y) + rng.uniform(-1.3,1.3)
            pixels.append(tuple(max(0,min(255,round(c+v))) for c in (29,25,22)))
    im.putdata(pixels)
    im.save(DATA/'theme-background.png', optimize=True)


tile()
# The 9-sliced images contain only the ornament and a uniform translucent tint.
# All grain beneath them is rendered at fixed scale from the seamless tile.
surface('panel', (14, 11, 9, 12), (158, 111, 63), True, size=(64,64), overlay=True)
surface('header', (62, 42, 25, 50), (178, 126, 67), True, size=(64,64), overlay=True)
surface('card', (44, 34, 24, 35), (130, 88, 48), True, size=(64,64), overlay=True)
surface('button', (40, 33, 27), (111, 81, 49), False, True, (128, 48))
surface('hover', (61, 43, 26), (184, 130, 62), False, True, (128, 48))
surface('selected', (104, 68, 29, 166), (218, 164, 77), False, size=(64,48), overlay=True)
surface('input', (20, 17, 15), (131, 93, 53), False, False, (128, 48))
surface('row', (42, 32, 24, 28), None, size=(4,4), overlay=True)

NAMES = ['all','weapon','ammo','armor','tool','accessory','resource','food','build','furniture','station','creature','boss','source','location','biome','effect','guide','favorite','other','attack','ability','mechanic','link','search','raven','sort','compare','quality','weight','shield','durability']
atlas = Image.new('RGBA', (8 * 64, 4 * 64))
G = (222, 174, 108, 255)
H = (248, 212, 150, 255)
M = (160, 112, 62, 255)
T = (0, 0, 0, 0)


def icon(name):
    im = Image.new('RGBA', (64*S,64*S))
    d = ImageDraw.Draw(im)
    def p(points, fill=G, outline=None):
        d.polygon([(round(x*S),round(y*S)) for x,y in points], fill=fill, outline=outline)
    def l(points, fill=G, width=4):
        d.line([(round(x*S),round(y*S)) for x,y in points], fill=fill, width=width*S, joint='curve')
    def e(box, fill=G, outline=None, width=2):
        d.ellipse(tuple(round(x*S) for x in box), fill=fill, outline=outline, width=width*S)
    def rect(box, fill=G, outline=None, width=2):
        d.rectangle(tuple(round(x*S) for x in box), fill=fill, outline=outline, width=width*S)
    def diamond(x,y,r,fill=G): p([(x,y-r),(x+r,y),(x,y+r),(x-r,y)],fill)
    def sword(flip=False):
        def q(seq): return [(64-x if flip else x,y) for x,y in seq]
        p(q([(11,9),(22,14),(48,42),(43,47),(15,22)]),G); l(q([(15,13),(44,43)]),H,1)
        l(q([(35,43),(48,31)]),G,4); l(q([(43,42),(54,53)]),M,5)
        p(q([(49,51),(54,47),(59,52),(54,57)]),G)
    def tree(x,y,q=1):
        p([(x,y-24*q),(x-10*q,y-8*q),(x-5*q,y-8*q),(x-13*q,y+4*q),(x-5*q,y+4*q),(x-5*q,y+9*q),(x+5*q,y+9*q),(x+5*q,y+4*q),(x+13*q,y+4*q),(x+5*q,y-8*q),(x+10*q,y-8*q)])
    def spark(x,y,r): p([(x,y-r),(x+r*.23,y-r*.22),(x+r,y),(x+r*.23,y+r*.22),(x,y+r),(x-r*.23,y+r*.22),(x-r,y),(x-r*.23,y-r*.22)])
    if name in ('weapon','attack'): sword(); sword(True)
    elif name=='ammo':
        for off in (-11,5,20):
            l([(12+off,52),(42+off,14)],G,3); p([(36+off,17),(48+off,7),(46+off,23)]); l([(12+off,50),(20+off,50)],M,3); l([(12+off,50),(12+off,42)],M,3)
    elif name=='armor':
        p([(11,48),(10,27),(18,16),(27,11),(37,11),(47,16),(54,27),(53,48),(40,53),(39,36),(25,36),(24,53)],G); p([(15,28),(22,18),(32,15),(42,18),(49,28)],M); p([(19,31),(28,31),(26,35),(19,35)],T); p([(36,31),(45,31),(45,35),(38,35)],T); l([(32,15),(32,32)],H,3)
    elif name=='tool':
        l([(19,53),(43,17)],M,7); p([(14,15),(43,9),(53,17),(45,26),(35,20),(19,30),(10,28)]); l([(17,16),(41,12),(49,17)],H,2)
    elif name=='accessory':
        e((14,21,50,57),None,G,5); p([(22,15),(28,6),(40,6),(46,15),(35,26),(27,25)],G); p([(29,10),(39,10),(42,15),(35,21),(26,15)],M)
    elif name in ('resource','source'):
        for x,y in ((10,35),(31,38),(23,17)):
            p([(x,y),(x+15,y-4),(x+25,y+4),(x+25,y+14),(x+11,y+20),(x,y+11)],G); p([(x,y),(x+15,y-4),(x+25,y+4),(x+11,y+10)],H); p([(x+11,y+10),(x+25,y+4),(x+25,y+14),(x+11,y+20)],M)
    elif name=='food':
        e((8,31,56,47),G); p([(10,39),(19,53),(45,53),(54,39)],G); e((10,32,54,39),M); l([(19,30),(16,24),(21,19),(19,12)],H,3); l([(32,28),(29,21),(33,16),(31,8)],H,3); l([(44,30),(40,23),(45,17)],H,3)
    elif name=='build':
        p([(8,33),(32,10),(56,33),(50,37),(32,20),(14,37)]); rect((16,33,48,54),G); rect((27,39,37,54),T); rect((20,36,24,44),M); l([(12,26),(32,6),(52,26)],H,3)
    elif name=='furniture':
        l([(16,9),(16,54)],G,5); l([(20,15),(44,15),(45,36),(18,36)],G,5); l([(20,43),(47,43)],H,5); l([(43,43),(48,56)],G,5); l([(18,43),(11,56)],G,5)
    elif name=='station':
        p([(7,17),(57,17),(53,27),(43,30),(39,39),(40,46),(53,49),(53,54),(11,54),(11,49),(25,46),(25,38),(13,32)],G); l([(10,18),(54,18)],H,3); p([(28,39),(37,39),(38,46),(27,46)],M)
    elif name in ('creature','boss'):
        if name=='creature':
            for flip in (False,True):
                def q(seq): return [(64-x if flip else x,y) for x,y in seq]
                l(q([(27,27),(17,19),(12,6)]),G,4); l(q([(17,19),(5,19),(2,12)]),G,3); l(q([(17,17),(24,8)]),G,3)
        else: p([(14,28),(5,9),(21,19),(25,30)]); p([(50,28),(59,9),(43,19),(39,30)])
        p([(16,27),(24,20),(40,20),(48,27),(45,41),(36,55),(28,55),(19,41)],G); p([(21,30),(29,32),(25,38),(20,36)],T); p([(43,30),(35,32),(39,38),(44,36)],T); diamond(32,43,4,M)
    elif name=='location':
        p([(4,51),(20,18),(32,39),(44,9),(60,51)]); p([(12,43),(20,27),(25,37),(20,34),(15,39)],T); p([(30,43),(44,17),(53,41),(44,34),(39,36)],T); l([(7,54),(57,54)],M,2)
    elif name=='biome': tree(15,41,.8); tree(34,37,1.15); tree(51,44,.68)
    elif name in ('effect','ability'): spark(31,30,23); spark(51,12,8); spark(12,48,8); diamond(45,48,4,M)
    elif name=='guide':
        p([(5,13),(17,9),(31,16),(32,51),(18,45),(5,48)],G); p([(59,13),(47,9),(33,16),(32,51),(46,45),(59,48)],G); l([(9,17),(18,15),(26,20)],M,2); l([(9,25),(18,23),(26,28)],M,2); l([(38,20),(46,15),(55,17)],M,2); l([(38,28),(46,23),(55,25)],M,2); l([(32,18),(32,52)],H,2)
    elif name in ('favorite','quality'):
        p([(32+math.sin(i*math.pi/5)* (25 if i%2==0 else 10),32-math.cos(i*math.pi/5)*(25 if i%2==0 else 10)) for i in range(10)])
    elif name=='mechanic':
        p([(32+math.sin(i*math.pi/8)*(26 if i%2==0 else 19),32+math.cos(i*math.pi/8)*(26 if i%2==0 else 19)) for i in range(16)]); e((22,22,42,42),T); e((27,27,37,37),M)
    elif name=='link':
        l([(24,43),(18,49),(10,47),(7,39),(11,33),(25,19),(33,17),(40,23)],G,6); l([(40,21),(46,15),(54,17),(57,25),(53,31),(39,45),(31,47),(24,41)],G,6); l([(25,39),(39,25)],H,4)
    elif name=='search': e((9,9,40,40),None,G,5); l([(35,35),(54,54)],G,6)
    elif name=='raven':
        p([(9,51),(19,39),(12,35),(25,31),(28,21),(36,12),(45,8),(53,12),(55,19),(63,24),(51,25),(45,36),(32,44),(23,51),(16,55)],G); p([(26,32),(42,20),(39,33),(29,41),(17,46)],M); l([(29,43),(30,55),(22,59)],G,3); l([(36,42),(37,55),(45,55)],G,3); e((47,15,51,19),T); l([(23,43),(39,27)],H,1)
    elif name=='sort':
        for y,x in ((16,23),(32,43),(48,28)): l([(8,y),(56,y)],G,3); diamond(x,y,6,H)
    elif name=='compare':
        l([(32,9),(32,54)],G,4); l([(19,54),(45,54)],G,4); l([(10,18),(54,18)],G,3)
        for x in (16,48): l([(x,18),(x-10,40),(x+10,40),(x,18)],G,2); p([(x-11,40),(x+11,40),(x+6,47),(x-6,47)])
    elif name=='weight':
        e((24,6,40,23),None,G,4); p([(19,21),(45,21),(54,56),(10,56)],G); l([(27,36),(36,36),(36,45),(27,45)],M,3)
    elif name in ('shield','durability'):
        p([(32,6),(53,15),(50,40),(32,57),(14,40),(11,15)],G); p([(32,12),(47,19),(44,38),(32,49),(20,38),(17,19)],M); l([(32,19),(32,39)],H,4); l([(23,29),(41,29)],H,4)
    elif name=='all':
        for x,y in ((19,19),(45,19),(19,45),(45,45)): diamond(x,y,10)
    else: diamond(32,32,26); diamond(32,32,17,M); diamond(32,32,8,H)
    return im.resize((64,64),Image.Resampling.LANCZOS)


for i, name in enumerate(NAMES):
    atlas.alpha_composite(icon(name), ((i % 8) * 64, (i // 8) * 64))
atlas.save(DATA / 'theme-pictograms.png', optimize=True)
