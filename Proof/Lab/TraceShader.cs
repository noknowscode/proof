namespace ProofLab.Rendering;

internal static class TraceShader
{
    /// <summary>
    /// The compute path tracer: one sample per pixel per dispatch into a running sum. Stack-based BVH traversal with
    /// bounded loops, next-event estimation toward the lamp (a 40 mm sphere, so its shadows are soft), GGX and
    /// cosine sampling, Russian roulette after the second bounce.
    /// </summary>
    public const string Source = """
        @group(0) @binding(0) var<uniform> g: Globals;
        @group(0) @binding(1) var<storage, read> nodes: array<Node>;
        @group(0) @binding(2) var<storage, read> tris: array<Tri>;
        @group(0) @binding(3) var<storage, read_write> accum: array<vec4f>;
        @group(0) @binding(4) var markTex: texture_2d<f32>;
        @group(0) @binding(5) var markSamp: sampler;

        struct Node { lo: vec3f, leftFirst: u32, hi: vec3f, count: u32 }
        struct Tri { p0: vec4f, p1: vec4f, p2: vec4f, n0: vec4f, n1: vec4f, n2: vec4f }
        struct Hit { t: f32, n: vec3f, group: i32 }

        var<private> seed: u32;
        fn rand() -> f32 {
            seed = seed * 747796405u + 2891336453u;
            let w = ((seed >> ((seed >> 28u) + 4u)) ^ seed) * 277803737u;
            return f32((w >> 22u) ^ w) / 4294967296.0;
        }

        fn boxEntry(o: vec3f, inv: vec3f, lo: vec3f, hi: vec3f, limit: f32) -> f32 {
            let t0 = (lo - o) * inv;
            let t1 = (hi - o) * inv;
            let a = min(t0, t1);
            let b = max(t0, t1);
            let enter = max(max(a.x, a.y), max(a.z, 0.0));
            let exit = min(min(b.x, b.y), min(b.z, limit));
            return select(1e30, enter, enter <= exit);
        }

        fn trace(o: vec3f, d: vec3f, limit: f32, any: bool) -> Hit {
            var hit = Hit(limit, vec3f(0.0), -1);
            let safe = d + select(vec3f(0.0), vec3f(1e-8), abs(d) < vec3f(1e-8));
            let inv = 1.0 / safe;
            var stack: array<u32, 32>;
            var sp = 0;
            var node = 0u;
            for (var iter = 0; iter < 2048; iter++) {
                let nd = nodes[node];
                if (nd.count > 0u) {
                    for (var i = nd.leftFirst; i < nd.leftFirst + nd.count; i++) {
                        let tri = tris[i];
                        let e1 = tri.p1.xyz - tri.p0.xyz;
                        let e2 = tri.p2.xyz - tri.p0.xyz;
                        let p = cross(d, e2);
                        let det = dot(e1, p);
                        if (abs(det) < 1e-9) { continue; }
                        let s = o - tri.p0.xyz;
                        let u = dot(s, p) / det;
                        let q = cross(s, e1);
                        let v = dot(d, q) / det;
                        if (u < 0.0 || v < 0.0 || u + v > 1.0) { continue; }
                        let t = dot(e2, q) / det;
                        if (t > 1e-3 && t < hit.t) {
                            hit = Hit(t, normalize(tri.n0.xyz * (1.0 - u - v) + tri.n1.xyz * u + tri.n2.xyz * v), i32(tri.p0.w + 0.5));
                            if (any) { return hit; }
                        }
                    }
                    if (sp == 0) { break; }
                    sp--;
                    node = stack[sp];
                } else {
                    var near = nd.leftFirst;
                    var far = nd.leftFirst + 1u;
                    var tn = boxEntry(o, inv, nodes[near].lo, nodes[near].hi, hit.t);
                    var tf = boxEntry(o, inv, nodes[far].lo, nodes[far].hi, hit.t);
                    if (tf < tn) { let k = near; near = far; far = k; let tk = tn; tn = tf; tf = tk; }
                    if (tn >= 1e30) {
                        if (sp == 0) { break; }
                        sp--;
                        node = stack[sp];
                    } else {
                        node = near;
                        if (tf < 1e30 && sp < 31) { stack[sp] = far; sp++; }
                    }
                }
            }
            if (d.z < -1e-5) {
                let t = (g.bench.w - o.z) / d.z;
                if (t > 1e-2 && t < hit.t) { hit = Hit(t, vec3f(0.0, 0.0, 1.0), 10); }
            }
            return hit;
        }

        fn frameAround(n: vec3f, local: vec3f) -> vec3f {
            var up = vec3f(0.0, 0.0, 1.0);
            if (abs(n.z) > 0.9) { up = vec3f(1.0, 0.0, 0.0); }
            let t = normalize(cross(up, n));
            return t * local.x + cross(n, t) * local.y + n * local.z;
        }

        @compute @workgroup_size(8, 8) fn csTrace(@builtin(global_invocation_id) id: vec3u) {
            let w = u32(g.trace.y);
            let h = u32(g.trace.z);
            if (id.x >= w || id.y >= h) { return; }
            let frame = u32(g.ink.w);
            seed = (id.x * 1973u + id.y * 9277u + frame * 26699u) | 1u;
            rand();
            let ndc = vec2f((f32(id.x) + rand()) / f32(w) * 2.0 - 1.0, 1.0 - (f32(id.y) + rand()) / f32(h) * 2.0);
            let a = g.invViewProj * vec4f(ndc, 0.0, 1.0);
            let b = g.invViewProj * vec4f(ndc, 1.0, 1.0);
            var o = a.xyz / a.w;
            var d = normalize(b.xyz / b.w - o);
            var radiance = vec3f(0.0);
            var throughput = vec3f(1.0);
            let bounces = i32(g.trace.x);
            for (var bounce = 0; bounce <= bounces; bounce++) {
                let hit = trace(o, d, 1e30, false);
                if (hit.group < 0) {
                    radiance += throughput * select(studio(d, 0.0), g.far.rgb, bounce == 0);
                    break;
                }
                let p = o + d * hit.t;
                var n = hit.n;
                if (dot(n, d) > 0.0) { n = -n; }
                var s = surface(p, n, hit.group);
                if (hit.group == 10) {
                    // Same bench as the raster pass: the mat fades into the page ground.
                    let fade = smoothstep(480.0, 1500.0, length(p.xy - vec2f(0.0, -55.0)));
                    radiance += throughput * fade * g.far.rgb;
                    throughput *= 1.0 - fade;
                    s.color = clamp(g.bench.rgb * 6.0, vec3f(0.02), vec3f(0.5));
                }
                if (dot(s.n, -d) <= 0.0) { s.n = n; }
                let v = -d;

                // Direct light from the lamp, with a shadow ray to a random point on it.
                let u1 = rand() * 2.0 - 1.0;
                let phi = rand() * 6.2832;
                let onLamp = g.lampPos.xyz + vec3f(sqrt(1.0 - u1 * u1) * cos(phi), sqrt(1.0 - u1 * u1) * sin(phi), u1) * 40.0;
                let toLamp = onLamp - p;
                let dl = length(toLamp);
                let l = toLamp / dl;
                if (dot(s.n, l) > 0.0 && dot(n, l) > 0.0 && g.lampPos.w > 0.0) {
                    if (trace(p + n * 0.08, l, dl - 1.0, true).group < 0) {
                        radiance += throughput * brdf(s.n, v, l, s) * lampAt(p);
                    }
                }

                let f0 = mix(vec3f(0.04), s.color, s.metallic);
                let pSpec = mix(0.3, 0.95, s.metallic);
                if (rand() < pSpec) {
                    let al = s.roughness * s.roughness;
                    let x = rand();
                    let cosT = sqrt((1.0 - x) / (1.0 + (al * al - 1.0) * x));
                    let sinT = sqrt(max(0.0, 1.0 - cosT * cosT));
                    let ang = rand() * 6.2832;
                    let hv = frameAround(s.n, vec3f(sinT * cos(ang), sinT * sin(ang), cosT));
                    let next = reflect(d, hv);
                    let nl = dot(s.n, next);
                    if (nl <= 0.0 || dot(n, next) <= 0.0) { break; }
                    let nv = max(dot(s.n, v), 1e-3);
                    let vh = max(dot(v, hv), 1e-4);
                    let geom = smithV(nv, nl, al) * 4.0 * nv * nl;
                    throughput *= fresnel(f0, vh) * (geom * vh / (nv * max(dot(s.n, hv), 1e-4)) / pSpec);
                    d = next;
                } else {
                    let r = sqrt(rand());
                    let ang = rand() * 6.2832;
                    d = frameAround(s.n, vec3f(r * cos(ang), r * sin(ang), sqrt(max(0.0, 1.0 - r * r))));
                    if (dot(n, d) <= 0.0) { break; }
                    throughput *= s.color * ((1.0 - s.metallic) / (1.0 - pSpec));
                }
                o = p + n * 0.08;
                if (bounce >= 2) {
                    let keep = clamp(max(throughput.r, max(throughput.g, throughput.b)), 0.05, 0.95);
                    if (rand() > keep) { break; }
                    throughput /= keep;
                }
            }
            radiance = min(radiance, vec3f(10.0));
            let index = id.y * w + id.x;
            if (frame == 0u) { accum[index] = vec4f(radiance, 1.0); } else { accum[index] += vec4f(radiance, 1.0); }
        }
        """;
}
