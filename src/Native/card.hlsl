cbuffer Scene : register(b0)
{
    float4 pose;        // pitch, yaw, roll, scale
    float4 viewport;    // aspect, Y/X projection offsets, studio centre X
    float4 accent;      // theme RGB, disassembly timeline
    float4 sideLight;   // RGB, flags (mode 0..3, palette 4, direction 5..7)
    float4 ring;
    float4 rearLight;
    float4 telemetry;   // audio envelope, core clock, temperature, power
    float4 phases;      // side, rings, rear (turns), motion enabled
    float4 rotors;      // three angles in radians, selected performance component
    float4 layers;      // shroud, cooler, PCB, backplate displacement in metres
};

struct Vertex
{
    float3 position : POSITION;
    float3 normal : NORMAL;
    float3 color : COLOR;
    float4 part : TEXCOORD;  // pivot XY or span, layer index, functional group
    float2 surface : TEXCOORD1;
};

struct Pixel
{
    float4 position : SV_POSITION;
    float3 normal : NORMAL;
    float3 color : COLOR;
    float3 local : TEXCOORD0;
    nointerpolation float group : TEXCOORD1;
    float2 uv : TEXCOORD2;
    float2 surface : TEXCOORD3;
};

float2 rotate(float2 xy, float angle)
{
    float s, c;
    sincos(angle, s, c);
    return float2(c*xy.x - s*xy.y, s*xy.x + c*xy.y);
}

float3 camera(float3 v)
{
    v.yz = rotate(v.yz, pose.x);
    v.xz = rotate(v.xz, -pose.y);
    v.xy = rotate(v.xy, pose.z);
    return v;
}

Pixel stage(uint id : SV_VertexID)
{
    Pixel p = (Pixel)0;
    p.uv = float2(id == 2 ? 3 : -1, id == 1 ? 3 : -1);
    p.position = float4(p.uv, .999, 1);
    p.group = -1;
    return p;
}

Pixel model(Vertex v)
{
    Pixel p = (Pixel)0;
    p.group = v.part.w;
    float3 pos = v.position;
    if (p.group == 1 || p.group == 2 || p.group == 9)
    {
        float angle = p.group == 1 ? rotors.x : p.group == 2 ? rotors.y : rotors.z;
        pos.xy = rotate(pos.xy - v.part.xy, angle) + v.part.xy;
        v.normal.xy = rotate(v.normal.xy, angle);
    }
    p.local = pos;
    if (p.group == 3 || p.group == 7 || p.group == 8) p.uv.x = (pos.x - v.part.x) * v.part.y;
    if (p.group == 4) p.uv = pos.xy - v.part.xy;
    uint layer = (uint)v.part.z;
    if (layer == 2 && p.group == 0) p.group = 10; // PCB, separate from the die
    float shift = layer < 4 ? layers[layer & 3u] : 0;
    pos.z += shift;
    pos = camera(pos);
    pos.x += shift * .96;
    p.normal = camera(v.normal);
    p.color = v.color;
    p.surface = v.surface;
    float w = 1 - pos.z * .78;
    p.position = float4(pos.x * pose.w / viewport.x + viewport.z*w, pos.y * pose.w + viewport.y*w, .5-.7*pos.z, w);
    return p;
}

float3 studio(float2 uv)
{
    float2 v = float2((uv.x - viewport.w)*viewport.x, uv.y);
    float3 color = float3(.044,.057,.076);
    float falloff = exp(-dot(v*v,float2(.24,1.65)));
    color += accent.rgb * (.115 + .085*telemetry.y + .04*telemetry.w) * falloff;
    float2 grid = float2(v.x - .42*v.y, v.y)*6;
    float2 lines = abs(frac(grid)-.5) / max(fwidth(grid), .001);
    color += smoothstep(0, .9, uv.x+.85)*(.006 * (1-saturate(min(lines.x,lines.y))) +
             .035 * (1-saturate(max(lines.x,lines.y)*.45)));
    float d = length(v*float2(.56,1.65) + float2(0,1.22));
    color += accent.rgb * (.085*exp(-3*d*d));
    color *= 1 - .6*exp(-dot((v+float2(0,.77))*(v+float2(0,.77)),float2(.8,100)));
    color += accent.rgb * .07 * exp(-abs(v.y - v.x*.24 - .26)*4);
    return color;
}

// N515C-1007 palette at 0x5F84, advanced by the controller's effect routines.
static const float3 fullColor[7] = {
    float3(255,0,0), float3(255,50,0), float3(255,180,0), float3(0,255,0),
    float3(0,255,255), float3(0,0,255), float3(255,0,100)
};

// All seven entries have S=240 and L<=120 after dimming. The lower endpoint
// is zero, so only the peak and the position in a 40-step hue sector vary.
float3 paletteRgb(float3 steps, float high)
{
    float3 rgb240 = floor((steps * high + 20) / 40);
    return floor((rgb240 * 255 + 120) / 240);
}

float3 emit(float4 lamp, float u, float t)
{
    uint flags = (uint)lamp.a;
    uint mode = flags & 15u;
    uint d = flags >> 5u;
    bool audio = mode == 5 || mode == 11;
    bool automatic = mode >= 6 && mode <= 8;
    bool animate = phases.w > 0;
    if (all(lamp.rgb == 0) || (audio && telemetry.x == 0)) return float3(.12,.145,.17);
    if ((flags & 16u) != 0 && !automatic)
    {
        uint index = animate ? (uint)t % 7u : min(6u, (uint)(saturate(u)*7));
        float high = floor(lamp.r * 240 + .5);
        float3 steps = floor(fullColor[index] * (40.0/255.0) + .5);
        float3 rgb = paletteRgb(steps, high);
        if (mode == 5)
        {
            // 0x2444 re-reads the dimmed RGB bytes. At low brightness the
            // rounded hue can differ from that of the original palette entry.
            float peak = floor(lamp.r * 255 + .5);
            steps = 40 - floor(((peak - rgb) * 40 + floor(peak * .5)) / peak);
            float level = round(telemetry.x * 100);
            rgb = paletteRgb(steps, 2 * floor(high * .5 * level * level / 10000));
            if (all(rgb == 0)) return float3(.12,.145,.17);
        }
        lamp.rgb = rgb / 255.0;
    }
    // Static colour for intensity effects, but preserve the actual audio level
    // and the hue-generating modes (including a stationary rainbow).
    if ((!animate && !audio && !automatic) || mode == 0) return .04 + lamp.rgb*1.35;
    if (mode == 11 && d == 2) d = 3; // Dance uses the centre-out branch for Back.
    if (d == 1 || (d == 2 && frac(t*.5) > .5)) u = 1-u;
    if (d == 3) u = abs(2*u-1);
    if (d == 4) u = 1-abs(2*u-1);
    float angle = 6.2831853 * frac(t);
    float trail = frac(frac(t)-u);
    float gain = 1;
    if (mode == 1) gain = .54 - .46*cos(angle);
    if (mode == 2) gain = .5 + .5*cos(6.2831853*trail);
    if (mode == 3) gain = smoothstep(.48,.56,frac(t));
    if (mode == 4) lamp.rgb = lerp(lamp.rgb, lamp.bgr, .5+.5*sin(angle));
    if (automatic)
    {
        float hue = mode == 6 ? floor(t)*.618 : mode == 7 ? t*.35 : trail;
        lamp.rgb = max(lamp.r,max(lamp.g,lamp.b)) * (.5+.5*cos(6.2831853*(frac(hue)+float3(0,.67,.33))));
    }
    if (mode == 9) gain = smoothstep(.43,.55,frac(trail*5));
    if (mode == 10) gain = exp(-5*trail);
    if (mode == 11) gain = smoothstep(u,u+.04,telemetry.x);
    return .04 + lamp.rgb * gain * 1.4;
}

float4 shade(Pixel p) : SV_TARGET
{
    if (p.group < 0) return float4(studio(p.uv), 1);
    if (p.group == 3) return float4(emit(sideLight,saturate(p.uv.x),phases.x),1);
    if (p.group == 8) return float4(emit(rearLight,saturate(p.uv.x),phases.z),1);
    if (p.group == 4) {
        float u = atan2(p.uv.y, p.uv.x)/6.2831853+.5;
        return float4(emit(ring,u,phases.y),1);
    }
    float3 n = normalize(p.normal);
    if (n.z < 0) n = -n;
    float3 r = reflect(float3(0,0,-1),n);
    float softbox = saturate(dot(n, normalize(float3(-.4,.9,.65))));
    float edge = pow(1-saturate(n.z), 3);
    float metal = p.surface.x, roughness = p.surface.y;
    float specular = pow(saturate(dot(r,normalize(float3(-.65,.65,.54)))),lerp(80,5,roughness));
    float strip = exp(-abs(r.y - .31*r.x + p.local.x*3 - .46)*lerp(24,4,roughness));
    float3 base = p.color * (.46 + softbox*.74 + .12*sin(p.local.x*22));
    float3 lit = base + (.54*specular + .31*strip)*lerp(.26, .48+p.color,metal)*(1-.72*roughness);
    lit += (.02 + .28*edge + .115*saturate(-n.y))*accent.rgb;
    // Key reflection crosses the metal as the case opens. No idle light loop.
    float reveal = accent.w * accent.w * (3 - 2 * accent.w);
    float sheen = exp(-abs(p.local.x - .58*p.local.y - lerp(.09,-.10,reveal))*lerp(40,12,roughness));
    lit += (.018 + .24*metal*(1-roughness))*sheen*float3(.78,.85,1);
    float rim = saturate(.62*n.x - .82*n.y) * edge * metal;
    lit += rim * (.13 + .16*(1-roughness)) * lerp(float3(.75,.84,1),accent.rgb,.45);
    if (p.group == 5) lit += lerp(accent.rgb, float3(1,.24,.08),telemetry.z) * (.035 + telemetry.y*.165);
    if (p.group == 6) lit = lit*lerp(.62,.86,reveal) + .09*telemetry.w*accent.rgb;
    if (p.group == 7) lit += emit(sideLight, saturate(p.uv.x), phases.x) * .095;
    // Highlight solid parts only. The LED colour remains the user's preview.
    bool focus = (rotors.w == 1 && p.group == 5) ||
                 (rotors.w == 2 && (p.group == 6 || p.group == 1 || p.group == 2 || p.group == 9)) ||
                 (rotors.w == 3 && p.group == 10);
    if (focus) lit += accent.rgb * (.09 + .26*edge + .09*softbox) * reveal;
    return float4(lit,1);
}
