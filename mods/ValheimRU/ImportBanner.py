"""Convert the supplied Meshy FBX and PNG with Blender without editing its geometry.

blender --background --python ImportBanner.py -- <fbx> <png>
"""

import gzip
import struct
import sys
from pathlib import Path

import bpy
from mathutils import Vector


def main(fbx, texture, variants=None, previews=None):
    out = Path(__file__).parent / "art"
    bpy.ops.object.select_all(action="SELECT")
    bpy.ops.object.delete()
    bpy.ops.import_scene.fbx(filepath=str(fbx))
    obj, = [obj for obj in bpy.context.scene.objects if obj.type == "MESH"]
    mesh = obj.data
    mesh.calc_loop_triangles()
    points = [obj.matrix_world @ v.co for v in mesh.vertices]
    low = Vector(min(v[i] for v in points) for i in range(3))
    high = Vector(max(v[i] for v in points) for i in range(3))
    if variants is None:
        # Keep the foot at the elevation of existing placed banners.
        origin = Vector(((low.x + high.x) / 2, high.y, low.z))
        scale = 2.8 / (high.z - low.z)
        normal_matrix = obj.matrix_world.to_3x3().inverted_safe().transposed()
        uv = mesh.uv_layers.active.data
        with gzip.GzipFile(out / "BannerMeshy.uvmesh", "wb", mtime=0) as stream:
            stream.write(struct.pack("<I5fI", 1, 1, 1, 1, 0, .14, len(mesh.loop_triangles) * 3))
            for face in mesh.loop_triangles:
                for corner in face.loops:
                    v = (points[mesh.loops[corner].vertex_index] - origin) * scale
                    n = (normal_matrix @ mesh.corner_normals[corner].vector).normalized()
                    stream.write(struct.pack("<8f", v.x, v.z - 1.94, -v.y, n.x, n.z, -n.y, *uv[corner].uv))

        image = bpy.data.images.load(str(texture), check_existing=True)
        image.scale(1024, 1024)
        image.filepath_raw = str(out / "BannerMeshy.albedo")
        image.file_format = "PNG"
        image.save()

    mat, = mesh.materials
    nodes = mat.node_tree.nodes
    node = next(n for n in nodes if n.type == "TEX_IMAGE")
    node.interpolation = "Closest"
    nodes.active = node
    mat.node_tree.links.new(node.outputs["Color"], next(n for n in nodes if n.type == "BSDF_PRINCIPLED").inputs["Base Color"])

    center = (low + high) / 2
    direction = Vector((.45, -1, .16))
    bpy.ops.object.camera_add(location=center + direction * 4)
    camera = bpy.context.object
    camera.rotation_euler = (-direction).to_track_quat("-Z", "Y").to_euler()
    camera.data.type = "ORTHO"
    camera.data.ortho_scale = (high.z - low.z) * 1.12
    scene = bpy.context.scene
    scene.camera = camera
    scene.render.engine = "BLENDER_WORKBENCH"
    scene.display.shading.color_type = "TEXTURE"
    scene.display.shading.light = "STUDIO"
    scene.display.shading.studio_light = "paint.sl"
    scene.render.film_transparent = True
    scene.render.image_settings.color_mode = "RGBA"
    scene.render.resolution_x = scene.render.resolution_y = 64
    scene.render.resolution_percentage = 100
    if previews:
        if variants is None:
            raise ValueError("A variant texture directory is required for preview renders.")
        previews.mkdir(parents=True, exist_ok=True)
        scene.render.resolution_x = scene.render.resolution_y = 512
        scene.view_settings.view_transform = "Standard"
    if variants is None:
        node.image = image
        scene.render.filepath = str(out / "BannerMeshy.png")
        bpy.ops.render.render(write_still=True)
    else:
        for variant in sorted(variants.glob("BannerRaid_*.png")):
            node.image = bpy.data.images.load(str(variant))
            scene.render.filepath = str((previews or out) / variant.name)
            bpy.ops.render.render(write_still=True)


if __name__ == "__main__":
    main(*(Path(arg).resolve() for arg in sys.argv[sys.argv.index("--") + 1:]))
