namespace ProofLab.Rendering;

/// <summary>
/// WGSL for the bench renderer. <see cref="Common"/> holds the globals block and everything the raster path and
/// the path tracer share: noise, the studio environment, the material table and the surface detail (micro relief,
/// seeded defects, the engraved plate), so a defect looks the same rasterised and traced.
/// Modules are assembled per pipeline family because pipelines use automatic bind group layouts.
/// </summary>
internal static class Shaders
{
    /// <summary>Expects the including module to declare <c>g: Globals</c>, <c>markTex</c> and <c>markSamp</c>.</summary>
    public const string Common = """
        struct Globals {
            viewProj: mat4x4f, invViewProj: mat4x4f, lightViewProj: mat4x4f,
            camPos: vec4f,      // xyz, w = seconds
            lampPos: vec4f,     // xyz, w = intensity
            lampColor: vec4f,   // rgb, w = cos(outer cone)
            lampDir: vec4f,     // xyz from lamp to target, w = cos(inner cone)
            mode: vec4f,        // x = view mode (0 lit, 1 raking, 2 stress, 3 section), y = studio level, z = exaggeration, w = section cut x
            flags: vec4f,       // x = shadows, y = ssao samples, z = defect count, w = finding count
            size: vec4f,        // render width, height, 1/width, 1/height
            bench: vec4f,       // rgb, w = bench z
            accent: vec4f,      // rgb, w = selected finding index
            bad: vec4f,         // rgb, w = bloom strength
            caution: vec4f,     // rgb, w = exposure
            ink: vec4f,         // rgb, w = trace frame index
            plate: vec4f,       // engraved plate: centre x, centre y, half extent along y, half extent along x
            trace: vec4f,       // bounces, trace width, trace height, shadow texel
            far: vec4f,         // rgb the bench fades to: the page ground, pre-compensated for the tone map
            defects: array<vec4f, 16>,  // pairs: (position, radius), (direction, kind + depth / 2)
            findings: array<vec4f, 8>,  // position, w unused
        }

        const PI = 3.14159265;

        fn hash3(p: vec3f) -> f32 {
            var q = fract(p * vec3f(0.1031, 0.1030, 0.0973));
            q += dot(q, q.yxz + 33.33);
            return fract((q.x + q.y) * q.z);
        }

        fn vnoise(p: vec3f) -> f32 {
            let i = floor(p);
            let f = fract(p);
            let w = f * f * (3.0 - 2.0 * f);
            return mix(
                mix(mix(hash3(i), hash3(i + vec3f(1, 0, 0)), w.x), mix(hash3(i + vec3f(0, 1, 0)), hash3(i + vec3f(1, 1, 0)), w.x), w.y),
                mix(mix(hash3(i + vec3f(0, 0, 1)), hash3(i + vec3f(1, 0, 1)), w.x), mix(hash3(i + vec3f(0, 1, 1)), hash3(i + vec3f(1, 1, 1)), w.x), w.y),
                w.z);
        }

        fn fbm(p: vec3f) -> f32 { return 0.6 * vnoise(p) + 0.3 * vnoise(p * 2.3 + 11.0) + 0.1 * vnoise(p * 5.1 + 3.0); }

        // Distance to the nearest feature point of a jittered lattice (0 at a pit centre).
        fn cell(p: vec3f) -> f32 {
            let i = floor(p);
            var best = 9.0;
            for (var x = -1; x <= 1; x++) { for (var y = -1; y <= 1; y++) { for (var z = -1; z <= 1; z++) {
                let c = i + vec3f(f32(x), f32(y), f32(z));
                let o = vec3f(hash3(c), hash3(c + 17.0), hash3(c + 31.0));
                best = min(best, length(c + o - p));
            } } }
            return best;
        }

        // ---- surface library ----
        struct Material { color: vec3f, metallic: f32, roughness: f32, bump: f32 }

        fn material(group: i32) -> Material {
            var table = array<vec4f, 11>(
                vec4f(0.58, 0.58, 0.57, 0.42),   // wire rope, galvanised
                vec4f(0.72, 0.73, 0.74, 0.34),   // ferrule, aluminium
                vec4f(0.085, 0.09, 0.10, 0.40),  // housing, dark anodised
                vec4f(0.11, 0.115, 0.125, 0.33), // cover plate
                vec4f(0.05, 0.05, 0.055, 0.30),  // cap screws, black oxide
                vec4f(0.75, 0.75, 0.74, 0.25),   // safety wire, stainless
                vec4f(0.55, 0.56, 0.57, 0.28),   // boss, machined
                vec4f(0.62, 0.62, 0.60, 0.30),   // threaded rod, zinc
                vec4f(0.66, 0.65, 0.60, 0.33),   // jam nut, zinc
                vec4f(0.36, 0.36, 0.37, 0.52),   // forged eye
                vec4f(0.04, 0.04, 0.045, 0.85)); // bench mat
            let m = table[clamp(group, 0, 10)];
            var bump = 0.012;
            if (group == 9) { bump = 0.10; } else if (group == 0) { bump = 0.03; } else if (group == 10) { bump = 0.06; }
            return Material(m.rgb, select(1.0, 0.0, group == 10), m.a, bump);
        }

        // x = relief in mm (negative is into the surface), y = rust, z = polish, w = dark (crack line)
        fn detail(p: vec3f, n: vec3f, group: i32, bump: f32) -> vec4f {
            var freq = 0.9;
            if (group == 9) { freq = 0.22; } else if (group == 10) { freq = 0.5; }
            var h = (fbm(p * freq) - 0.5) * bump;
            var rust = 0.0;
            var polish = 0.0;
            var dark = 0.0;
            let count = i32(g.flags.z);
            for (var i = 0; i < count; i++) {
                let a = g.defects[i * 2];
                let b = g.defects[i * 2 + 1];
                let v = p - a.xyz;
                let d = length(v) / a.w;
                if (d >= 1.0 || group == 10) { continue; }
                let fall = smoothstep(1.0, 0.3, d);
                let kind = i32(b.w);
                let depth = fract(b.w) * 2.0;
                if (kind == 0) {
                    let pit = smoothstep(0.42, 0.06, cell(p * 0.5)) * fall;
                    h -= pit * 0.55 * depth;
                    rust = max(rust, min(1.0, pit * 1.4 + fall * 0.25 * vnoise(p * 0.8)));
                } else if (kind == 1) {
                    let along = dot(v, b.xyz);
                    let across = dot(v, normalize(cross(n, b.xyz)));
                    let wiggle = (vnoise(vec3f(along * 0.7, 3.7, 1.3)) - 0.5) * 2.2;
                    let line = smoothstep(0.5, 0.0, abs(across - wiggle)) * smoothstep(1.0, 0.75, abs(along) / a.w);
                    h -= line * 0.7 * depth;
                    dark = max(dark, line);
                } else {
                    polish = max(polish, fall);
                    h = mix(h, sin(dot(v, normalize(cross(n, b.xyz))) * 5.0) * 0.006, fall);
                }
            }
            return vec4f(h, rust, polish, dark);
        }

        struct Surface { color: vec3f, metallic: f32, roughness: f32, n: vec3f }

        fn surface(p: vec3f, n0: vec3f, group: i32) -> Surface {
            let m = material(group);
            var up = vec3f(0.0, 0.0, 1.0);
            if (abs(n0.z) > 0.9) { up = vec3f(1.0, 0.0, 0.0); }
            let t1 = normalize(cross(up, n0));
            let t2 = cross(n0, t1);
            let e = 0.22;
            let d0 = detail(p, n0, group, m.bump);
            let d1 = detail(p + t1 * e, n0, group, m.bump).x;
            let d2 = detail(p + t2 * e, n0, group, m.bump).x;
            var n = normalize(n0 - t1 * ((d1 - d0.x) / e) - t2 * ((d2 - d0.x) / e));
            var color = m.color;
            var metallic = m.metallic;
            var roughness = m.roughness + (vnoise(p * vec3f(0.6, 0.05, 0.6)) - 0.5) * 0.08;

            // Engraved ID plate on the cover: anodising removed, bare metal showing.
            if (group == 3 && n0.z > 0.9) {
                let uv = vec2f((p.y - g.plate.y) / g.plate.z, (p.x - g.plate.x) / g.plate.w) * 0.5 + 0.5;
                if (uv.x > 0.0 && uv.x < 1.0 && uv.y > 0.0 && uv.y < 1.0) {
                    let texel = 1.0 / vec2f(textureDimensions(markTex));
                    let c = textureSampleLevel(markTex, markSamp, uv, 0.0).r;
                    let cx = textureSampleLevel(markTex, markSamp, uv + vec2f(texel.x, 0.0), 0.0).r;
                    let cy = textureSampleLevel(markTex, markSamp, uv + vec2f(0.0, texel.y), 0.0).r;
                    n = normalize(n + vec3f((cy - c) * 2.5, (cx - c) * 2.5, 0.0));
                    color = mix(color, vec3f(0.62, 0.63, 0.64), c);
                    roughness = mix(roughness, 0.48, c);
                }
            }
            color = mix(color, vec3f(0.23, 0.10, 0.045), d0.y * 0.85);
            metallic = mix(metallic, 0.15, d0.y);
            roughness = mix(roughness, 0.8, d0.y);
            roughness = mix(roughness, 0.14, d0.z * 0.8);
            color = mix(color, vec3f(0.015), d0.w);
            roughness = mix(roughness, 0.9, d0.w);
            return Surface(color, metallic, clamp(roughness, 0.06, 1.0), n);
        }

        // A rectangular softbox seen in direction d, around unit centre c with tangents u, v.
        fn softbox(d: vec3f, c: vec3f, u: vec3f, v: vec3f, hu: f32, hv: f32, blur: f32) -> f32 {
            let t = dot(d, c);
            if (t <= 0.02) { return 0.0; }
            let q = d / t - c;
            return smoothstep(hu + blur, hu - blur, abs(dot(q, u))) * smoothstep(hv + blur, hv - blur, abs(dot(q, v)));
        }

        // The studio the part sits in: a dim room, a key softbox overhead on the viewer's side, a cool strip behind.
        fn studio(d: vec3f, rough: f32) -> vec3f {
            let blur = 0.05 + rough * 0.85;
            let energy = mix(1.0, 0.7, rough);
            var c = mix(vec3f(0.03, 0.031, 0.034), vec3f(0.10, 0.105, 0.115), smoothstep(-0.3, 0.9, d.z));
            let key = normalize(vec3f(0.48, -0.22, 0.85));
            let ku = normalize(cross(vec3f(0.0, 0.0, 1.0), key));
            c += vec3f(1.0, 0.97, 0.93) * 4.6 * energy * softbox(d, key, ku, cross(key, ku), 0.62, 0.34, blur);
            let rim = normalize(vec3f(-0.72, 0.38, 0.58));
            let ru = normalize(cross(vec3f(0.0, 0.0, 1.0), rim));
            c += vec3f(0.74, 0.85, 1.0) * 2.6 * energy * softbox(d, rim, ru, cross(rim, ru), 0.75, 0.1, blur);
            return c * g.mode.y;
        }

        fn ggxD(nh: f32, a: f32) -> f32 { let a2 = a * a; let d = nh * nh * (a2 - 1.0) + 1.0; return a2 / (PI * d * d); }
        fn smithV(nv: f32, nl: f32, a: f32) -> f32 {
            let k = a * 0.5;
            return 0.25 / ((nv * (1.0 - k) + k) * (nl * (1.0 - k) + k));
        }
        fn fresnel(f0: vec3f, vh: f32) -> vec3f { return f0 + (1.0 - f0) * pow(1.0 - vh, 5.0); }

        // Cook-Torrance specular plus Lambert diffuse, times N·L.
        fn brdf(n: vec3f, v: vec3f, l: vec3f, s: Surface) -> vec3f {
            let nl = max(dot(n, l), 0.0);
            if (nl <= 0.0) { return vec3f(0.0); }
            let h = normalize(v + l);
            let nv = max(dot(n, v), 1e-3);
            let a = s.roughness * s.roughness;
            let f0 = mix(vec3f(0.04), s.color, s.metallic);
            let spec = fresnel(f0, max(dot(v, h), 0.0)) * ggxD(max(dot(n, h), 0.0), a) * smithV(nv, nl, a);
            return (spec + s.color * (1.0 - s.metallic) / PI) * nl;
        }

        fn envBrdf(f0: vec3f, rough: f32, nv: f32) -> vec3f {
            let r = rough * vec4f(-1.0, -0.0275, -0.572, 0.022) + vec4f(1.0, 0.0425, 1.04, -0.04);
            let a004 = min(r.x * r.x, exp2(-9.28 * nv)) * r.x + r.y;
            let ab = vec2f(-1.04, 1.04) * a004 + r.zw;
            return f0 * ab.x + ab.y;
        }

        // Lamp radiance arriving at p along l (unit, toward the lamp): cone falloff and inverse square from 900 mm.
        fn lampAt(p: vec3f) -> vec3f {
            let to = g.lampPos.xyz - p;
            let dist = length(to);
            let cone = smoothstep(g.lampColor.w, g.lampDir.w, dot(-to / dist, g.lampDir.xyz));
            return g.lampColor.rgb * (g.lampPos.w * cone * 810000.0 / (dist * dist));
        }
        """;

    /// <summary>The globals block and noise only, for modules that do not shade surfaces.</summary>
    public static string GlobalsOnly { get; } = Common[..Common.IndexOf("// ---- surface library ----", StringComparison.Ordinal)];

    /// <summary>Depth-only passes: the lamp's shadow map and the camera pre-pass.</summary>
    public const string Depth = """
        struct Pass { viewProj: mat4x4f, params: vec4f }   // params: x = stress view (deform), y = exaggeration, z = section cut, w = section on
        @group(0) @binding(0) var<uniform> dp: Pass;

        struct VOut { @invariant @builtin(position) pos: vec4f, @location(0) world: vec3f, @location(1) group: f32 }

        @vertex fn vsDepth(@location(0) p: vec3f, @location(1) group: f32, @location(2) n: vec3f, @location(3) sim: vec4f) -> VOut {
            let w = p + sim.xyz * (dp.params.y * dp.params.x);
            return VOut(dp.viewProj * vec4f(w, 1.0), w, group);
        }

        @fragment fn fsDepth(i: VOut) {
            if (dp.params.w > 0.5 && i.group < 9.5 && i.world.x > dp.params.z) { discard; }
        }

        // ---- wireframe: the mesh's edge list, each fragment sorted into visible or hidden against the pre-pass depth ----
        @group(0) @binding(1) var wireDepth: texture_depth_2d;
        fn viewZ(d: f32) -> f32 { return 20.0 * 8000.0 / (8000.0 - d * 7980.0); }   // OrbitCamera.Near and Far
        @fragment fn fsWire(i: VOut) -> @location(0) vec4f {
            if (dp.params.w > 0.5 && i.world.x > dp.params.z) { discard; }
            let scene = textureLoad(wireDepth, vec2i(i.pos.xy), 0);
            let hidden = viewZ(i.pos.z) > viewZ(scene) * 1.004 + 0.6;
            // Additive target: r counts visible edges, g hidden ones (half weight, so stacked internals still read as depth).
            return vec4f(select(1.0, 0.0, hidden), select(0.0, 0.5, hidden), 0.0, 1.0);
        }
        """;

    /// <summary>The forward pass: PBR under the studio and the lamp, the stress view and the section view.</summary>
    public const string Main = """
        @group(0) @binding(0) var<uniform> g: Globals;
        @group(0) @binding(1) var shadowTex: texture_depth_2d;
        @group(0) @binding(2) var shadowSamp: sampler_comparison;
        @group(0) @binding(3) var aoTex: texture_2d<f32>;
        @group(0) @binding(4) var markTex: texture_2d<f32>;
        @group(0) @binding(5) var markSamp: sampler;

        struct VOut {
            @invariant @builtin(position) pos: vec4f,
            @location(0) world: vec3f, @location(1) normal: vec3f, @location(2) group: f32, @location(3) util: f32,
        }

        @vertex fn vsMain(@location(0) p: vec3f, @location(1) group: f32, @location(2) n: vec3f, @location(3) sim: vec4f) -> VOut {
            let deform = select(0.0, g.mode.z, g.mode.x > 1.5 && g.mode.x < 2.5);
            let w = p + sim.xyz * deform;
            return VOut(g.viewProj * vec4f(w, 1.0), w, n, group, sim.w);
        }

        fn shadow(p: vec3f, n: vec3f) -> f32 {
            if (g.flags.x < 0.5) { return 1.0; }
            let c = g.lightViewProj * vec4f(p + n * 0.9, 1.0);
            let q = c.xyz / c.w;
            let uv = q.xy * vec2f(0.5, -0.5) + 0.5;
            if (uv.x <= 0.0 || uv.x >= 1.0 || uv.y <= 0.0 || uv.y >= 1.0 || q.z >= 1.0) { return 1.0; }
            var lit = 0.0;
            for (var x = -1; x <= 1; x++) { for (var y = -1; y <= 1; y++) {
                lit += textureSampleCompareLevel(shadowTex, shadowSamp, uv + vec2f(f32(x), f32(y)) * g.trace.w * 1.3, q.z - 0.0006);
            } }
            return lit / 9.0;
        }

        fn ramp(u: f32) -> vec3f {
            if (u >= 1.0) { return g.bad.rgb; }
            let c0 = vec3f(0.03, 0.09, 0.30);
            let c1 = vec3f(0.0, 0.36, 0.42);
            let c2 = g.ink.rgb * 0.45;
            let c3 = g.caution.rgb * 0.85;
            let c4 = g.accent.rgb;
            if (u < 0.3) { return mix(c0, c1, u / 0.3); }
            if (u < 0.55) { return mix(c1, c2, (u - 0.3) / 0.25); }
            if (u < 0.8) { return mix(c2, c3, (u - 0.55) / 0.25); }
            return mix(c3, c4, (u - 0.8) / 0.2);
        }

        @fragment fn fsMain(i: VOut, @builtin(front_facing) front: bool) -> @location(0) vec4f {
            // Derivatives must be taken before any branch on per-fragment values (Tint enforces this; naga does not).
            let isoWidth = max(fwidth(i.util * 10.0), 1e-4);
            let group = i32(i.group + 0.5);
            let mode = i32(g.mode.x + 0.5);
            let bench = group == 10;
            if (mode == 3 && !bench && i.world.x > g.mode.w) { discard; }
            let v = normalize(g.camPos.xyz - i.world);
            let ao = textureLoad(aoTex, vec2i(i.pos.xy * 0.5), 0).r;

            // Section view: back faces are the cut. The hatch depends on y and z only, so it reads as one flat plane.
            if (!front && !bench) {
                let m = material(group);
                let hatch = smoothstep(0.35, 0.5, abs(fract((i.world.y + i.world.z + f32(group) * 2.3) * 0.22) - 0.5));
                return vec4f(mix(m.color * 0.5 + 0.05, g.accent.rgb * 0.5, 0.18) * mix(0.55, 1.0, hatch), 1.0);
            }

            var n = normalize(i.normal);
            if (bench) {
                // The mat fades into the page ground so the bench has no horizon.
                var s = surface(i.world, n, 10);
                s.color = clamp(g.bench.rgb * 6.0, vec3f(0.02), vec3f(0.5));
                var c = studio(s.n, 1.0) * s.color * ao;
                if (mode != 2) { c += brdf(s.n, v, normalize(g.lampPos.xyz - i.world), s) * lampAt(i.world) * shadow(i.world, n); }
                let fade = smoothstep(480.0, 1500.0, length(i.world.xy - vec2f(0.0, -55.0)));
                return vec4f(mix(c, g.far.rgb, fade), 1.0);
            }

            if (mode == 2) {
                // Stress view: utilisation ramp with iso-lines every 0.1, lit from the camera so form still reads.
                var c = ramp(i.util);
                let iso = abs(fract(i.util * 10.0 - 0.5) - 0.5) / isoWidth;
                c = mix(c * 0.5, c, smoothstep(0.0, 1.4, iso));
                let nv = max(dot(n, v), 0.0);
                let spec = pow(max(dot(n, normalize(v + vec3f(0.0, 0.0, 1.0))), 0.0), 40.0) * 0.25;
                return vec4f(c * (0.32 + 0.9 * nv) * mix(0.55, 1.0, ao) + spec, 1.0);
            }

            let s = surface(i.world, n, group);
            let l = normalize(g.lampPos.xyz - i.world);
            var color = brdf(s.n, v, l, s) * lampAt(i.world) * shadow(i.world, n);
            let nv = max(dot(s.n, v), 1e-3);
            let f0 = mix(vec3f(0.04), s.color, s.metallic);
            let horizon = clamp(1.0 + dot(reflect(-v, s.n), n), 0.0, 1.0);
            color += studio(reflect(-v, s.n), s.roughness) * envBrdf(f0, s.roughness, nv) * mix(0.35, 1.0, ao) * horizon;
            color += studio(s.n, 1.0) * s.color * (1.0 - s.metallic) * ao;

            // Findings: a ring on the surface around each marked point.
            let count = i32(g.flags.w);
            for (var k = 0; k < count; k++) {
                let d = distance(i.world, g.findings[k].xyz);
                let selected = k == i32(g.accent.w + 0.5);
                let radius = select(7.0, 9.0, selected);
                let ring = smoothstep(1.1, 0.4, abs(d - radius)) + smoothstep(1.2, 0.5, d) * 0.9;
                color = mix(color, g.accent.rgb * select(1.6, 3.2, selected), clamp(ring, 0.0, 1.0));
            }
            return vec4f(color, 1.0);
        }
        """;

    /// <summary>Screen-space passes: ambient occlusion, bloom, tone mapping, the path tracer's resolve and FXAA.</summary>
    public const string Post = """
        @vertex fn vsFull(@builtin(vertex_index) i: u32) -> @builtin(position) vec4f {
            return vec4f(f32((i << 1u) & 2u) * 2.0 - 1.0, f32(i & 2u) * 2.0 - 1.0, 0.0, 1.0);
        }

        // ---- ambient occlusion (half resolution) ----
        @group(0) @binding(0) var<uniform> g: Globals;
        @group(0) @binding(1) var depthTex: texture_depth_2d;

        fn worldAt(coord: vec2i) -> vec4f {
            let d = textureLoad(depthTex, coord, 0);
            let ndc = vec2f((f32(coord.x) + 0.5) * g.size.z * 2.0 - 1.0, 1.0 - (f32(coord.y) + 0.5) * g.size.w * 2.0);
            let w = g.invViewProj * vec4f(ndc, d, 1.0);
            return vec4f(w.xyz / w.w, d);
        }

        fn rnd(p: vec2f) -> f32 { return fract(sin(dot(p, vec2f(12.9898, 78.233))) * 43758.5453); }

        @fragment fn fsSsao(@builtin(position) frag: vec4f) -> @location(0) vec4f {
            let samples = i32(g.flags.y);
            let coord = vec2i(frag.xy) * 2;
            let p = worldAt(coord);
            if (samples == 0 || p.w >= 1.0) { return vec4f(1.0); }
            // Normal from the shorter of the two differences on each axis, so edges do not bleed.
            let px = worldAt(coord + vec2i(2, 0)).xyz - p.xyz;
            let mx = p.xyz - worldAt(coord - vec2i(2, 0)).xyz;
            let py = worldAt(coord + vec2i(0, 2)).xyz - p.xyz;
            let my = p.xyz - worldAt(coord - vec2i(0, 2)).xyz;
            var n = normalize(cross(select(px, mx, dot(mx, mx) < dot(px, px)), select(py, my, dot(my, my) < dot(py, py))));
            let toCam = g.camPos.xyz - p.xyz;
            if (dot(n, toCam) < 0.0) { n = -n; }
            let camDist = length(toCam);
            var up = vec3f(0.0, 0.0, 1.0);
            if (abs(n.z) > 0.9) { up = vec3f(1.0, 0.0, 0.0); }
            let t = normalize(cross(up, n));
            let b = cross(n, t);
            let spin = rnd(frag.xy) * 6.2832;
            let radius = 16.0;
            var occlusion = 0.0;
            for (var k = 0; k < samples; k++) {
                let fk = (f32(k) + 0.5) / f32(samples);
                let phi = f32(k) * 2.399963 + spin;
                let r = sqrt(fk);
                let dir = t * (cos(phi) * r) + b * (sin(phi) * r) + n * sqrt(1.0 - fk * 0.85);
                let q = p.xyz + n * 0.7 + dir * radius * mix(0.25, 1.0, fk * fk);
                let c = g.viewProj * vec4f(q, 1.0);
                let uv = c.xy / c.w * vec2f(0.5, -0.5) + 0.5;
                if (uv.x <= 0.0 || uv.x >= 1.0 || uv.y <= 0.0 || uv.y >= 1.0) { continue; }
                let occluder = worldAt(vec2i(uv * g.size.xy));
                let dOcc = distance(g.camPos.xyz, occluder.xyz);
                let dSample = distance(g.camPos.xyz, q);
                let range = smoothstep(0.0, 1.0, radius / max(abs(camDist - dOcc), 1e-3));
                occlusion += select(0.0, range, dOcc < dSample - 0.6);
            }
            let ao = 1.0 - occlusion / f32(samples);
            return vec4f(vec3f(ao * ao), 1.0);
        }

        // ---- 3×3 blur for the occlusion buffer ----
        @group(0) @binding(0) var blurSrc: texture_2d<f32>;
        @fragment fn fsBlur(@builtin(position) frag: vec4f) -> @location(0) vec4f {
            let limit = vec2i(textureDimensions(blurSrc)) - 1;
            var sum = 0.0;
            for (var x = -1; x <= 1; x++) { for (var y = -1; y <= 1; y++) {
                sum += textureLoad(blurSrc, clamp(vec2i(frag.xy) + vec2i(x, y), vec2i(0), limit), 0).r;
            } }
            return vec4f(vec3f(sum / 9.0), 1.0);
        }

        // ---- bloom chain ----
        @group(0) @binding(0) var chainSrc: texture_2d<f32>;
        @group(0) @binding(1) var chainSamp: sampler;

        fn box4(uv: vec2f) -> vec3f {
            let t = 1.0 / vec2f(textureDimensions(chainSrc));
            return 0.25 * (textureSampleLevel(chainSrc, chainSamp, uv + t * vec2f(-1.0, -1.0), 0.0).rgb + textureSampleLevel(chainSrc, chainSamp, uv + t * vec2f(1.0, -1.0), 0.0).rgb
                + textureSampleLevel(chainSrc, chainSamp, uv + t * vec2f(-1.0, 1.0), 0.0).rgb + textureSampleLevel(chainSrc, chainSamp, uv + t * vec2f(1.0, 1.0), 0.0).rgb);
        }

        // The target is half the source, so the target's pixel centre maps to uv = frag / targetSize.
        @fragment fn fsBright(@builtin(position) frag: vec4f) -> @location(0) vec4f {
            let c = box4(frag.xy * 2.0 / vec2f(textureDimensions(chainSrc)));
            let luma = dot(c, vec3f(0.2126, 0.7152, 0.0722));
            return vec4f(c * smoothstep(1.1, 2.6, luma), 1.0);
        }
        @fragment fn fsDown(@builtin(position) frag: vec4f) -> @location(0) vec4f {
            return vec4f(box4(frag.xy * 2.0 / vec2f(textureDimensions(chainSrc))), 1.0);
        }
        @fragment fn fsUp(@builtin(position) frag: vec4f) -> @location(0) vec4f {
            return vec4f(box4(frag.xy * 0.5 / vec2f(textureDimensions(chainSrc))), 1.0);
        }

        // ---- tone map ----
        @group(0) @binding(0) var<uniform> tg: Globals;
        @group(0) @binding(1) var hdrTex: texture_2d<f32>;
        @group(0) @binding(2) var bloomTex: texture_2d<f32>;
        @group(0) @binding(3) var bloomSamp: sampler;

        fn aces(x: vec3f) -> vec3f { return clamp(x * (2.51 * x + 0.03) / (x * (2.43 * x + 0.59) + 0.14), vec3f(0.0), vec3f(1.0)); }
        fn encode(c: vec3f, frag: vec2f) -> vec4f {
            let srgb = pow(c, vec3f(1.0 / 2.2));
            return vec4f(srgb + (rnd(frag) - 0.5) / 255.0, 1.0);
        }

        @fragment fn fsTone(@builtin(position) frag: vec4f) -> @location(0) vec4f {
            var c = textureLoad(hdrTex, vec2i(frag.xy), 0).rgb;
            c += textureSampleLevel(bloomTex, bloomSamp, frag.xy * tg.size.zw, 0.0).rgb * tg.bad.w;
            return encode(aces(c * tg.caution.w), frag.xy);
        }

        // ---- path tracer resolve ----
        @group(0) @binding(0) var<uniform> rg: Globals;
        @group(0) @binding(1) var<storage, read> accumulated: array<vec4f>;
        @fragment fn fsResolve(@builtin(position) frag: vec4f) -> @location(0) vec4f {
            let scale = rg.trace.yz * rg.size.zw;
            let at = min(vec2u(frag.xy * scale), vec2u(rg.trace.yz) - 1u);
            let a = accumulated[at.y * u32(rg.trace.y) + at.x];
            return encode(aces(a.rgb / max(a.a, 1.0) * rg.caution.w), frag.xy);
        }

        // ---- FXAA (edge-direction blend) and the upscale to the element's target ----
        struct Fx { v: vec4f }   // 1/target width, 1/target height, fxaa on
        @group(0) @binding(0) var ldrTex: texture_2d<f32>;
        @group(0) @binding(1) var ldrSamp: sampler;
        @group(0) @binding(2) var<uniform> fx: Fx;
        fn luma(c: vec3f) -> f32 { return dot(c, vec3f(0.299, 0.587, 0.114)); }
        fn ldr(uv: vec2f) -> vec3f { return textureSampleLevel(ldrTex, ldrSamp, uv, 0.0).rgb; }
        @fragment fn fsFxaa(@builtin(position) frag: vec4f) -> @location(0) vec4f {
            let uv = frag.xy * fx.v.xy;
            let t = 1.0 / vec2f(textureDimensions(ldrTex));
            let m = ldr(uv);
            if (fx.v.z < 0.5) { return vec4f(m, 1.0); }
            let nw = luma(ldr(uv + t * vec2f(-1.0, -1.0)));
            let ne = luma(ldr(uv + t * vec2f(1.0, -1.0)));
            let sw = luma(ldr(uv + t * vec2f(-1.0, 1.0)));
            let se = luma(ldr(uv + t * vec2f(1.0, 1.0)));
            let lm = luma(m);
            let lo = min(lm, min(min(nw, ne), min(sw, se)));
            let hi = max(lm, max(max(nw, ne), max(sw, se)));
            if (hi - lo < max(0.0312, hi * 0.125)) { return vec4f(m, 1.0); }
            var dir = vec2f(-((nw + ne) - (sw + se)), (nw + sw) - (ne + se));
            let reduce = max((nw + ne + sw + se) * 0.03125, 0.0078125);
            dir = clamp(dir / (min(abs(dir.x), abs(dir.y)) + reduce), vec2f(-8.0), vec2f(8.0)) * t;
            let a = 0.5 * (ldr(uv + dir * (1.0 / 3.0 - 0.5)) + ldr(uv + dir * (2.0 / 3.0 - 0.5)));
            let b = a * 0.5 + 0.25 * (ldr(uv - dir * 0.5) + ldr(uv + dir * 0.5));
            let lb = luma(b);
            if (lb < lo || lb > hi) { return vec4f(a, 1.0); }
            return vec4f(b, 1.0);
        }

        // ---- compose: the scan between two views, the wireframe view and the X-ray lens ----
        struct Scope {
            lens: vec4f,     // centre x, y and radius in target pixels, w = 0 off, 1 wireframe inside, 2 surface inside
            scan: vec4f,     // x = cut line y in target pixels (negative: no scan), y = +1 new view above the line / -1 below, z = new view is wire, w = old view is wire
            misc: vec4f,     // x = target pixels per layout pixel, yz = 1 / target size
            ground: vec4f, ink: vec4f, accent: vec4f,   // display-encoded theme colours
        }
        @group(0) @binding(0) var postTex: texture_2d<f32>;
        @group(0) @binding(1) var prevTex: texture_2d<f32>;
        @group(0) @binding(2) var wireTex: texture_2d<f32>;
        @group(0) @binding(3) var scopeSamp: sampler;
        @group(0) @binding(4) var<uniform> sc: Scope;

        fn gridLine(p: vec2f, pitch: f32) -> f32 {
            let q = abs(fract(p / pitch + 0.5) - 0.5) * pitch;
            return 1.0 - clamp(min(q.x, q.y) - 0.5 * sc.misc.x + 0.5, 0.0, 1.0);
        }

        // Edge coverage (visible, hidden), widened to about one layout pixel.
        fn edges(uv: vec2f) -> vec2f {
            let o = 0.5 * sc.misc.x * sc.misc.yz;
            var w = textureSampleLevel(wireTex, scopeSamp, uv, 0.0).rg;
            w = max(w, textureSampleLevel(wireTex, scopeSamp, uv + vec2f(o.x, 0.0), 0.0).rg);
            w = max(w, textureSampleLevel(wireTex, scopeSamp, uv - vec2f(o.x, 0.0), 0.0).rg);
            w = max(w, textureSampleLevel(wireTex, scopeSamp, uv + vec2f(0.0, o.y), 0.0).rg);
            w = max(w, textureSampleLevel(wireTex, scopeSamp, uv - vec2f(0.0, o.y), 0.0).rg);
            return w;
        }

        fn wireLook(uv: vec2f, p: vec2f, pitch: f32, gridAlpha: f32, fill: f32, under: vec3f) -> vec3f {
            var c = mix(under, sc.ground.rgb, fill);
            c = mix(c, sc.ink.rgb, gridLine(p, pitch) * gridAlpha);
            let w = edges(uv);
            return mix(c, sc.ink.rgb, max(min(w.x, 1.0) * 0.88, min(w.y * 0.62, 0.5)));
        }

        @fragment fn fsCompose(@builtin(position) frag: vec4f) -> @location(0) vec4f {
            let uv = frag.xy * sc.misc.yz;
            let s = sc.misc.x;
            let shaded = textureSampleLevel(postTex, scopeSamp, uv, 0.0).rgb;
            var fresh = shaded;
            if (sc.scan.z > 0.5) { fresh = wireLook(uv, frag.xy, 40.0 * s, 0.05, 1.0, shaded); }
            var c = fresh;

            if (sc.scan.x >= 0.0) {
                let before = textureSampleLevel(prevTex, scopeSamp, uv, 0.0).rgb;
                var old = before;
                if (sc.scan.w > 0.5) { old = wireLook(uv, frag.xy, 40.0 * s, 0.05, 1.0, before); }
                let side = (sc.scan.x - frag.y) * sc.scan.y;   // positive on the side already scanned
                c = select(old, fresh, side > 0.0);
                if (side > 0.0 && side < 60.0 * s) { c = mix(c, sc.accent.rgb, (1.0 - side / (60.0 * s)) * 0.28); }
                if (abs(frag.y - sc.scan.x) < s) { c = sc.accent.rgb; }
            }

            if (sc.lens.w > 0.5) {
                let rel = frag.xy - sc.lens.xy;
                let d = length(rel);
                let r = sc.lens.z;
                if (d < r) {
                    if (sc.lens.w > 1.5) { c = shaded; }
                    else { c = wireLook(uv, rel, 20.0 * s, 0.06, 0.94, c); }
                    // Centre mark, 7 px each way.
                    let mark = min(max(abs(rel.x) - 7.0 * s, abs(rel.y) - 0.5 * s), max(abs(rel.y) - 7.0 * s, abs(rel.x) - 0.5 * s));
                    c = mix(c, sc.accent.rgb, 1.0 - clamp(mark + 0.5, 0.0, 1.0));
                }
                // Ring, then 24 ticks outside it (every sixth one longer).
                c = mix(c, sc.accent.rgb, 1.0 - clamp(abs(d - r) - 0.75 * s + 0.5, 0.0, 1.0));
                let turn = 6.2831853 / 24.0;
                let k = round(atan2(rel.y, rel.x) / turn);
                let off = abs(d * sin(atan2(rel.y, rel.x) - k * turn));
                let major = abs(k - 6.0 * round(k / 6.0)) < 0.5;
                let len = select(5.0, 10.0, major) * s;
                if (d > r && d < r + len) { c = mix(c, sc.accent.rgb, 1.0 - clamp(off - 0.5 * s + 0.5, 0.0, 1.0)); }
            }
            return vec4f(c, 1.0);
        }
        """;
}
