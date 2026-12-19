"""Build the universal Z-OpenStorm card in millimetres. Python 3.11+."""
import json
import struct
from collections import defaultdict
from math import cos, sin, tau
from pathlib import Path

import numpy as np
import xatlas

graph = {
    "asset": {"version": "2.0", "generator": "Z-OpenStorm",
              "extras": {"openStorm": {"version": 1, "board": "universal"}}},
    "scene": 0, "scenes": [{"nodes": []}], "nodes": [], "meshes": [],
    "materials": [], "accessors": [], "bufferViews": []
}
binary = bytearray()
parts = defaultdict(lambda: defaultdict(list))
origins = {}


def part(name, x=0, y=0, z=0):
    global surfaces
    surfaces = parts[name]
    origins[name] = (x, y, z)


def face(color, *points):
    for i in range(1, len(points) - 1):
        surfaces[color].extend((points[0], points[i], points[i + 1]))


def shell(color, contour, z, depth, bevel=0):
    bottom = [(x, y, z) for x, y in contour]
    top = [(x, y, z + depth - bevel) for x, y in contour]
    face(color, *reversed(bottom))
    for i in range(len(top)):
        face(color, bottom[i-1], bottom[i], top[i], top[i-1])
    if bevel:
        cx, cy = [sum(axis) / len(contour) for axis in zip(*contour)]
        rim = [(x + (cx - x) * .05, y + (cy - y) * .05, z + depth) for x, y in contour]
        for i in range(len(top)):
            face(color, top[i-1], top[i], rim[i], rim[i-1])
        top = rim
    face(color, *top)


def box(color, x, y, z, w, h, depth, bevel=0):
    shell(color, [(x + a*w/2, y + b*h/2) for a, b in [(-1,-1),(1,-1),(1,1),(-1,1)]], z, depth, bevel)


def polar(x, y, r, angle):
    return x + r*cos(angle), y + r*sin(angle)


def disc(color, x, y, z, r, depth, count=40):
    shell(color, [polar(x, y, r, i*tau/count) for i in range(count)], z, depth, .25)


def ring(color, x, y, z, r, width, depth, count=80):
    for i in range(count):
        a, b = i*tau/count, (i+1)*tau/count
        profile = [(r-width,z), (r,z), (r,z+depth*.8), (r-width*.2,z+depth), (r-width,z+depth)]
        for (r1, z1), (r2, z2) in zip(profile, profile[1:] + profile[:1]):
            face(color, (*polar(x,y,r1,a),z1), (*polar(x,y,r1,b),z1),
                 (*polar(x,y,r2,b),z2), (*polar(x,y,r2,a),z2))


black, graphite, gunmetal, steel, chrome = "10141D", "252C38", "505D71", "94A3B7", "D5E2EE"
gold, carbon, diffuser = "C99E51", "080A0F", "FBFFFF"
centres = (-99, 0, 99)


def plate(color, width, height, cut, z, depth):
    x, y = width/2, height/2
    shell(color, [(-x+cut, -y), (x-cut, -y), (x, -y+cut), (x, y-cut),
                  (x-cut, y), (-x+cut, y), (-x, y-cut), (-x, -y+cut)], z, depth, .6)


def monogram(color, size, z, flip=1):
    # Three bevelled strokes form the same Z on the hubs and the rear diffuser.
    for path in [[(-9,7), (10,7), (6,3), (-12,3)],
                 [(4,5), (10,7), (-4,-6), (-10,-7)],
                 [(-10,-7), (9,-7), (12,-3), (-6,-3)]]:
        face(color, *((x*size, y*size*flip, z) for x, y in path))


part("pcb")
plate(black, 290, 106, 6, -20, 2)
box(graphite, -73, -55, -20, 107, 8, 1.8)
for i in range(63):
    if i not in (10, 11):
        box(gold, -125+i*1.65, -56, -18.4, 1.15, 6, .55)
for x in (-115, -98, -81, 67, 84, 101, 118):
    for y in range(-36, 37, 12):
        box(graphite, x, y, -18, 13, 9.5, 4, .6)
        box(gunmetal, x, y, -14, 9, .85, .2)
for x in (-43, 43):
    for y in (-27, -9, 9, 27):
        box(gunmetal, x, y, -18, 13, 14, 3, .6)
box(gunmetal, -151, 0, -22, 2.5, 112, 45)
box(steel, -154, 56, -22, 8, 2, 45)
for y in (-36, -12, 12, 36):
    box(black, -153, y, -16, 3, 18, 9)
    box(steel, -154.5, y, -15, .75, 15, 7)
    box(carbon, -155, y, -14, .75, 13, 5)
for y in range(-43, 44, 6):
    box(carbon, -152.5, y, 1, 1, 3, 16)

part("die")
plate("15504A", 52, 52, 3, -18, 2)
plate(steel, 36, 36, 2, -16, 2)
plate("3477A4", 31, 31, 1, -14, 1)
monogram(chrome, .82, -12.95)
for x in (-22, 22):
    for y in range(-20, 21, 4):
        box(gold, x, y, -16, 2.6, 1.6, .7)

part("cooler")
for x in range(-141, 142, 3):
    if abs(x) not in (48, 51):
        box(gunmetal, x, 0, -12, 1.25, 99, 21, .35)
for y in (-44, 44):
    box(steel, 0, y, -8, 290, 5, 7, .8)

part("shroud")
for x in centres:
    disc(black, x, 0, 9.5, 45, 1.3, 56)

part("backplate")
plate(graphite, 300, 112, 11, -24, 4)
for side in (-1, 1):
    def rear_panel(color, points, z):
        shell(color, [(x*side, y*side) for x, y in points], z, .6)

    rear_panel(gunmetal, [(-114,52),(125,52),(117,44),(-106,44)], -24.7)
    rear_panel(steel, [(-112,52),(126,52),(124,50),(-110,50)], -25.4)
    rear_panel(black, [(35,-39),(133,-39),(144,-28),(144,38),(112,38)], -24.7)
    for i in range(8):
        x = 52 + i*10
        rear_panel(carbon, [(x,-33), (x+5,-33), (x+21, -17), (x+16,-17)], -25.4)
    for x in (-132, 131):
        disc(steel, x, 40*side, -26, 2.2, 2.2, 8)
        box(black, x, 40*side, -26.2, 2.8, .7, .3)
disc(black, 0, 0, -26, 38, 2.1, 6)
ring(gunmetal, 0, 0, -27, 35, 1.5, 1, 6)

part("rear")
monogram(diffuser, 1.96, -27.1, -1)
for side in (-1, 1):
    for points in [[(34,0),(70,0),(73,3),(32,3)],
                   [(70,0),(93,23),(91,26),(68,3)],
                   [(91,23),(137,23),(134,26),(91,26)]]:
        face(diffuser, *((x*side, y*side, -26.2) for x, y in points))

part("shroud")
for side in (-1, 1):
    box(graphite, 0, side*51, 9, 282, 10, 16, 1.1)
    box(gunmetal, 0, side*53, 24, 275, 5.6, 2, .6)
    box(steel, 0, side*55, 25.6, 258, 1.2, .75)
    for end in (-1, 1):
        corner = [(112,56), (139,56), (151,44), (151,16), (143,16), (132,40)]
        shell(gunmetal, [(x*end, y*side) for x, y in corner], 10, 16, 1.1)
        for i in range(3):
            x = 125 + i*4.5
            shell(black, [(a*end, b*side) for a,b in
                          [(x,45), (x+2,45), (x+7,51), (x+5,51)]], 26, .35)
    for x in (-49.5, 49.5):
        for finish, width, z in ((gunmetal, 23, 15), (steel, 17, 25)):
            shell(finish, [(x-width,side*51), (x,side*14), (x+width,side*51)],
                  z, 26.3-z, .6)
        shell(graphite, [(x-13,side*50), (x,side*24), (x+13,side*50)], 26.4, .8)
        disc(black, x, side*41, 27.3, 3, 1, 8)
        disc(steel, x, side*41, 28.3, 1.45, .5, 6)
    box(gunmetal, side*147, 0, 9, 8, 83, 16, 1)
for x in centres:
    ring(black, x, 0, 11, 49.3, 5.8, 15)
    ring(gunmetal, x, 0, 26, 49.1, 5, 1.1)
    ring(steel, x, 0, 27, 49, .7, .6)

part("bezel")
box(black, 0, 54, -4, 275, 5, 24, 1)
for z in (-4, 19):
    box(steel, 0, 56.6, z, 270, .8, 1.2)
for x in (-130, 130):
    box(gunmetal, x, 56.6, 0, 4, 1, 16)

part("side")
for end in (-1, 1):
    for a, b in ((18,91), (95,102), (106,113), (117,124)):
        face(diffuser, *((end*x, 57.1, z) for x,z in [(a,6),(b,6),(b-4,11),(a-4,11)]))
for outline in [[(-10,1),(12,1),(8,5),(-13,5)],
                [(6,3),(12,1),(-6,14),(-12,16)],
                [(-12,16),(10,16),(13,12),(-8,12)]]:
    face(diffuser, *((x, 57.1, z) for x,z in outline))


def blade_point(blade, u, v):
    angle = tau*(blade + v*.89 + u*u*.76 - .53*u)/9
    r = 43*(.26 + .73*u - .07*v**4*u**4)
    height = 1.7 - v*5.4 + 1.6*sin(v*tau/2) + u*2
    return (*polar(0, 0, r, angle), height)


for index, x in enumerate(centres, 1):
    part(f"ring.{index}", x, 0, 27.15)
    ring(diffuser, 0, 0, 0, 47.6, 2.15, .6, 96)
    part(f"rotor.{index}.front", x, 0, 20)
    for blade in range(9):
        for i in range(9):
            for j in range(5):
                face(gunmetal if j == 0 else graphite,
                     blade_point(blade, i/9, j/5), blade_point(blade, (i+1)/9, j/5),
                     blade_point(blade, (i+1)/9, (j+1)/5), blade_point(blade, i/9, (j+1)/5))
    disc(black, 0, 0, -6, 14.5, 12)
    ring(steel, 0, 0, 6, 13.1, .6, .6, 48)
    disc(graphite, 0, 0, 6, 11.8, .8)
    monogram(chrome, .62, 6.9)


def accessor(values, kind, component=5126):
    offset = len(binary)
    binary.extend(values.tobytes())
    graph["bufferViews"].append(dict(buffer=0, byteOffset=offset, byteLength=len(binary)-offset))
    graph["accessors"].append(dict(bufferView=len(graph["bufferViews"])-1, componentType=component,
                                   count=len(values), type=kind, min=values.min(axis=0).tolist(),
                                   max=values.max(axis=0).tolist()))
    return len(graph["accessors"])-1


finishes = {
    black: ("ABS", .08, .52), carbon: ("Rubber", .03, .82),
    graphite: ("Graphite", .55, .43), gunmetal: ("Titanium", .74, .38),
    steel: ("Brushed alloy", .9, .32), chrome: ("Polished alloy", .95, .21),
    gold: ("Contacts", .88, .22), "15504A": ("Package", .2, .44),
    "3477A4": ("Silicon", .62, .19), diffuser: ("Diffuser", 0, .32)
}

atlas = xatlas.Atlas()
surfaces_to_pack = []
triangle_count = 0
for materials in parts.values():
    for vertices in materials.values():
        positions, order = np.unique(np.round(vertices, 5), axis=0, return_inverse=True)
        positions = (positions*.001).astype(np.float32)
        triangles = order.reshape((-1,3)).astype(np.uint32)
        points = positions[triangles]
        normals = np.cross(points[:,1]-points[:,0], points[:,2]-points[:,0])
        triangles = triangles[np.linalg.norm(normals, axis=1) > 1e-11]
        triangle_count += len(triangles)
        surfaces_to_pack.append(positions)
        atlas.add_mesh(positions, triangles)
options = xatlas.PackOptions()
options.resolution = 4096
options.padding = 2
atlas.generate(pack_options=options)
if atlas.atlas_count != 1:
    raise ValueError("Expected one UV atlas")
batch = 0


colors = {}
for name, materials in parts.items():
    primitives = []
    for color, vertices in materials.items():
        if color not in colors:
            colors[color] = len(colors)
            base = [(c/255)**2.2 for c in bytes.fromhex(color)] + [1]
            label, metal, roughness = finishes[color]
            graph["materials"].append(dict(name=label, doubleSided=True, pbrMetallicRoughness=dict(
                baseColorFactor=base, metallicFactor=metal, roughnessFactor=roughness)))
        mapping, indices, uv = atlas[batch]
        attributes = {"POSITION":accessor(surfaces_to_pack[batch][mapping], "VEC3"),
                      "TEXCOORD_0":accessor(uv, "VEC2")}
        primitives.append(dict(attributes=attributes, indices=accessor(indices.reshape(-1,1), "SCALAR", 5125),
                               material=colors[color]))
        batch += 1
    graph["scenes"][0]["nodes"].append(len(graph["nodes"]))
    graph["nodes"].append(dict(name=name, mesh=len(graph["meshes"]), translation=[v*.001 for v in origins[name]]))
    graph["meshes"].append(dict(primitives=primitives))
graph["buffers"] = [{"byteLength":len(binary)}]
data = json.dumps(graph, separators=(",",":")).encode()
data += b" " * (-len(data)%4)
with Path(__file__).with_name("openstorm.glb").open("wb") as out:
    out.write(struct.pack("<4sIIII", b"glTF", 2, 28+len(data)+len(binary), len(data), 0x4e4f534a))
    out.write(data)
    out.write(struct.pack("<II", len(binary), 0x004e4942))
    out.write(binary)
print(len(parts), "parts,", triangle_count, "triangles")
