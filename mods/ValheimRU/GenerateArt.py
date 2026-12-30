"""Rebuild the original game meshes and inventory renders in Blender 4.5.

blender --background --python GenerateArt.py
"""

import gzip
import math
import struct
from pathlib import Path

import bpy
from mathutils import Vector


OUT = Path(__file__).parent / "art"
RAW_ICONS = OUT.parents[1].parent / "work" / "art-renders"
OUT.mkdir(exist_ok=True)
RAW_ICONS.mkdir(parents=True, exist_ok=True)
MATERIALS = {
    "bronze": ("9a6434", .58, .38), "gilt": ("dfa95e", .62, .43),
    "copper": ("b56849", .54, .38), "verdigris": ("537f70", .24, .65),
    "iron": ("4b4648", .60, .46), "steel": ("a7a5a1", .68, .47),
    "leather": ("51352b", .03, .86), "hide": ("805635", .02, .87),
    "thread": ("c0a57b", .01, .93), "linen": ("a89371", .01, .93),
    "wool": ("682e30", .02, .90), "trim": ("a24f44", .01, .89),
    "blackwood": ("41302b", .02, .78), "char": ("302d32", .03, .82),
    "bone": ("d6bb8f", .04, .68), "flint": ("41444f", .24, .41),
    "crystal": ("69516d", .20, .34), "violet": ("996e9d", .18, .32),
    "green": ("56795d", .25, .48), "ember": ("b34738", .22, .42),
    "ivory": ("ece0bb", .08, .68), "plum": ("382435", .02, .85),
    "raven": ("2c2832", .03, .78), "quill": ("43404d", .05, .72),
    "flight": ("292a37", .10, .78), "beak": ("19191e", .05, .61),
    "banner_blue": ("344957", .02, .91), "banner_olive": ("49523b", .02, .91),
    "banner_red": ("6d403c", .02, .91), "banner_mist": ("544557", .02, .91),
    "banner_brown": ("66513c", .02, .91), "banner_frost": ("5d7179", .02, .91),
    "banner_ocean": ("3b6260", .02, .91), "banner_ash": ("4e383b", .02, .91),
}


def rgb(key):
    color = MATERIALS[key][0]
    return tuple(int(color[i:i + 2], 16) / 255 for i in (0, 2, 4))


def material(key):
    mat = bpy.data.materials.get(key) or bpy.data.materials.new(key)
    mat.diffuse_color = (*[v ** 2.2 for v in rgb(key)], 1)
    return mat


def finish(obj, key):
    obj.data.materials.append(material(key))
    return obj


def mesh(key, verts, faces):
    data = bpy.data.meshes.new(key)
    data.from_pydata(verts, [], faces)
    data.update()
    obj = bpy.data.objects.new(key, data)
    bpy.context.collection.objects.link(obj)
    return finish(obj, key)


def box(key, at, size, bevel=.006, angle=0):
    bpy.ops.mesh.primitive_cube_add(size=1, location=at)
    obj = bpy.context.object
    for vert in obj.data.vertices:
        vert.co = Vector(a * b for a, b in zip(vert.co, size))
    obj.rotation_euler.z = angle
    if bevel:
        mod = obj.modifiers.new("Edge bevel", "BEVEL")
        mod.width = bevel
        mod.segments = 2
    return finish(obj, key)


def ball(key, at, size, subdivisions=2):
    bpy.ops.mesh.primitive_ico_sphere_add(subdivisions=subdivisions, radius=1, location=at)
    obj = bpy.context.object
    obj.scale = size
    return finish(obj, key)


def rod(key, start, end, r0, r1=None, sides=10):
    start, end = Vector(start), Vector(end)
    delta = end - start
    bpy.ops.mesh.primitive_cone_add(vertices=sides, radius1=r0, radius2=r0 if r1 is None else r1,
                                   depth=delta.length, location=(end + start) / 2)
    obj = bpy.context.object
    obj.rotation_euler = delta.to_track_quat("Z", "Y").to_euler()
    return finish(obj, key)


def cord(key, points, radius, closed=False):
    curve = bpy.data.curves.new(key, "CURVE")
    curve.dimensions = "3D"
    curve.bevel_depth = radius
    curve.bevel_resolution = 2
    line = curve.splines.new("POLY")
    line.points.add(len(points) - 1)
    for point, co in zip(line.points, points):
        point.co = (*co, 1)
    line.use_cyclic_u = closed
    obj = bpy.data.objects.new(key, curve)
    bpy.context.collection.objects.link(obj)
    return finish(obj, key)


def torus(key, at, major, minor, facing=False, segments=32):
    bpy.ops.mesh.primitive_torus_add(major_segments=segments, minor_segments=10,
                                    location=at, major_radius=major, minor_radius=minor)
    obj = bpy.context.object
    if facing:
        obj.rotation_euler.x = math.pi / 2
    return finish(obj, key)


def plaque(key, points, back=.028, front=-.035):
    verts = [(x, y, z) for y in (front, back) for x, z in points]
    n = len(points)
    obj = mesh(key, verts, [tuple(range(n)), tuple(reversed(range(n, n * 2)))] +
               [(i, n + i, n + (i + 1) % n, (i + 1) % n) for i in range(n)])
    mod = obj.modifiers.new("Bevel", "BEVEL")
    mod.width = .004
    mod.segments = 1
    return obj


def rune(key, lines, x, y, z, s):
    for line in lines:
        cord(key, [(x + a * s, y, z + b * s) for a, b in line], s * .072)


def feather(key, root, tip, breadth, depth):
    a, b = Vector(root), Vector(tip)
    side = (b - a).cross(Vector((0, 0, 1))).normalized() * breadth
    middle = a.lerp(b, .44)
    ridge = middle + Vector((0, 0, depth))
    return mesh(key, [a, middle + side, b, middle - side, ridge, middle - Vector((0, 0, depth))],
                [(0, 1, 4), (1, 2, 4), (2, 3, 4), (3, 0, 4),
                 (1, 0, 5), (2, 1, 5), (3, 2, 5), (0, 3, 5)])


def knee(x, z, scale):
    contour = [(-.09, -.115), (.054, -.126), (.093, -.07), (.103, .062),
               (.064, .129), (-.043, .142), (-.095, .081), (-.109, -.026)]
    outline = [(x + a * scale, z + b * scale) for a, b in contour]
    plaque("leather", outline, .052, -.035)
    plaque("bronze", [(x + a * scale * .82, z + b * scale * .85) for a, b in contour], .012, -.064)
    cord("gilt", [(x + a * scale * .79, -.067, z + b * scale * .82) for a, b in contour], .004, True)
    for xx in (-.055, .055):
        for zz in (-.075, .075):
            ball("gilt", (x + xx * scale, -.070, z + zz * scale), (.010, .008, .010), 1)
    rune("verdigris", [[(-1, -.5), (0, .6), (1, -.5)], [(-.7, -.85), (0, -.26), (.7, -.85)]],
         x, -.071, z, .038 * scale)
    for height in (-.056, .054):
        box("hide", (x, .044, z + height * scale), (.27 * scale, .032, .027))
        box("iron", (x + .115 * scale, .042, z + height * scale), (.042, .046, .044))


def knees():
    knee(-.12, .15, .95)
    knee(.11, .13, 1)


def ring():
    torus("copper", (0, .012, .104), .076, .017, True)
    torus("gilt", (0, -.001, .104), .077, .004, True)
    plaque("bronze", [(-.054, .165), (-.039, .218), (.037, .218), (.058, .168), (.007, .149)], .016, -.039)
    ball("verdigris", (0, -.039, .184), (.035, .024, .031), 1)
    rune("ivory", [[(-.8, -.4), (0, .55), (.8, -.4)]], 0, -.063, .183, .022)


def winged_step():
    torus("bronze", (0, -.01, .146), .054, .012, True)
    for side in (-1, 1):
        for i in range(5):
            feather("gilt" if i % 2 == 0 else "bronze",
                    (side * .025, .014, .135 + i * .013),
                    (side * (.222 - .022 * i), .058 + i * .011, .285 - .013 * i),
                    .016, .009)
    ball("verdigris", (0, -.029, .146), (.039, .027, .045), 1)
    torus("iron", (0, 0, .243), .029, .006, True)


def odin():
    shape = [(-.137, .013), (.12, .013), (.124, .205), (.078, .296), (-.001, .327), (-.084, .278), (-.123, .19)]
    plaque("blackwood", shape, .066, -.052)
    plaque("iron", [(-.11, .015), (.106, .015), (.111, .071), (-.11, .069)], .071, -.06)
    plaque("steel", [(-.115, .181), (-.077, .262), (0, .291), (.087, .245), (.108, .179),
                     (.055, .193), (.003, .149), (-.04, .195)], -.039, -.071)
    for side in (-1, 1):
        for i in range(3):
            cord("bone" if i == 1 else "hide",
                 [(side * (.03 + .026 * i), -.063, .15), (side * .07, -.069, .108 - .014 * i),
                  (side * (.038 + .025 * i), -.069, .075)], .005)
    ball("gilt", (-.049, -.077, .185), (.029, .009, .014), 1)
    box("char", (.044, -.077, .188), (.057, .008, .018), angle=.13)
    rune("gilt", [[(0, -1), (0, 1), (-.6, .35)], [(0, 1), (.6, .35)]], 0, -.078, .242, .031)


def loki():
    torus("iron", (0, .009, .345), .024, .006, True)
    points = [(-.074, .063), (-.118, .131), (-.061, .275), (0, .319), (.078, .255), (.102, .139), (.047, .07)]
    plaque("iron", points, .029, -.026)
    ball("green", (0, -.033, .178), (.063, .034, .094), 1)
    for side in (-1, 1):
        spiral = [(side * (.055 + .066 * math.sin(t * .21)), -.063 - .007 * math.cos(t * .27),
                   .099 + t * .0068) for t in range(31)]
        cord("steel", spiral, .012)
        ball("steel", spiral[-1], (.026, .016, .019), 1)
        ball("ember", (spiral[-1][0], -.084, spiral[-1][2] + .003), (.008, .005, .006), 1)


def glass():
    contour = [(-.093, .99), (-.144, 2.16), (-.055, 3.18), (.092, 2.81), (.126, 1.65), (.041, .74)]
    plaque("iron", [(x, z * .093) for x, z in contour], .043, -.029)
    ball("crystal", (-.008, -.028, .179), (.105, .055, .102), 1)
    ball("violet", (.037, -.062, .212), (.045, .032, .050), 1)
    for i, height in enumerate((.119, .178, .236)):
        cord("iron", [(-.115 + i * .025, -.024, height + .014),
                      (-.071, -.083, height), (.048, -.091, height - .019), (.099, -.031, height - .034)],
             .009)
    rune("plum", [[(-.8, -.8), (.2, -.15), (-.25, .2), (.4, 1)]], -.017, -.085, .191, .042)
    torus("iron", (-.008, 0, .317), .03, .007, True)


def berserker():
    shape = [(-.103, .263), (-.098, .18), (-.04, .095), (.11, .028), (.058, .114), (.055, .195), (.073, .267)]
    plaque("bone", shape, .035, -.049)
    plaque("char", [(-.077, .207), (-.006, .187), (.038, .202), (.06, .261), (-.1, .265)], .043, -.055)
    torus("iron", (-.018, 0, .288), .039, .010, True)
    for i in range(3):
        z = .194 + i * .021
        cord("iron", [(-.098, -.027, z + .009), (-.06, -.066, z),
                      (.027, -.067, z - .012), (.063, -.022, z)], .007)
    rune("ember", [[(-.6, -.9), (.1, -.3), (-.4, .05), (.35, .9)]], -.026, -.052, .141, .037)


def blood_thimble():
    rod("copper", (0, 0, .026), (0, 0, .202), .081, .053, 16)
    rod("bronze", (0, 0, .025), (0, 0, .044), .086, .083, 18)
    ball("char", (0, 0, .199), (.057, .057, .026))
    for i in range(12):
        a = i * math.tau / 12
        ball("bronze", (.064 * math.cos(a), .064 * math.sin(a), .144), (.006, .006, .006), 1)
    coil = [((.077 - .00025 * i) * math.cos(i * .34),
             (.077 - .00025 * i) * math.sin(i * .34), .066 + .00082 * i) for i in range(65)]
    cord("ember", coil, .007)
    ball("ember", (.016, -.006, .225), (.020, .017, .011), 1)


def fabric(key, width, length, point):
    cols, rows = 12, 24
    verts = [point((u / cols - .5) * width, (v / rows - .5) * length)
             for v in range(rows + 1) for u in range(cols + 1)]
    faces = [(j, j + 1, j + cols + 2, j + cols + 1)
             for r in range(rows) for c in range(cols) for j in [r * (cols + 1) + c]]
    obj = mesh(key, verts, faces)
    mod = obj.modifiers.new("Fabric thickness", "SOLIDIFY")
    mod.thickness = .013
    for face in obj.data.polygons:
        face.use_smooth = True
    return obj


def bed():
    def shell(x, y):
        edge = max(0, 1 - (x / .47) ** 6) * max(0, 1 - ((y + .24) / .77) ** 10)
        return x, y, .064 + .093 * edge + .009 * math.cos((y + .25) * 55) * edge

    fabric("hide", .97, 1.98, lambda x, y: (x, y, .027 + .018 * math.cos(x * 5 + y * 2)))
    fabric("wool", .91, 1.51, lambda x, y: shell(x, y - .20))
    ball("linen", (-.037, .685, .086), (.39, .244, .119), 3)
    for side in (-1, 1):
        cord("trim", [shell(side * .435, -.95 + j * 1.47 / 35) for j in range(36)], .012)
        for j in range(36):
            y = -.93 + j * .04
            x, _, z = shell(side * .431, y)
            cord("thread", [(x - .018, y, z + .014), (x + .012, y + .02, z + .011)], .0032)
    for y in (-.77, -.72, .386, .439):
        cord("thread", [(x, y, z + .009) for x, _, z in [shell(-.423 + j * .846 / 22, y) for j in range(23)]], .004)
    for x in (-.28, 0, .28):
        points = [(x - .062, -.56), (x, -.50), (x + .062, -.56), (x, -.62)]
        cord("trim", [(a, b, shell(a, b)[2] + .007) for a, b in points], .008, True)
    for side in (-1, 1):
        cord("thread", [(side * .337, .535 + j * .295 / 12, .125 + .010 * math.sin(j)) for j in range(13)], .005)


def rolled_bed():
    radius = .112
    rod("wool", (-.233, 0, .121), (.234, 0, .121), radius, .105, 24)
    for side in (-1, 1):
        cord("linen", [(side * (.238 + .002 * math.sin(i * .4)),
                        (radius - i * .00103) * math.cos(i * .24),
                        .122 + (radius - i * .00103) * math.sin(i * .24)) for i in range(98)], .006)
    for x in (-.152, .152):
        band = torus("leather", (x, 0, .121), .11, .012)
        band.rotation_euler.y = math.pi / 2
        band.scale.z = 2.2
        box("bronze", (x, -.082, .205), (.057, .028, .019))
        box("char", (x, -.090, .217), (.029, .011, .007))
    cord("hide", [(-.15, .016, .216), (-.083, .016, .284), (.08, .016, .284), (.148, .023, .217)], .014)


def raven_body():
    ball("raven", (0, .047, .025), (.147, .327, .131), 3)
    ball("quill", (0, -.147, .073), (.116, .158, .124))
    ball("raven", (0, -.261, .133), (.103, .124, .090))
    rod("beak", (0, -.320, .126), (0, -.463, .089), .060, .003, 5)
    for side in (-1, 1):
        ball("ember", (side * .085, -.317, .159), (.016, .013, .014), 1)
        for i in range(3):
            feather("quill" if i % 2 == 0 else "flight", (side * .041, .24, .017),
                    (side * (.054 + i * .043), .57 - i * .033, -.048), .035, .012)


def raven_wing(side):
    wing = ball("raven", (side * .224, -.005, 0), (.287, .155, .045))
    wing.rotation_euler.z = side * -.16
    for i in range(11):
        x = .10 + i * .042
        feather("flight" if i % 3 else "quill", (side * x, -.066, .004),
                (side * (x + .023 + i * .017), .238 - i * .010, -.037), .041 - i * .0012, .010)


def banner(color, glyph):
    head = .04

    def depth(x, v):
        return -.11 + .045 * math.sin(x * 13 + v * 3.4) * v + .027 * math.cos(x * 12)

    def cloth(x, v):
        length = 1.68 + .26 * abs(x) - .42 * max(0, 1 - abs(x) / .16)
        return x * (1 - .075 * v), depth(x, v), head - v * length

    cols, rows = 12, 8
    points = [cloth((c / cols - .5) * .83, r / rows)
              for r in range(rows + 1) for c in range(cols + 1)]
    faces = [(j, j + cols + 1, j + cols + 2, j + 1)
             for r in range(rows) for c in range(cols) for j in [r * (cols + 1) + c]]
    obj = mesh(color, points, faces)
    thickness = obj.modifiers.new("Hem thickness", "SOLIDIFY")
    thickness.thickness = .011
    rod("blackwood", (0, -.024, -1.86), (0, -.024, head + .27), .035, .043, 8)
    rod("bronze", (0, -.024, -1.94), (0, -.024, -1.78), .012, .044, 8)
    rod("bronze", (0, -.024, head + .19), (0, -.024, head + .32), .047, .004, 8)
    rod("blackwood", (-.53, -.125, head + .036), (.53, -.125, head + .036), .033, .030, 8)
    for sign in (-1, 1):
        rod("bronze", (sign * .42, -.125, head + .036), (sign * .51, -.125, head + .036), .038, .034, 8)
        ball("bronze", (sign * .54, -.125, head + .036), (.045, .032, .032), 1)
        for x in (sign * .388, sign * .329):
            cord("thread", [(a, b - .013, c) for a, b, c in [cloth(x, j / 24) for j in range(25)]], .006)
        cord("leather", [(sign * .33, -.125, head + .068), (sign * .2, -.056, head + .22),
                         (0, -.024, head + .27)], .013)
    for x in (-.34, -.17, 0, .17, .34):
        box("hide", (x, -.116, head + .028), (.037, .084, .103))
        ball("gilt", (x, -.159, head + .017), (.012, .009, .012), 1)
    for line in glyph:
        coords = []
        for x, z in line:
            at = -.65 + z * .23
            coords.append((x * .255, min(-.158, depth(x * .255, abs(at) / 1.68) - .026), at))
        cord("linen", coords, .018)
    cord("thread", [(a, b - .011, c) for a, b, c in [cloth((j / 20 - .5) * .70, .69) for j in range(21)]], .007)


BANNERS = [
    ("BannerTroll", "banner_blue",
     [[(-1, .6), (-.55, .91), (.54, .91), (1, .6), (.69, -.24), (.52, -.83),
       (-.52, -.83), (-.69, -.24), (-1, .6)], [(-.68, .28), (-.29, .45)],
      [(.68, .28), (.29, .45)], [(0, .43), (-.17, -.08), (.21, -.08)],
      [(-.46, -.43), (.45, -.43)]]),
    ("BannerForest", "banner_olive",
     [[(0, -.91), (0, .92)], [(-.76, -.4), (0, .24), (.76, -.4)],
      [(-.66, .05), (0, .62), (.66, .05)], [(-.43, .43), (0, .93), (.43, .43)]]),
    ("BannerUndead", "banner_frost",
     [[(-.73, .45), (-.54, .78), (.54, .78), (.73, .45), (.59, -.17),
       (.29, -.25), (.29, -.64), (-.29, -.64), (-.29, -.25), (-.59, -.17), (-.73, .45)],
      [(-.47, .28), (-.21, .22)], [(.47, .28), (.21, .22)], [(-.83, -.75), (.84, -.32)],
      [(-.84, -.32), (.83, -.75)]]),
    ("BannerMountain", "banner_blue",
     [[(-.91, -.62), (-.24, .69), (.13, .11), (.44, .54), (.87, -.62), (-.91, -.62)],
      [(-.41, .32), (-.23, .49), (-.08, .27)], [(.13, -.67), (.13, -.25)]]),
    ("BannerSea", "banner_ocean",
     [[(-.92, -.33), (-.63, -.18), (-.26, -.4), (.12, -.18), (.50, -.4), (.87, -.20)],
      [(-.92, -.65), (-.63, -.50), (-.26, -.72), (.12, -.50), (.50, -.72), (.87, -.52)],
      [(-.67, .21), (-.38, .60), (.33, .61), (.78, .23), (.31, .01), (-.38, .01), (-.67, .21)],
      [(.31, .60), (.26, .03)]]),
    ("BannerPlains", "banner_brown",
     [[(0, .95), (.81, .02), (0, -.85), (-.81, .02), (0, .95)],
      [(0, .61), (.48, .02), (0, -.55), (-.48, .02), (0, .61)], [(-.94, .74), (.94, .74)]]),
    ("BannerMist", "banner_mist",
     [[(-.84, -.51), (-.56, .47), (0, .17), (.56, .47), (.84, -.51)],
      [(-.49, -.41), (-.26, .28), (0, .77), (.26, .28), (.49, -.41)],
      [(-.55, -.69), (0, -.27), (.55, -.69)], [(0, .71), (0, -.72)]]),
    ("BannerAsh", "banner_ash",
     [[(-.68, -.66), (-.76, -.11), (-.37, .31), (-.23, .72), (.06, .37), (.43, .81),
       (.38, .23), (.74, -.14), (.59, -.68), (-.68, -.66)],
      [(-.31, -.63), (.03, .04), (.33, -.63)]]),
    ("BannerBoss", "banner_red",
     [[(-.68, .62), (-.36, .29), (0, .62), (.36, .29), (.68, .62), (.43, -.35),
       (-.43, -.35), (-.68, .62)], [(-.5, -.60), (.5, -.60)], [(0, -.23), (0, .39)]]),
]


def export(name, view=(2.7, -5.3, 3.3), icon=True):
    scene = bpy.context.scene
    deps = bpy.context.evaluated_depsgraph_get()
    groups = {}
    positions = []
    for source in scene.objects:
        obj = source.evaluated_get(deps)
        data = obj.to_mesh()
        data.calc_loop_triangles()
        normal_matrix = obj.matrix_world.to_3x3().inverted_safe().transposed()
        for face in data.loop_triangles:
            batch = groups.setdefault(obj.data.materials[face.material_index].name, [])
            for idx in face.loops:
                vert = obj.matrix_world @ data.vertices[data.loops[idx].vertex_index].co
                normal = (normal_matrix @ data.corner_normals[idx].vector).normalized()
                positions.append(vert)
                batch.extend((vert.x, vert.z, -vert.y, normal.x, normal.z, -normal.y))
        obj.to_mesh_clear()
    with gzip.GzipFile(OUT / (name + ".mesh"), "wb", mtime=0) as stream:
        stream.write(struct.pack("<I", len(groups)))
        for key, vertices in groups.items():
            _, metal, roughness = MATERIALS[key]
            stream.write(struct.pack("<5fI", *rgb(key), metal, 1 - roughness, len(vertices) // 6))
            stream.write(struct.pack("<" + "f" * len(vertices), *vertices))
    if not icon:
        return
    bpy.ops.object.camera_add()
    camera = bpy.context.object
    camera.rotation_euler = (-Vector(view)).to_track_quat("-Z", "Y").to_euler()
    frame = camera.rotation_euler.to_matrix()
    projected = [frame.transposed() @ pos for pos in positions]
    bounds = [(min(p[i] for p in projected), max(p[i] for p in projected)) for i in range(3)]
    center = Vector((lo + hi) / 2 for lo, hi in bounds)
    camera.location = frame @ (center + Vector((0, 0, 7)))
    camera.data.type = "ORTHO"
    camera.data.ortho_scale = max(hi - lo for lo, hi in bounds[:2]) * 1.16
    scene.camera = camera
    scene.render.engine = "BLENDER_WORKBENCH"
    scene.render.resolution_x = scene.render.resolution_y = 256
    scene.render.resolution_percentage = 100
    scene.render.image_settings.color_mode = "RGBA"
    scene.render.film_transparent = True
    scene.view_settings.view_transform = "Standard"
    shading = scene.display.shading
    shading.light = "STUDIO"
    shading.studio_light = "paint.sl"
    shading.color_type = "MATERIAL"
    shading.show_shadows = True
    shading.show_cavity = True
    shading.cavity_type = "BOTH"
    shading.cavity_ridge_factor = .7
    shading.cavity_valley_factor = 1.1
    shading.curvature_ridge_factor = .7
    shading.curvature_valley_factor = .8
    scene.render.filepath = str(RAW_ICONS / (name + ".png"))
    bpy.ops.render.render(write_still=True)


if __name__ == "__main__":
    items = [
        ("Hermes", knees, (1.7, -5.5, 2.0), True),
        ("JumpingRing", ring, (2.1, -5.5, 2.5), True),
        ("HermesStep", winged_step, (1.4, -5.5, 2.4), True),
        ("OdinTotem", odin, (1.8, -5.5, 2.3), True),
        ("LokiTalisman", loki, (1.5, -5.5, 2.2), True),
        ("CursedGlass", glass, (2, -5.5, 2.3), True),
        ("BerserkerBone", berserker, (1, -5.5, 2.5), True),
        ("BloodThimble", blood_thimble, (2.7, -5.3, 3.3), True),
        ("Bedroll", bed, (3, -4.4, 6), True),
        ("BedrollKit", rolled_bed, (4, -4.2, 3.6), True),
        ("Raven", raven_body, (0, 0, 0), False),
        ("RavenWingL", lambda: raven_wing(-1), (0, 0, 0), False),
        ("RavenWingR", lambda: raven_wing(1), (0, 0, 0), False),
    ]
    items += [(name, lambda color=color, glyph=glyph: banner(color, glyph), (2, -8, 2.8), True)
              for name, color, glyph in BANNERS]
    for name, make, view, icon in items:
        bpy.ops.object.select_all(action="SELECT")
        bpy.ops.object.delete(use_global=False)
        make()
        export(name, view, icon)
