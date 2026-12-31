// PSYstrap frame generator (see Integrations\Shaders\FrameGenerator.cs). Finds out how everything moved between two real
// frames, then draws what was in between. Runs on copies of the Roblox picture, never inside Roblox.
Texture2D A : register(t0);    // the older frame
Texture2D N : register(t1);    // the newer one
Texture2D F : register(t2);    // xy: how far things moved from A to N, z: how badly that fits
Texture2D M : register(t3);    // things that stand still on the screen, like text (while finding movement: how the camera turned)
Texture2D R : register(t4);    // x: does the movement explain this place, y: did it stay the same, z: like x, but strict
SamplerState S : register(s0); // smooth
SamplerState P : register(s1); // exact pixels

// px: one pixel of the game; cell: one square of F; mip: which size of the small pictures; phase: 0 is A, 1 is N
cbuffer C : register(b0) { float2 px; float2 cell; float mip; float phase; float2 pad; };

struct V { float4 p : SV_Position; float2 u : TEXCOORD; };

V VS(uint i : SV_VertexID)
{
    V o;
    o.u = float2((i << 1) & 2, i & 2);
    o.p = float4(o.u * float2(2, -2) + float2(-1, 1), 0, 1);
    return o;
}

float4 Same(V i) : SV_Target { return float4(A.SampleLevel(P, i.u, 0).rgb, 1); }

// half size, the start of a stack of smaller and smaller ones
float4 Half(V i) : SV_Target { return float4(A.SampleLevel(S, i.u, 0).rgb, 1); }
float unlike(float3 a, float3 b) { return dot(abs(a - b), float3(.4, .4, .4)); }

// ---- movement ----
// Both frames are compared around the middle of the movement, so every spot of the new picture gets an answer.
// F holds xy: the movement, z: how badly it fits, w: how much there is to see here (a plain wall says nothing)
// Nine spots, spread out more when a bigger area has to fit.
float fits(float2 u, float2 v, float2 st, int reach)
{
    float sum = 0; float2 wide = st * (reach == 2 ? 1.7 : 1);
    [unroll] for (int k = 0; k < 9; k++)
    {
        float2 at = u + float2(k % 3 - 1, k / 3 - 1) * wide;
        sum += unlike(A.SampleLevel(S, at - v * .5, mip).rgb, N.SampleLevel(S, at + v * .5, mip).rgb);
    }
    return sum / 9;
}

// Turning the camera moves the whole picture in one certain way, whatever is on it.
// cam: how much it turned left/right, up/down and tilted; w: how far it's zoomed in
float2 turned(float2 u, float4 cam)
{
    float2 q = (u - .5) / px / cam.w;
    return (cam.x * float2(1 + q.x * q.x, q.x * q.y) + cam.y * float2(q.x * q.y, 1 + q.y * q.y) + cam.z * float2(-q.y, q.x)) * cam.w * px;
}

// the smallest picture: tries everything
float4 Search(V i) : SV_Target
{
    float2 st = px * exp2(mip + 1);
    float2 best = 0; float least = fits(i.u, 0, st, 2) - .002;
    [loop] for (int y = -5; y <= 5; y++)
        [loop] for (int x = -5; x <= 5; x++)
        {
            float2 v = float2(x, y) * st;
            float bad = fits(i.u, v, st, 2) + length(float2(x, y)) * .0006;
            if (bad < least) { least = bad; best = v; }
        }
    return float4(best, least, 0);
}

// bigger pictures: starts with what the smaller one found around here, then gets more exact
float4 Refine(V i) : SV_Target
{
    float2 st = px * exp2(mip + 1), size;
    F.GetDimensions(size.x, size.y);
    float2 best = 0; float least = fits(i.u, 0, st, 2) - .001; int k;
    float4 cam = M.Load(int3(0, 0, 0));
    [branch] if (cam.w > 0)
    {
        float2 v = turned(i.u, cam);
        float bad = fits(i.u, v, st, 2) - .003;
        if (bad < least) { least = bad; best = v; }
    }
    static const float2 AT[9] = { float2(0, 0), float2(-1, 0), float2(1, 0), float2(0, -1), float2(0, 1), float2(-1, -1), float2(1, -1), float2(-1, 1), float2(1, 1) };
    float2 from;
    [branch] if (least > .006) // the camera explains most of the picture, so that's often all there is to do
    {
        [loop] for (k = 0; k < 9; k++)
        {
            float2 v = F.SampleLevel(P, i.u + AT[k] / size, 0).xy;
            [branch] if (k > 0 && all(abs(v - best) < px)) continue;
            float bad = fits(i.u, v, st, 2) + (k == 0 ? 0 : .0008);
            if (bad < least) { least = bad; best = v; }
        }
        from = best;
        [loop] for (k = 1; k < 5; k++)
        {
            float2 v = from + AT[k] * st;
            float bad = fits(i.u, v, st, 2) + .0006;
            if (bad < least) { least = bad; best = v; }
        }
        from = best;
        [loop] for (k = 1; k < 5; k++)
        {
            float2 v = from + AT[k] * st * .5;
            float bad = fits(i.u, v, st, 2) + .0006;
            if (bad < least) { least = bad; best = v; }
        }
    }
    float detail = 0; float3 middle = N.SampleLevel(S, i.u + best * .5, mip).rgb;
    [loop] for (k = 1; k < 9; k++) detail += unlike(N.SampleLevel(S, i.u + best * .5 + AT[k] * st * 2, mip).rgb, middle);
    return float4(best, max(least, 0), detail / 8);
}

// How did the camera turn? 256 guesses, each from two random spots. The one most of the picture agrees with wins, and
// then gets more exact with everything that agrees.
RWTexture2D<float4> Camera : register(u0);
groupshared float scores[256];
groupshared float4 guesses[256];
#define SPOTS 480

float4 spot(uint k, out float2 at)
{
    uint2 size; F.GetDimensions(size.x, size.y);
    uint2 cellAt = (uint2(k % 30, k / 30) * 2 + 1) * size / uint2(60, 32);
    at = (cellAt + .5) / size;
    return F.Load(int3(cellAt, 0));
}

void add(inout float3x3 m, inout float3 r, float2 at, float2 v, float zoom, float w)
{
    float2 q = (at - .5) / px / zoom, d = v / px / zoom;
    float3 x = float3(1 + q.x * q.x, q.x * q.y, -q.y), y = float3(q.x * q.y, 1 + q.y * q.y, q.x);
    m += w * (float3x3(x * x.x, x * x.y, x * x.z) + float3x3(y * y.x, y * y.y, y * y.z));
    r += w * (x * d.x + y * d.y);
}

float3 solve(float3x3 m, float3 r)
{
    float d = determinant(m);
    if (abs(d) < 1e-9) return 0;
    float3x3 t = transpose(m);
    return float3(dot(r, cross(t[1], t[2])), dot(t[0], cross(r, t[2])), dot(t[0], cross(t[1], r))) / d;
}

// buttons and you yourself stand still while everything else moves, and what's low is close and moves in its own way
float matters(float4 f, float2 at) { return min(f.w, .06) * (length(f.xy / px) < 3 ? .3 : 1) * (at.y < .6 ? 1 : .5); }

float agrees(float4 f, float2 at, float4 cam)
{
    float2 off = (f.xy - turned(at, cam)) / px;
    float room = 7 + length(f.xy / px) * .05; // the squares are only exact to a few pixels here
    return saturate(1 - dot(off, off) / (room * room)) * matters(f, at) * saturate(1 - f.z * 12);
}

[numthreads(256, 1, 1)] void FindCamera(uint id : SV_GroupIndex)
{
    uint seed = id * 7919 + 13; float2 at; uint k;
    static const float ZOOM[8] = { .714, .714, .714, .714, .714, .5, 1.07, 1.87 }; // 70 degrees is what nearly every game has
    float4 cam = float4(0, 0, 0, ZOOM[id % 8] / px.y);
    float3x3 m = 0; float3 r = 0; uint used = 0;
    [loop] for (k = 0; k < 64 && used < 2; k++)
    {
        seed = seed * 1664525 + 1013904223;
        float4 f = spot((seed >> 8) % SPOTS, at);
        if (f.w > .012 && f.z < .06) { add(m, r, at, f.xy, cam.w, 1); used++; }
    }
    cam.xyz = used == 2 && id > 0 ? solve(m, r) : 0; // one of them is "it didn't"
    float score = 0;
    [loop] for (k = 0; k < SPOTS; k++) { float4 f = spot(k, at); score += agrees(f, at, cam); }
    scores[id] = score; guesses[id] = cam;
    GroupMemoryBarrierWithGroupSync();
    if (id != 0) return;

    uint win = 0; float all = 0;
    [loop] for (k = 1; k < 256; k++) if (scores[k] > scores[win] * 1.02) win = k;
    cam = guesses[win];
    [loop] for (int round_ = 0; round_ < 3 && win > 0; round_++)
    {
        m = 0; r = 0;
        [loop] for (k = 0; k < SPOTS; k++) { float4 f = spot(k, at); add(m, r, at, f.xy, cam.w, agrees(f, at, cam)); }
        float3 better = solve(m, r);
        if (any(better != 0)) cam.xyz = better;
    }
    [loop] for (k = 0; k < SPOTS; k++) { float4 f = spot(k, at); all += matters(f, at); }
    Camera[uint2(0, 0)] = scores[win] > all * .06 && win > 0 ? cam : 0;
}

// throws out odd ones: takes the movement that's closest to all the others around it
float4 Calm(V i) : SV_Target
{
    float4 all[9]; int k, m;
    [unroll] for (k = 0; k < 9; k++) all[k] = F.SampleLevel(P, i.u + (float2(k % 3, k / 3) - 1) * cell, 0);
    float4 best = all[4]; float least = 1e9;
    [unroll] for (k = 0; k < 9; k++)
    {
        float sum = k == 4 ? -.5 : 0;
        [unroll] for (m = 0; m < 9; m++) sum += length((all[k].xy - all[m].xy) / px);
        if (sum < least) { least = sum; best = all[k]; }
    }
    return best;
}

// The squares are coarser than the edges of things, so every small spot picks whichever movement around it fits best.
float4 Pick(V i) : SV_Target
{
    float2 st = px * exp2(mip + 1), size;
    F.GetDimensions(size.x, size.y);
    float2 best = F.SampleLevel(S, i.u, 0).xy, corner = (floor(i.u * size - .5) + .5) / size;
    float least = fits(i.u, best, st, 1) - .002;
    float4 cam = M.Load(int3(0, 0, 0));
    // a name tag moves with the player under it, so squares further down get asked too
    static const float2 FAR[6] = { float2(0, 2), float2(0, 4), float2(0, 7), float2(-4, 2), float2(4, 2), float2(0, -3) };
    [loop] for (int k = 0; k < 12; k++)
    {
        if (k == 4 && cam.w <= 0) continue;
        float2 v = k < 4 ? F.SampleLevel(P, corner + float2(k & 1, k >> 1) / size, 0).xy : k == 4 ? turned(i.u, cam) : k == 5 ? 0 : F.SampleLevel(P, i.u + FAR[k % 6] / size, 0).xy;
        [branch] if (all(abs(v - best) < px * .6)) continue; // the same thing again
        float bad = fits(i.u, v, st, 1) + (k < 4 ? .002 : k == 4 ? -.004 : k == 5 ? .001 : .004);
        if (bad < least) { least = bad; best = v; }
    }
    // A health bar or your own head: what's left and right of it can match so well that it seems to be gone. If it didn't
    // change and has another colour than what would replace it, it's in front.
    if (any(best != 0))
    {
        float3 here = N.SampleLevel(S, i.u, mip).rgb;
        [branch] if (unlike(here, A.SampleLevel(S, i.u, mip).rgb) < .03 && unlike(here, N.SampleLevel(S, i.u + best * .5, mip).rgb) > .05)
        {
            float still = fits(i.u, 0, st, 1);
            if (still < .014) { best = 0; least = still; }
        }
    }
    return float4(best, max(least, 0), 0);
}

// ---- text and buttons ----
// They don't move with the world. If a line has the same direction and strength in both frames, it stands still on the
// screen. (Text is often a bit see-through, so the colour itself does change.)
float2 slope(Texture2D t, float2 u)
{
    static const float3 K = float3(.299, .587, .114);
    return float2(dot(t.SampleLevel(P, u + float2(px.x, 0), 0).rgb - t.SampleLevel(P, u - float2(px.x, 0), 0).rgb, K), dot(t.SampleLevel(P, u + float2(0, px.y), 0).rgb - t.SampleLevel(P, u - float2(0, px.y), 0).rgb, K));
}

// x: there's a line here, y: and it's the same in both frames
float4 Edges(V i) : SV_Target
{
    float2 n = slope(N, i.u);
    [branch] if (dot(n, n) < .0003) return 0; // most of the picture
    float2 a = slope(A, i.u);
    float most = max(length(a), length(n)), line_ = smoothstep(.02, .06, most);
    return float4(line_, line_ * (1 - smoothstep(.2, .4, length(a - n) / max(most, .001))), 0, 0);
}

// A name tag that moves a bit covers part of itself, so some of its lines seem to stand still. In real menus nearly all of
// them do, so the lines around here get a vote.
// x: stands still. y: how often it did lately. A menu is there for many frames, so it's still known when something busy
// goes by behind it and its lines do change for a moment.
float4 Still(V i) : SV_Target
{
    float2 around = A.SampleLevel(S, i.u, 3).xy + A.SampleLevel(S, i.u, 4).xy;
    float now = A.SampleLevel(P, i.u, 0).y * smoothstep(.45, .7, around.y / max(around.x, .004));
    float often = lerp(N.SampleLevel(P, i.u, 0).y, now, now > .5 ? .2 : .1);
    return float4(max(now, smoothstep(.35, .6, often)), often, 0, 0);
}

// ---- the new picture ----
// smooth sampling makes a picture blurry, this keeps it sharp
float3 sharp(Texture2D t, float2 u)
{
    float2 at = u / px, c = floor(at - .5) + .5, f = at - c;
    float2 w0 = f * (-.5 + f * (1 - .5 * f)), w1 = 1 + f * f * (-2.5 + 1.5 * f), w2 = f * (.5 + f * (2 - 1.5 * f)), w3 = f * f * (-.5 + .5 * f);
    float2 w = w1 + w2, m = (c + w2 / w) * px, l = (c - 1) * px, r = (c + 2) * px;
    float3 o = t.SampleLevel(S, float2(m.x, l.y), 0).rgb * w.x * w0.y + t.SampleLevel(S, float2(l.x, m.y), 0).rgb * w0.x * w.y
        + t.SampleLevel(S, m, 0).rgb * w.x * w.y + t.SampleLevel(S, float2(r.x, m.y), 0).rgb * w3.x * w.y + t.SampleLevel(S, float2(m.x, r.y), 0).rgb * w.x * w3.y;
    return saturate(o / (w.x * w0.y + w0.x * w.y + w.x * w.y + w3.x * w.y + w.x * w3.y));
}

float inside(float2 u) { return all(u >= 0 && u <= 1) ? 1 : 0; }

// does whatever is at u in one of the frames move like v?
float follows(float2 u, float2 v) { return 1 - smoothstep(2.5, 8, length((F.SampleLevel(S, u, 0).xy - v) / px)); }

// is there something at u that stayed where it was, like a health bar? (a plain floor looks like that too)
// The whole area has to: white letters that move over themselves don't change here and there either.
float stays(float2 u) { return smoothstep(.55, .85, R.SampleLevel(S, u, 1.5).y); }

// ---- can the guess be trusted here? ----
// Halfway between the frames, both of them should show the same thing. Where they don't, something is hidden in one of them
// or the movement is wrong. Decided for small areas, not pixels: neighbours that disagree look like crumbs.
float4 Trust(V i) : SV_Target
{
    float bad = 0, same = 0;
    [unroll] for (int k = 0; k < 4; k++)
    {
        float2 u = i.u + (float2(k & 1, k >> 1) - .5) * cell * .5, v = F.SampleLevel(P, u, 0).xy;
        float3 d = abs(A.SampleLevel(S, u - v * .5, 0).rgb - N.SampleLevel(S, u + v * .5, 0).rgb);
        bad = max(bad, max(d.x, max(d.y, d.z)) * inside(u - v * .5) * inside(u + v * .5));
        d = abs(A.SampleLevel(S, u, 0).rgb - N.SampleLevel(S, u, 0).rgb);
        same += 1 - smoothstep(.01, .03, max(d.x, max(d.y, d.z)));
    }
    return float4(1 - smoothstep(.06, .16, bad), same / 4, 1 - smoothstep(.02, .045, bad), 0);
}

float4 Between(V i) : SV_Target
{
    float2 u = i.u;
    float3 a0 = A.SampleLevel(P, u, 0).rgb, n0 = N.SampleLevel(P, u, 0).rgb;
    float3 near = phase < .5 ? a0 : n0;

    // a different place all of a sudden (teleport, respawn, a menu): nothing in between to show
    if (F.SampleLevel(P, .5, 20).z > .11) return float4(near, 1);

    // F says what moves through a spot halfway. Follow it to what's here at this moment.
    float2 v = F.SampleLevel(P, u, 0).xy;
    v = F.SampleLevel(P, u + v * (.5 - phase), 0).xy;
    // clearly right: one of them is enough, the one that's closer in time
    float sure = min(R.SampleLevel(P, u, 0).z, R.SampleLevel(S, u, 1).z) - M.SampleLevel(P, u, 0).x;
    float2 un0 = phase < .5 ? u - v * phase : u + v * (1 - phase);
    [branch] if (sure > .97 && inside(un0) > 0 && M.SampleLevel(P, un0, 0).x < .02) return float4(phase < .5 ? sharp(A, un0) : sharp(N, un0), 1);

    float2 ua = u - v * phase, un = u + v * (1 - phase);
    float3 a, n; // the one that's further away in time hardly counts, so it doesn't have to be that sharp
    [branch] if (phase < .5) { a = sharp(A, ua); n = N.SampleLevel(S, un, 0).rgb; } else { a = A.SampleLevel(S, ua, 0).rgb; n = sharp(N, un); }

    // text that isn't here must not be dragged along
    float wa = inside(ua) * (1 - .98 * M.SampleLevel(S, ua, 0).x), wn = inside(un) * (1 - .98 * M.SampleLevel(S, un, 0).x);

    // Where the two don't agree something is hidden in one of them, like the wall behind a player. A mix would show both
    // at once, so this takes the one where the thing at that spot really moves like this.
    float3 d = abs(a - n), d0 = abs(a0 - n0);
    float off = max(d.x, max(d.y, d.z)), off0 = max(d0.x, max(d0.y, d0.z)), differ = smoothstep(.05, .18, off);
    float fa = follows(ua, v) + .02, fn = follows(un, v) + .02;
    float part = lerp(phase, smoothstep(.3, .7, phase), differ);
    wa *= (1 - part + .001) * lerp(1, fa, differ); wn *= (part + .001) * lerp(1, fn, differ);

    // The edges of the picture have only one frame to go by. If that one has a health bar there, it's not what belongs here.
    float moves = smoothstep(1, 4, length(v / px)) * differ;
    wa *= 1 - .99 * stays(ua) * moves; wn *= 1 - .99 * stays(un) * moves;
    float3 o = (a * wa + n * wn) / max(wa + wn, 1e-5);
    o = lerp(o, near, (1 - smoothstep(.008, .03, wa + wn)) * max(differ, step(wa + wn, 1e-4)));

    // buttons and panels: it didn't change at all, and following the movement doesn't fit
    float panel = smoothstep(.03, .08, off) * (1 - smoothstep(.01, .02, off0)) * stays(u);
    float still = M.SampleLevel(P, u, 0).x, around = 0;
    [unroll] for (int k = 0; k < 4; k++) around = max(around, M.SampleLevel(P, u + float2(k < 2 ? k * 2 - 1 : 0, k < 2 ? 0 : k * 2 - 5) * px, 0).x);
    return float4(lerp(o, lerp(a0, n0, phase), max(panel, max(still, around * .85))), 1);
}
