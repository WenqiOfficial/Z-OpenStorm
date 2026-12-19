cbuffer Scene : register(b0)
{
    float4 pose;        // pitch, yaw, roll, scale
    float4 viewport;    // aspect, separation, centre X, clock load
    float4 accent;
    float4 sideLight;
    float4 ring;
    float4 telemetry;   // rotor phases, temperature, power
    float4 outputState; // audio envelope, motion, time, exposure
    float4 effects;     // side speed & direction, ring speed & direction
    float4 rearLight;
    float4 extra;       // rear speed & direction, third rotor phase
};

struct Vertex
{
    float3 position : POSITION;
    float3 normal : NORMAL;
    float3 color : COLOR;
    float4 part : TEXCOORD;  // pivot XY or span, explosion displacement, functional group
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
        float angle = p.group == 1 ? telemetry.x : p.group == 2 ? telemetry.y : extra.z;
        pos.xy = rotate(pos.xy - v.part.xy, angle) + v.part.xy;
        v.normal.xy = rotate(v.normal.xy, angle);
    }
    p.local = pos;
    if (p.group == 3 || p.group == 7 || p.group == 8) p.uv.x = (pos.x - v.part.x) * v.part.y;
    if (p.group == 4) p.uv = pos.xy - v.part.xy;
    pos.z += v.part.z * viewport.y;
    pos = camera(pos);
    pos.x += v.part.z * viewport.y * .96;
    p.normal = camera(v.normal);
    p.color = v.color;
    p.surface = v.surface;
    float w = 1 - pos.z * .78;
    p.position = float4(pos.x * pose.w / viewport.x + viewport.z*w, pos.y * pose.w, .43-pos.z, w);
    return p;
}

float3 studio(float2 uv)
{
    float2 v = float2((uv.x - viewport.z)*viewport.x, uv.y);
    float3 color = float3(.044,.057,.076);
    float falloff = exp(-dot(v*v,float2(.24,1.65)));
    color += accent.rgb * (.115 + .085*viewport.w + .04*telemetry.w) * falloff;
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

float3 emit(float4 lamp, float u, float2 settings)
{
    float t = outputState.z * (.15 + settings.x*.012);
    if (lamp.a >= 16)
    {
        lamp.a -= 16;
        uint step = outputState.y == 0 ? min(6u, (uint)(saturate(u)*7)) : (uint)t % 7;
        lamp.rgb *= fullColor[step] / 255.0;
    }
    bool audio = lamp.a == 5 || lamp.a == 11;
    if (all(lamp.rgb == 0) || (audio && outputState.x == 0)) return float3(.12,.145,.17);
    if ((!audio && outputState.y == 0) || lamp.a == 0) return .04 + lamp.rgb*1.35;
    float d = settings.y;
    if (d == 1 || (d == 2 && frac(t*.5) > .5)) u = 1-u;
    if (d == 3) u = abs(2*u-1);
    if (d == 4) u = 1-abs(2*u-1);
    float trail = frac(t-u);
    float gain = 1;
    if (lamp.a == 1) gain = .54 - .46*cos(6.283*t);
    if (lamp.a == 2) gain = .5 + .5*cos(6.283*trail);
    if (lamp.a == 3) gain = smoothstep(.48,.56,frac(t));
    if (lamp.a == 4) lamp.rgb = lerp(lamp.rgb, lamp.bgr, .5+.5*sin(t*6.283));
    if (lamp.a == 5) gain = outputState.x*outputState.x;
    if (lamp.a >= 6 && lamp.a <= 8)
    {
        float hue = lamp.a == 6 ? floor(t)*.618 : lamp.a == 7 ? t*.35 : trail;
        lamp.rgb = max(lamp.r,max(lamp.g,lamp.b)) * (.5+.5*cos(6.283*(hue+float3(0,.67,.33))));
    }
    if (lamp.a == 9) gain = smoothstep(.43,.55,frac(trail*5));
    if (lamp.a == 10) gain = exp(-5*trail);
    if (lamp.a == 11) gain = smoothstep(u,u+.04,outputState.x);
    if (lamp.a == 12) gain = 1-smoothstep(.08,.32,abs(u-.5-.5*sin(t*6.283)));
    return .04 + lamp.rgb * gain * 1.4;
}

float4 shade(Pixel p) : SV_TARGET
{
    if (p.group < 0) return float4(studio(p.uv), 1);
    if (p.group == 3) return float4(emit(sideLight,saturate(p.uv.x),effects.xy),1);
    if (p.group == 8) return float4(emit(rearLight,saturate(p.uv.x),extra.xy),1);
    if (p.group == 4) {
        float u = atan2(p.uv.y, p.uv.x)/6.283+.5;
        return float4(emit(ring,u,effects.zw),1);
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
    float sheen = exp(-abs(p.local.x - .58*p.local.y - .09)*22);
    lit += (.025 + .15*metal)*sheen*float3(.78,.85,1);
    if (p.group == 5) lit += lerp(accent.rgb, float3(1,.24,.08),telemetry.z) * (.035 + viewport.w*.165);
    if (p.group == 6) lit = lit*.72 + .09*telemetry.w*accent.rgb;
    if (p.group == 7) lit += emit(sideLight, saturate(p.uv.x), effects.xy) * .095;
    return float4(lit*outputState.w,1);
}
