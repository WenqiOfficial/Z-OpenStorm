"""Build the original Z-OpenStorm 2080 Ti illustration in millimetres. Python 3.11+."""
import json
import struct
from collections import defaultdict
from math import cos, sin, tau
from pathlib import Path

import numpy as np
import xatlas

graph = {
    "asset": {"version": "2.0", "generator": "Z-OpenStorm",
              "extras": {"openStorm": {"version": 1, "board": "10DE-1E07-19DA-2513"}}},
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


black, graphite, gunmetal, steel, chrome = "101319", "252931", "485161", "9CA6B4", "D4DCE6"
copper, gold, carbon = "BE7848", "DAB366", "080B10"

part("pcb")
box("102422", -5, 0, -21, 288, 106, 2)
box(black, -6, 0, -22, 291, 110, 1)
for i in range(82):
    box(gold, -129 + i, -55, -20, .77, 8, .8)
for x in (95, 115):
    box(black, x, 49, -20, 18, 14, 14, .5)
    for i in range(4):
        for j in range(2):
            box(carbon, x-6+i*4, 56, -16+j*6, 3.4, 1, 4.4)
for x in (-120, -109, -98, 46, 57, 68, 79, 90):
    for i in range(9):
        y = -43 + i*10
        box(graphite, x, y, -19, 9, 8, 4, .5)
        box(steel, x, y, -15, 6, .6, .1)
for i in range(13):
    disc(gunmetal, 104, i*6-39, -19, 2.7, 5, 12)
for x in (-46, 10):
    for i in range(3):
        box(black, x, -16 + i*16, -19, 12, 14, 2, .3)
for y in (-29, 29):
    for i in range(3):
        if y == -29 and i == 0:
            continue
        box(black, -34 + i*16, y, -19, 14, 12, 2, .3)
box(steel, -151, 0, -25, 2, 119, 50)
box(steel, -154, 59, -25, 8, 2, 50)
for y in (-38, -17, 4, 25, 44):
    box(graphite, -152, y, -20, 4, 17, 8)
    box(carbon, -154, y, -19, 2, 14, 6)
    box(gold, -155, y, -17, 1, 10, 1)
for y in range(-46, 52, 7):
    box(black, -152, y, 0, 1, 4, 17)

part("die")
box("18463B", -18, 0, -19, 41, 41, 2)
box(steel, -18, 0, -17, 30, 30, 1.5, .4)
box("4EA1CB", -18, 0, -15.5, 27, 27, .5)
for x in (-37, 1):
    for y in range(-16, 17, 3):
        box(gold, x, y, -17, 1.4, 1, 1)
        box(black, x, y, -16, .75, .8, .1)
for y in (-18, 18):
    for x in range(-34, 0, 2):
        box(copper, x, y, -17, .9, 1.6, .25)
        box(steel, x, y, -16.75, .9, .48, .15)
for i in range(6):
    for j in range(6):
        x, y = -28.5 + i*4.2, -10.5 + j*4.2
        box("214C62", x, y, -15, 3.94, 3.95, .1)
        for line in range(3):
            box("4988A1", x, y + line*1.05 - 1.05, -14.9, 3.3, .76, .04)
box("102422", -18, 0, -14.85, 17, 6, .1)

part("cooler")
box(copper, -18, 0, -15, 70, 72, 3)
for x in range(-145, 151, 2):
    if -7 < x < 7:
        continue
    box(gunmetal, x, 0, -12, .75, 100, 24)
    box(steel, x, 0, 12, .65, 99, .45)
def tube(path, radius, finish):
    points = np.array(path, dtype=float)
    axis = np.gradient(points, axis=0)
    axis /= np.linalg.norm(axis, axis=1)[:, None]
    tangent = np.cross(axis, [0, 0, 1])
    tangent /= np.linalg.norm(tangent, axis=1)[:, None]
    bitangent = np.cross(axis, tangent)
    loops = [points + radius*(cos(a)*tangent + sin(a)*bitangent) for a in np.arange(16)*tau/16]
    for i, loop in enumerate(loops):
        other = loops[i-1]
        for j in range(1, len(path)):
            face(finish, loop[j-1], other[j-1], other[j], loop[j])


for i in range(6):
    y = -42 + 16*i
    path = [(-148,y,-6), (-43,y,-6), (-28,y*.72,-9), (12,y*.72,-9),
            (36,y,-6), (138,y,-6), (148,y,-6)]
    tube(path, 3.5, steel)
for side in (-1, 1):
    for i in range(2):
        y = side * (45 + 6*i)
        tube([(-137,y,-7), (-91,y,-7), (-79,y,-5), (-72,y,0), (-66,y,2),
              (114,y,2), (121,y,-1), (126,y,-5), (138,y,-5)], 2.7, chrome)

part("backplate")
box(graphite, 2, 0, -25, 302, 108, 3)
for x in range(-136, 145, 7):
    for y in (36, -36):
        box(black, x, y, -25.5, 3, 19, 1)
for x in (-138, -43, 43, 138):
    for y in (-48, 48):
        disc(steel, x, y, -26, 2, 1, 12)
for x in (-48, 66):
    disc(carbon, x, 0, -30, 34, 5, 8)
    ring(gunmetal, x, 0, -34, 33, 4, 5, 8)
    ring(chrome, x, 0, -34.5, 30, 1.2, 1)

for side in (-1, 1):
    for sign in (-1, 1):
        corner = [(137, 50), (146, 42), (146, 6), (140, 12), (140, 39), (129, 50)]
        shell(gunmetal, [(x*side,y*sign) for x,y in corner], -27, 1.5, .4)
        for i in range(6):
            x = (95+5*i)*side
            y = 25*sign
            shell(gunmetal, [(x,y), (x+2*side,y), (x+9*side,5*sign), (x+7*side,5*sign)], -26, .6)
for x in (-121, 17, 118):
    for y in (-38, 38):
        disc(graphite, x, y, -27, 4, 2, 20)
        disc(steel, x, y, -27.5, 2.2, 1, 6)
        box(black, x, y, -28, 3, .65, 1)

for side, x in (("left", -48), ("right", 66)):
    part("ring." + side, x, 0, -35)
    ring("FBFFFF", 0, 0, 0, 28, 2.4, 2)

part("shroud")
for side in (-1, 1):
    box(graphite, 2, side*50, 11, 301, 9, 14, 1)
    box(black, 2, side*54, 5, 282, 3, 17)
    for i in range(36):
        box(carbon, -134+i*7.6, side*55.55, 8, 4.6, .5, 10)
    for x in (-97, 2, 101):
        armor = [(-53,54),(-44,45),(-21,45),(-11,50),(19,50),(31,40),(48,40),(54,54)]
        shell(steel, [(x+u, side*v) for u,v in armor], 24, 3, .8)
        for i in range(4):
            box(graphite, x+33+4*i, side*49, 27, 2, 6, .5)
    for x in (-48, 52):
        shell(gunmetal, [(x+u, side*v) for u,v in [(-24,45),(0,7),(24,45)]], 13, 12, 1)
        shell(steel, [(x+u, side*v) for u,v in [(-18,44),(0,17),(18,44),(0,39)]], 25, 2, .7)
        disc(carbon, x, side*34, 27, 3.3, 1, 16)
        disc(steel, x, side*34, 28, 2.4, 1, 6)
        box(black, x, side*34, 29, 3, .65, .2)
for x in (-147, 151):
    box(gunmetal, x, 0, 9, 6, 94, 15, .75)
for x in (-97, 2, 101):
    ring(black, x, 0, 12.5, 49, 4, 13)
    ring(gunmetal, x, 0, 25.5, 48.5, 2.5, 1)
    ring(steel, x, 0, 26.5, 46.3, .7, .5)
    ring(graphite, x, 0, 26.5, 48.4, 1.6, .6)
box(graphite, -69, 55, 1, 102, 3, 17)

part("bezel")
box(black, 33, 55, -1, 78, 5, 21, 1)
for x in (-3, 69):
    box(gunmetal, x, 57.55, 1, .55, .35, 16)

# Continuous outlines keep the lettering readable at shallow camera angles.
rim = [(1, 0), (5, 0), (6, 1), (6, 7), (5, 8), (1, 8), (0, 7), (0, 1), (1, 0)]
glyphs = {
    "Z": [[(0,0),(6,0),(0,8),(6,8)]],
    "O": [rim],
    "T": [[(0,0),(6,0)], [(3,0),(3,8)]],
    "A": [[(0,8),(2.8,0),(3.2,0),(6,8)], [(1,5.2),(5,5.2)]],
    "C": [[(6,0),(1,0),(0,1),(0,7),(1,8),(6,8)]],
    "G": [[(6,0), (1,0), (0,1), (0,7), (1,8), (5,8), (6,7), (6,4), (3.5,4)]],
    "E": [[(6,0),(0,0),(0,8),(6,8)], [(0,4),(4.6,4)]],
    "F": [[(6,0),(0,0),(0,8)], [(0,4),(4.6,4)]],
    "R": [[(0,8),(0,0),(5,0),(6,1),(6,3),(5,4),(0,4)], [(2.4,4),(6,8)]],
    "X": [[(0,0),(6,8)], [(6,0),(0,8)]],
    "U": [[(0,0),(0,7),(1,8),(5,8),(6,7),(6,0)]],
    "1": [[(1,2),(3,0),(3,8)], [(1,8),(5,8)]],
    "2": [[(0,1),(1,0),(5,0),(6,1),(6,3),(0,8),(6,8)]],
    "0": [rim, [(1,7),(5,1)]],
    " ": []
}


def lettering(text, x, y, z, scale, *, italic=0, front=False):
    for letter in text:
        for stroke in glyphs[letter]:
            for (a, b), (c, d) in zip(stroke, stroke[1:]):
                length = ((c-a)**2 + (d-b)**2)**.5
                dx, dy = (c-a)/length, (d-b)/length
                edge = []
                for u, v, offset, width in [(a,b,-.54,-.78),(c,d,.54,-.78),(c,d,.54,.78),(a,b,-.54,.78)]:
                    row = v + offset*dy + width*dx
                    column = u + offset*dx - width*dy + italic*(4-row)
                    edge.append((x+column*scale, row*scale))
                if front:
                    face(chrome, *((px, y-row, z) for px, row in edge))
                else:
                    face(chrome, *((px, y, z+row) for px, row in edge))
        x += scale*9


part("die")
lettering("TU102", -24.4, 1.2, -14.7, .30, front=True)
part("shroud")
lettering("GEFORCE RTX", -113.5, 56.8, 5.6, .93)
part("logo")
lettering("ZOTAC", 4, 58, 3.1, 1.36, italic=.18)
box(chrome, 32.5, 58, 16.8, 63, .45, .55)


def rotor(name, x, radius, z, direction):
    part(name, x, 0, z)
    count = 11 if direction == 1 else 9
    for blade in range(count):
        def point(u, v):
            angle = tau * (blade + v*.83 + u*u*.84 - .64*u) / count
            r = radius * (.27 + .71*u - .06*v**4*u**4)
            h = (1.9 - v*5.2 + 1.4*sin(v*3.14) + u*1.6) * direction
            return (*polar(0, 0, r, angle), h)
        for i in range(8):
            for j in range(6):
                face(gunmetal if j == 0 else graphite, point(i/8, j/6), point((i+1)/8, j/6),
                     point((i+1)/8, (j+1)/6), point(i/8, (j+1)/6))
    disc(black, 0, 0, -5, radius*.327, 10)
    ring(steel, 0, 0, 5*direction, radius*.308, .75, .6*direction)
    disc(graphite, 0, 0, 5*direction, radius*.274, .75*direction)
    ring(gunmetal, 0, 0, 5.8*direction, radius*.239, .4, .22*direction)
    for side in (-1, 1):
        shell(chrome, [(a*side*radius/45, b*side*radius/45) for a,b in
                       [(-8,6),(8,6),(-2,-2),(0,3),(-6,3)]], 6*direction, .3*direction)


for i, x in enumerate((-97, 2, 101)):
    rotor(f"rotor.{1+i%2}.front{i}", x, 45, 21, 1)
for i, x in enumerate((-48, 66)):
    rotor(f"rotor.{1+i}.rear{i}", x, 25, -30, -1)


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
    copper: ("Copper", .88, .29), gold: ("Contacts", .88, .22),
    "18463B": ("Package", .2, .44), "102422": ("Solder mask", .14, .48),
    "4EA1CB": ("Silicon", .62, .19), "FBFFFF": ("Diffuser", 0, .32),
    "214C62": ("Die tiles", .6, .23), "4988A1": ("Die interconnect", .8, .17)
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
with Path(__file__).with_name("10DE-1E07-19DA-2513.glb").open("wb") as out:
    out.write(struct.pack("<4sIIII", b"glTF", 2, 28+len(data)+len(binary), len(data), 0x4e4f534a))
    out.write(data)
    out.write(struct.pack("<II", len(binary), 0x004e4942))
    out.write(binary)
print(len(parts), "parts,", triangle_count, "triangles")
