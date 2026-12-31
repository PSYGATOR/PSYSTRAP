// PSYstrap shaders. Runs on a copy of the Roblox picture, never inside Roblox (see Integrations\Shaders).
// One pixel shader per ShaderLook. T is the captured window, B the helper picture made by the extra passes.
Texture2D T : register(t0);
Texture2D B : register(t1);
Texture2D Near : register(t2); // RTX: glow, w: how bright it is around here
Texture2D Wide : register(t3); // RTX: the colour of the light around here
Texture2D Rays : register(t4); // RTX: light from the sky, w: how much shadow there is here
SamplerState S : register(s0); // smooth
SamplerState P : register(s1); // exact pixels

// px: size of one pixel; org + scl: where the game is inside the captured window (it includes the title bar)
cbuffer C : register(b0) { float2 px; float2 org; float2 scl; float time; float pad; };

struct V { float4 p : SV_Position; float2 u : TEXCOORD; };

V VS(uint i : SV_VertexID)
{
    V o;
    o.u = float2((i << 1) & 2, i & 2);
    o.p = float4(o.u * float2(2, -2) + float2(-1, 1), 0, 1);
    return o;
}

// ---- helpers ----
float3 g(float2 u) { return T.SampleLevel(S, org + saturate(u) * scl, 0).rgb; }
float L(float3 c){return dot(c,float3(.299,.587,.114));}
float h(float2 p){p=frac(p*float2(123.34,456.21)); p+=dot(p,p+45.32); return frac(p.x*p.y);}
float n(float2 p){float2 i=floor(p),f=frac(p); f=f*f*(3-2*f); return lerp(lerp(h(i),h(i+float2(1,0)),f.x),lerp(h(i+float2(0,1)),h(i+1),f.x),f.y);}
float edge(float2 u,float k){float2 e=px*k; float3 a=g(u+e*float2(-1,-1)),b=g(u+e*float2(0,-1)),c=g(u+e*float2(1,-1)),d=g(u+e*float2(-1,0)),f=g(u+e*float2(1,0)),m=g(u+e*float2(-1,1)),o=g(u+e*float2(0,1)),q=g(u+e); float3 x=-a-2*d-m+c+2*f+q,y=-a-2*b-c+m+2*o+q; return sqrt(dot(x,x)+dot(y,y));}
float keep(float2 u){float ol=L(g(u)); float nb=0; for(int y=0;y<2;y++)for(int x=0;x<2;x++)nb+=L(g(u+(float2(x,y)*2-1)*px*4)); float mn=min(min(L(g(u+px*float2(5,0))),L(g(u-px*float2(5,0)))),min(L(g(u+px*float2(0,5))),L(g(u-px*float2(0,5))))); return smoothstep(.45,.62,ol)*smoothstep(.22,.36,ol-min(nb*.25,mn+.12));}
float3 sat(float3 c,float k){return saturate(lerp(L(c).xxx,c,k));}
float3 glow(float2 u,float k){float3 c=0; float w=0; for(int i=0;i<16;i++){float a=i*2.39996; float r=sqrt((i+.5)/16); c+=g(u+float2(cos(a),sin(a))*r*k*px)*(1-r*.5); w+=1-r*.5;} return c/w;}

// ---- extra passes, drawn at a quarter of the size ----
static const float W[5] = { .227, .1946, .1216, .054, .0162 };
float4 blur(float2 u, float2 d) { float4 c = T.SampleLevel(S, u, 0) * W[0]; for (int k = 1; k < 5; k++) c += (T.SampleLevel(S, u + d * k, 0) + T.SampleLevel(S, u - d * k, 0)) * W[k]; return c; }
float4 BlurAcross(V i) : SV_Target { return blur(i.u, float2(px.x * 6, 0)); }
float4 BlurDown(V i) : SV_Target { return blur(i.u, float2(0, px.y * 6)); }

// only the bright parts, for the glow in Cinema
float4 Bright(V i):SV_Target{float3 c=0; for(int y=0;y<2;y++)for(int x=0;x<2;x++)c+=g(i.u+(float2(x,y)*2-1)*px); c*=.25; float l=L(c); return float4(c*smoothstep(.72,1.0,l),1);}

// ---- the looks ----
// ---- Reflective ----
// All we have is a flat picture, so this guesses: which colours are ground, where the horizon is, what stands on the
// ground and where it touches it. The guesses about the whole picture are made by SceneGuess.cs from the Tiny pass.
cbuffer G : register(b1)
{
    float4 floors[8];   // colours the ground has; w: how sure
    float4 skies[8];
    float4 low;         // sky colour by the horizon; w: how high the horizon is
    float4 high;        // sky colour further up; w: is there any sky
    float4 sun;         // xy: where it is, z: can you see it, w: how bright the picture is
};

// the same colour in a bit more or less light hardly counts as different
float apart(float3 a, float3 b)
{
    float light = clamp((dot(a, b) + .0004) / (dot(b, b) + .0004), .72, 1.35);
    return length(a - b * light) * 1.9 + abs(light - 1) * .22;
}

float like(float3 c, float4 list[8], float near, float far)
{
    float best = 9;
    [unroll] for (int k = 0; k < 8; k++) best = min(best, apart(c, list[k].rgb) + (list[k].w > 0 ? (1 - list[k].w) * .2 : 9));
    return 1 - smoothstep(near, far, best);
}

float floorLike(float3 c) { return like(c, floors, .07, .17); }

float4 Tiny(V i) : SV_Target
{
    float3 c = 0;
    [unroll] for (int k = 0; k < 16; k++) c += g(i.u + (float2(k % 4, k / 4) - 1.5) / 4 / float2(96, 54));
    return float4(c / 16, 1);
}

// quarter size. x: something that isn't ground or sky, y: ground
float4 Ground(V i) : SV_Target
{
    float3 c = 0; // a bit blurred, so studs and small patterns on the ground don't matter
    [unroll] for (int k = 0; k < 9; k++) c += g(i.u + px * (float2(k % 3, k / 3) - 1) * 3) / 9;
    float floor_ = floorLike(c) * smoothstep(low.w - .012, low.w + .004, i.u.y);
    float sky = like(c, skies, .1, .22) * (1 - smoothstep(low.w - .004, low.w + .02, i.u.y));
    return float4((1 - floor_) * (1 - sky), floor_, 0, 0);
}

// Fills in lines and dots that are too thin to matter, like the edge between two floor colours or a name tag.
float4 Clean(V i) : SV_Target
{
    float2 d = px * 6, c = T.SampleLevel(S, i.u, 0).xy;
    float2 l = T.SampleLevel(S, i.u - float2(d.x, 0), 0).xy, r = T.SampleLevel(S, i.u + float2(d.x, 0), 0).xy;
    float2 u = T.SampleLevel(S, i.u - float2(0, d.y), 0).xy, b = T.SampleLevel(S, i.u + float2(0, d.y), 0).xy;
    return float4(min(c.x, min(max(l.x, r.x), max(u.x, b.x))), max(c.y, max(min(l.y, r.y), min(u.y, b.y))), 0, 0);
}

// Walks up from every bit of ground to whatever is above it. z: where that thing starts, w: where it ends.
float4 Foot(V i) : SV_Target
{
    float2 here = T.SampleLevel(S, i.u, 0).xy;
    if (here.y < .05) return float4(here, here.x > .5 ? 9 : 0, 0);
    const float st = 1.0 / 110;
    float y = floor(i.u.y / st) * st, from = 0, to = 0; int run = 0; // the same steps for every row, or they all find something else
    [loop] for (int k = 0; k < 100; k++)
    {
        y -= st;
        if (y < 0) break;
        bool solid = T.SampleLevel(S, float2(i.u.x, y), 0).x > .5;
        if (from == 0)
        {
            run = solid ? run + 1 : 0;
            if (run < 3) continue; // names and other thin things don't count
            from = y + st * 2; run = 0;
            float into = st * .5; // big steps to find it, small ones to get the exact spot
            [unroll] for (int m = 0; m < 4; m++) { from += T.SampleLevel(S, float2(i.u.x, from + into), 0).x > .5 ? into : 0; into *= .5; }
        }
        else
        {
            run = solid ? 0 : run + 1;
            if (run < 3) continue;
            // a window has the colour of the sky too, but then the house goes on above it
            if (T.SampleLevel(S, float2(i.u.x, y), 0).y < .5 && max(T.SampleLevel(S, float2(i.u.x, y - .03), 0).x, T.SampleLevel(S, float2(i.u.x, y - .07), 0).x) > .5) { run = 0; continue; }
            to = y + st * 2.5;
            if (T.SampleLevel(S, float2(i.u.x, y), 0).y > .5) to = -to; // minus: there's more ground behind it
            break;
        }
    }
    return float4(here, from, to);
}

// An arm hangs above the ground, so it has to be mirrored around the feet, not around the hand. If something sticks out
// sideways, this looks for the lowest point of what it's attached to. y: where to mirror, z and w like in Foot.
float4 Contact(V i) : SV_Target
{
    float4 f = T.SampleLevel(P, i.u, 0);
    float at = f.z;
    if (f.z > 0 && f.z < 2 && i.u.y < 2 * (f.z + .22) - abs(f.w)) // further down there is nothing left to mirror
    {
        // an arm can be a bit away from the body, so it's tried at three heights
        const float st = .0068; static const float UP[3] = { .014, .045, .085 };
        [loop] for (int h_ = 0; h_ < 3; h_++)
        {
            float row = f.z - UP[h_], lowest = f.z; bool sticksOut = false;
            if (T.SampleLevel(S, float2(i.u.x, row), 0).x < .5) break;
            [loop] for (int side = -1; side < 2; side += 2)
            {
                int gap = 0;
                [loop] for (int k = 1; k <= 12; k++)
                {
                    float x = i.u.x + side * st * k;
                    gap = T.SampleLevel(S, float2(x, row), 0).x < .5 ? gap + 1 : 0;
                    if (gap == 2) { sticksOut = true; break; }
                    float z = T.SampleLevel(P, float2(x, i.u.y), 0).z;
                    if (gap == 0 && (z - f.z < .22 || z > 2)) lowest = max(lowest, z);
                }
            }
            if (sticksOut) at = max(at, lowest);
        }
        if (at > 2) at = i.u.y - f.z < .22 ? 0 : f.z; // still next to the legs: the feet are further down
    }
    return float4(f.x, at, f.z, f.w);
}

// A player or a tree has two edges. Where the columns keep jumping between different things it's just a mess of strips,
// so those fade out. x: minus how clear it is, only for ground with something to mirror.
float4 Settle(V i) : SV_Target
{
    float4 f = T.SampleLevel(P, i.u, 0);
    if (f.y <= 0) return f;
    float jumps = 0, last = T.SampleLevel(P, i.u - float2(px.x * 78, 0), 0).y;
    [unroll] for (int k = -12; k <= 12; k++)
    {
        float at = T.SampleLevel(P, i.u + float2(px.x * 6 * k, 0), 0).y;
        jumps += abs(at - last) > .02 ? 1 : 0;
        last = at;
    }
    f.x = -(1 - smoothstep(3, 6.5, jumps));
    return f;
}

float groundAt(float3 c, float y)
{
    float f = 0;
    [branch] if (y > low.w) f = floorLike(c) * smoothstep(0, .012, y - low.w);
    return f;
}

// f: how much this is ground
float4 wetGround(V i, float3 c, float f)
{
    float2 p = i.u / px;
    float horizon = low.w, down = max(i.u.y - horizon, 0);
    if (f < .01) return float4(c, 1);

    // wet ground: darker and a bit richer, with a soft shine of the sky that's strongest far away
    float lit = L(c);
    float3 wet = sat(c * .74, 1.12);
    float shine = .05 + .27 * exp(-down * 5.5);
    float3 sky = lerp(low.rgb, high.rgb, saturate(down * 1.6));
    float3 o = lerp(wet, sky, shine * lerp(.75, 1.15, saturate(lit * 1.6)));

    // small ripples, bigger up close
    float close = saturate(down * 1.8);
    float2 r = (float2(n(float2(p.x / 70, p.y / 10 + time * 1.1)), n(float2(p.x / 50 + 7, p.y / 8 - time * .8))) - .5) * px * float2(7, 9) * (.25 + close);

    float4 b = B.SampleLevel(P, i.u, 0), left = B.SampleLevel(P, i.u - float2(px.x * 8, 0), 0), right = B.SampleLevel(P, i.u + float2(px.x * 8, 0), 0);
    if (left.y > 0 && abs(left.y - right.y) < .012) b = left; // one odd column between two that agree
    if (b.y > 0)
    {
        // a road or a brick with ground behind it lies flat, so there's nothing to mirror
        float tall = b.z - abs(b.w);
        tall = b.w < 0 ? smoothstep(.055, .11, tall) : smoothstep(.015, .04, tall); b.w = abs(b.w);
        float far = i.u.y - b.y, soft = 1 + far * 26; // blurrier the further it is from the feet
        float4 m = 0;
        [unroll] for (int k = 0; k < 9; k++)
        {
            float a = k * 2.39996, q = sqrt((k + .5) / 9);
            float2 s = float2(i.u.x, 2 * b.y - i.u.y) + r + float2(cos(a) * .6, sin(a)) * q * soft * px;
            float there = max(B.SampleLevel(S, s, 0).x, smoothstep(b.w, b.w + .02, s.y) * .9) * smoothstep(b.w - .008, b.w + .004, s.y) * step(s.y, b.z + .004) * smoothstep(.065, .11, s.y) * (s.x > .8 && s.y < .26 ? 0 : 1); // the leaderboard is up there
            m += float4(g(s), 1) * smoothstep(.25, .75, there);
        }
        m /= 9;
        float k2 = .70 * tall * saturate(-b.x) * exp(-far * 2.0) * smoothstep(-.001, .006, far) * smoothstep(.01, .05, down) * lerp(.3, 1, smoothstep(.01, .03, b.z - horizon));
        float3 seen = m.rgb / max(m.a, .001);
        o = lerp(o, seen * (1 - .22 * L(seen)), m.a * k2);
    }
    return float4(lerp(c, saturate(o), f), 1);
}

float4 Reflective(V i) : SV_Target
{
    float3 c = g(i.u);
    return wetGround(i, c, groundAt(c, i.u.y));
}

// ---- RTX ----
// Not real ray tracing, there are no rays in a flat picture. It does what the RTX videos look like: warm sun and cooler
// shade, light rays, lamps that glow, light that takes the colour of what's around, and soft shadows on the ground.
float3 small(float2 u) { float3 c = 0; [unroll] for (int k = 0; k < 16; k++) c += g(u + px * (float2(k % 4, k / 4) - 1.5) * 2); return c / 16; }
float skyLike(float3 c, float y) { return like(c, skies, .1, .22) * (1 - smoothstep(low.w - .09, low.w + .02, y)); }

float toSun(float2 u) { return length((u - sun.xy) * float2(px.y / px.x, 1)); }

// Bright letters: a lot darker on both sides. keep() also takes the edge next to something dark, and that leaves an outline.
float letters(float2 u, float l)
{
    float thin = 0;
    [unroll] for (int k = 0; k < 4; k++)
    {
        float2 d = float2(k == 1 ? 0 : 1, k == 0 ? 0 : k == 3 ? -1 : 1) * px * (k < 2 ? 5 : 3.6);
        thin = max(thin, l - max(L(g(u + d)), L(g(u - d))));
    }
    return smoothstep(.45, .62, l) * smoothstep(.16, .3, thin);
}

// what glows: very bright or bright and colourful. w: how bright it is
float4 Glow(V i) : SV_Target
{
    float3 c = small(i.u); float l = L(c), mx = max(c.r, max(c.g, c.b)), mn = min(c.r, min(c.g, c.b));
    return float4(c * max(smoothstep(.78, 1, l), smoothstep(.45, .9, (mx - mn) * mx)) * (1 - skyLike(c, i.u.y) * .8), l);
}
// twice, small steps first: big steps alone leave a grid
float4 NearAcross(V i) : SV_Target { return blur(i.u, float2(px.x * 9, 0)); }
float4 NearDown(V i) : SV_Target { return blur(i.u, float2(0, px.y * 9)); }
float4 SpreadAcross(V i) : SV_Target { return blur(i.u, float2(px.x * 20, 0)); }
float4 SpreadDown(V i) : SV_Target { return blur(i.u, float2(0, px.y * 20)); }

// the light that bounces off things; strong colours count for more. w: how much of it there is
float4 Around(V i) : SV_Target
{
    float3 c = small(i.u); float mx = max(c.r, max(c.g, c.b)), mn = min(c.r, min(c.g, c.b)), w = .15 + mx * (mx - mn) * 1.6;
    return float4(c * w, w);
}
float4 FarAcross(V i) : SV_Target { return blur(i.u, float2(px.x * 34, 0)); }
float4 FarDown(V i) : SV_Target { return blur(i.u, float2(0, px.y * 34)); }

// the light from the sky. w: something that isn't ground or sky, so it's in the way of the light
float4 Shine(V i) : SV_Target
{
    float3 c = small(i.u); float sky = skyLike(c, i.u.y);
    float floor_ = floorLike(c) * smoothstep(low.w - .012, low.w + .004, i.u.y);
    float d = toSun(i.u), disc = sun.z * smoothstep(.8, .97, L(c)) * exp(-d * d * 60);
    float3 light = c * sky * smoothstep(.25, .8, L(c)) * lerp(1, .35 + 1.2 * exp(-d * 4), sun.z) + disc * 3; // with a sun, most of it comes from there
    return float4(light, (1 - floor_) * (1 - sky) * (1 - disc));
}

// Smears the sky away from the sun, which leaves rays where a tree or a house is in the way. The shadow goes the same way,
// and only as far as it would on the ground there: short in the distance, longer up close.
float4 rays(float2 u, float reach, float shade)
{
    float2 to = sun.xy - u; float4 c = 0; float w = 0;
    float2 up = float2(clamp(to.x, -.6, .6) * 1.3, -1) * max(u.y - low.w, 0) * shade;
    [unroll] for (int k = 0; k < 10; k++)
    {
        float a = k / 10.0, m = 1 - a * .75;
        c.rgb += T.SampleLevel(S, u + to * a * reach, 0).rgb * m;
        c.a += T.SampleLevel(S, u + up * a, 0).a * m;
        w += m;
    }
    return c / w;
}
float4 RaysFar(V i) : SV_Target { return rays(i.u, .62, .26); }
float4 RaysNear(V i) : SV_Target { return rays(i.u, .09, .05); }

float4 Rtx(V i) : SV_Target
{
    float3 raw = g(i.u); float l = L(raw);
    float4 near = Near.SampleLevel(S, i.u, 0), wide = Wide.SampleLevel(S, i.u, 0), ray = Rays.SampleLevel(S, i.u, 0);
    float f = groundAt(raw, i.u.y), sky = skyLike(raw, i.u.y), day = high.w * smoothstep(.2, .55, L(low.rgb));

    float dark = 1 - smoothstep(.16, .42, sun.w); // night and dim places, where lamps matter

    float3 c = pow(raw, lerp(2.35, 1.9, dark)); // light adds up right this way
    float open = 1 - smoothstep(.55, .85, near.w); // a white menu or wall shouldn't glow over its own text

    // corners and gaps get darker, and small shapes stand out more
    float below = near.w - l;
    c *= 1 - .42 * smoothstep(.02, .3, below) * smoothstep(0, .1, l) * (1 - sky);
    c *= 1 + clamp((l - near.w) * .8, -.12, .4) * (1 - sky);
    float shadow = f * smoothstep(.1, .75, ray.a);
    c *= 1 - lerp(.55, .72, day) * shadow; // soft shadow on the ground

    // the sun is warm, and the shade gets its light from the blue sky
    float blue = sky * smoothstep(0, .12, raw.b - raw.r); // only that: a grey wall can look just like a cloud
    float lit = smoothstep(-.36, .2, l - near.w * .8) * smoothstep(.05, .5, lerp(l, near.w, .5)) * (1 - shadow);
    float3 tone = lerp(float3(.72, .90, 1.24), float3(1.34, 1.06, .70), lit);
    c *= lerp(1, tone, day * lerp(.3, .85, open) * (1 - blue * .85));

    c *= 1 + .5 * sky * day * smoothstep(.4, .9, l); // bright clouds

    // light takes the colour of what it bounced off
    float3 bounce = wide.rgb / max(wide.w, .001);
    c *= lerp(1, clamp(bounce / max(L(bounce), .05), .35, 2.2), .4 * (1 - blue));
    c += wide.rgb * wide.rgb * lerp(.05, .22, dark) * (1 - l);

    // lamps and signs light up what's next to them, and the sky shines past the edges of things
    c += near.rgb * (.25 + c * 1.6) * lerp(.3, 1, open) * lerp(.4, 1.7, dark);
    float3 beam = max(ray.rgb - .16, 0); beam = beam * beam / (1 + 3 * dot(beam, beam)); // or it's fog in front of a white wall
    c += beam * float3(1.2, .98, .70) * (.8 * sun.z + .95 * day) * open * (1 - blue * .5);
    float d = toSun(i.u), bare = max(sky, smoothstep(.8, .95, l));
    c += float3(1.2, .95, .62) * sun.z * (1.6 * exp(-d * d * 110) * bare + .3 * exp(-d * 6.5) * lerp(.45, 1, bare));

    // like film: deep shadows, bright parts that don't clip. Dark games get a bit more light
    c *= 1.04 * clamp(pow(.34 / max(sun.w, .02), .45), .8, 1.7);
    c = saturate(c * (2.51 * c + .03) / (c * (2.43 * c + .59) + .14));
    c = sat(pow(saturate(c * 1.12), 1 / 2.1), 1.2 + .12 * blue);
    float2 v = i.u - .5; c *= 1 - dot(v, v) * .6;
    return float4(lerp(c, raw, letters(i.u, l) * .85), 1); // text stays readable
}

float4 HandDrawn(V i):SV_Target{
 float2 p=i.u/px; float t=floor(time*6); float2 j=(float2(n(p/22+t*7.1),n(p/22+31+t*3.7))-.5)*px*4.0; float2 u=i.u+j; float2 e=px*1.6;
 float3 a=g(u+e*float2(-1,-1)),b=g(u+e*float2(0,-1)),c=g(u+e*float2(1,-1)),d=g(u+e*float2(-1,0)),f=g(u+e*float2(1,0)),k=g(u+e*float2(-1,1)),m=g(u+e*float2(0,1)),q=g(u+e);
 float3 gx=-a-2*d-k+c+2*f+q, gy=-a-2*b-c+k+2*m+q; float ed=sqrt(dot(gx,gx)+dot(gy,gy));
 float3 s=(g(u)*2+b+d+f+m)/6; float l=L(s); float lv=floor(l*5+.5)/5; float3 col=s*(lv/max(l,.04)); col=saturate(lerp(L(col).xxx,col,1.35)*1.06+.03);
 float w=n(p/3+t)*.6; float ha=abs(frac((p.x+p.y)/9+n(p/26)*.7)-.5)*2; float hb=abs(frac((p.x-p.y)/9+n(p/26+9)*.7)-.5)*2;
 col*=1-.34*smoothstep(.45,.8,ha)*step(l,.42)-.30*smoothstep(.45,.8,hb)*step(l,.24);
 col*=.96+.07*n(p/2.2); float ink=smoothstep(.34,.72,ed-w*.14); 
 // small bright details (text, icons) stay as Roblox drew them
 float3 o=g(i.u); float ol=L(o); float nb=0; for(int y=0;y<2;y++)for(int x=0;x<2;x++)nb+=L(g(i.u+(float2(x,y)*2-1)*px*4)); float mn=min(min(L(g(i.u+px*float2(5,0))),L(g(i.u-px*float2(5,0)))),min(L(g(i.u+px*float2(0,5))),L(g(i.u-px*float2(0,5)))));
 float txt=smoothstep(.45,.62,ol)*smoothstep(.22,.36,ol-min(nb*.25,mn+.12)); ink*=1-txt; col=lerp(col,o,txt); return float4(lerp(col,float3(.035,.05,.035),ink),1);}

float4 Neon(V i):SV_Target{float3 c=g(i.u); float e=smoothstep(.18,.9,edge(i.u,1.2)); float h2=0; [unroll] for(int k=0;k<8;k++){float a=k*.785; h2+=smoothstep(.25,1.1,edge(i.u+float2(cos(a),sin(a))*px*7,1.5));} h2/=8;
 float mx=max(c.r,max(c.g,c.b)),mn=min(c.r,min(c.g,c.b)); float3 pal=.5+.5*cos(6.283*(i.u.x*.45+i.u.y*.7+time*.08+float3(0,.36,.62))); float3 hue=lerp(pal,c/max(mx,.05),saturate((mx-mn)*3)); return float4(c*float3(.05,.04,.12)+hue*(e*1.1+h2*.75)+e*e*.35,1);}

float4 Cinema(V i):SV_Target{
 float3 c=g(i.u); float3 b=(g(i.u+float2(px.x,0))+g(i.u-float2(px.x,0))+g(i.u+float2(0,px.y))+g(i.u-float2(0,px.y)))*.25; c+=(c-b)*.45;
 c+=B.Sample(S,i.u).rgb*.38; c=c*(1+c*.18)/(1+c*.32)*1.06; float l=L(c); c=lerp(l.xxx,c,1.24); c=lerp(c*float3(.90,.99,1.10),c*float3(1.08,1.01,.90),saturate(l*1.3));
 c=saturate(c); c=lerp(c,c*c*(3-2*c),.55); float2 v=i.u-.5; return float4(c*(1-dot(v,v)*.62),1);}

float4 ComicBook(V i):SV_Target{float3 c=(g(i.u)*2+g(i.u+px*float2(2,0))+g(i.u-px*float2(2,0))+g(i.u+px*float2(0,2))+g(i.u-px*float2(0,2)))/6; float l=L(c); float lv=(floor(l*4)+.7)/4; float3 o=sat(c*lv/max(l,.05),1.7);
 float2 p=i.u/px; float2 r=float2(p.x+p.y,p.x-p.y)*.7071/7; float d=length(frac(r)-.5); float sz=saturate(1-l*1.45)*.62; o*=lerp(1,.45,smoothstep(sz+.08,sz-.08,d)*step(.08,sz)); o=lerp(o,o*float3(1.08,1.02,.86),.8); float kp=keep(i.u); return float4(lerp(o*(1-smoothstep(.55,.85,edge(i.u,1.8))),g(i.u),kp),1);}

float4 Dream(V i):SV_Target{float3 c=g(i.u); float3 b=glow(i.u,26); float3 o=1-(1-c)*(1-b*b*.75); o=lerp(o,b,.18); float l=L(o); o=lerp(o,lerp(float3(.42,.30,.62),float3(1,.86,.80),l),.32); o=sat(o,1.25)*1.03; float2 v=i.u-.5; return float4(saturate(o+float3(.10,.04,.08)*dot(v,v)*2),1);}

float4 Retro(V i):SV_Target{
 float s=max(2,floor(1/px.y/240)); float2 q=(floor(i.u/px/s)+.5)*s*px; float3 c=g(q); int2 b=int2(i.u/px/s)%4;
 static const float M[16]={0,8,2,10,12,4,14,6,3,11,1,9,15,7,13,5}; float d=(M[b.y*4+b.x]+.5)/16-.5; c=saturate(lerp(L(c).xxx,c,1.25)); c=floor(c*7+d+.5)/7;
 float line_=frac(i.u.y/px.y/s); return float4(c*(line_>.6?.86:1.03),1);}

float4 OldHandheld(V i):SV_Target{float s=max(3,floor(1/px.y/200)); float2 q=(floor(i.u/px/s)+.5)*s*px; float3 c=0; for(int y=0;y<2;y++)for(int x=0;x<2;x++)c+=g(q+(float2(x,y)-.5)*px*s*.5); float l=L(c/4); int2 b=int2(i.u/px/s)%2; float d=(b.x*2+b.y*3-4*b.x*b.y+.5)/4-.5; l=saturate((l-.08)*1.25); int k=clamp((int)floor(l*4+d*.7),0,3); float3 P[4]={float3(.06,.22,.06),float3(.19,.38,.19),float3(.55,.67,.06),float3(.68,.80,.12)}; float2 f=frac(i.u/px/s); return float4(P[k]*(min(f.x,f.y)<.16?.90:1),1);}
