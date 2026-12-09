using System.Numerics;
using Proof.Controls;
using Proof.Domain;
using Silk.NET.WebGPU;
using Buffer = Silk.NET.WebGPU.Buffer;

using ProofLab.Rendering;

namespace Proof.Rendering;

/// <summary>
/// Draws the part stage's model on the GPU: the ground and grid, the SL24 as a shaded solid, and the wireframe's own
/// 3,158 edges over it, each edge fragment sorted into visible or hidden against the solid's depth. Everything is
/// projected with the prototype's camera, so the result sits on the photo exactly where the SkiaSharp wireframe did.
/// It draws only above the scan cut, or inside the X-ray lens; the rest of the target stays transparent and the photo
/// shows through. Labels, anchors, the scan line and the lens ring stay with <see cref="PartRenderer"/>.
/// </summary>
internal sealed unsafe class StageRenderer : IDisposable
{
    private const TextureFormat DepthFormat = TextureFormat.Depth32float;

    private const string Wgsl = """
        struct U {
            r0: vec4f, r1: vec4f, r2: vec4f,   // camera rotation rows; r0.w = stress stretch
            cam: vec4f,                        // focal length, scale, centre x, centre y (frame units)
            view: vec4f,                       // frame width, frame height, target pixels per frame unit, 0
            clip: vec4f,                       // scan cut y, lens x, lens y, lens radius (0: no lens)
            mode: vec4f,                       // 0 wire / 1 stress, load factor, pulse, 0
            line: vec4f, ground: vec4f, bad: vec4f, rampLow: vec4f, rampMid: vec4f, rampHigh: vec4f,
        }
        @group(0) @binding(0) var<uniform> u: U;

        const NEAR = 60.0;
        const FAR = 1600.0;

        struct VOut { @builtin(position) pos: vec4f, @location(0) stress: f32, @location(1) normal: vec3f }

        // The prototype's pr(): yaw, pitch, roll, then a perspective divide into the 779 x 1092 photo frame.
        @vertex fn vs(@location(0) position: vec3f, @location(1) stress: f32, @location(2) normal: vec3f) -> VOut {
            var p = position;
            let ay = abs(p.y);
            if (ay > 55.0) { p.y += sign(p.y) * (ay - 55.0) * u.r0.w; }
            let x3 = dot(u.r0.xyz, p); let y3 = dot(u.r1.xyz, p); let z2 = dot(u.r2.xyz, p);
            let d = max(80.0, u.cam.x - z2);
            let k = u.cam.x * u.cam.y;
            let sx = u.cam.z + x3 * k / d; let sy = u.cam.w + y3 * k / d;
            var o: VOut;
            o.pos = vec4f((sx / u.view.x * 2.0 - 1.0) * d, (1.0 - sy / u.view.y * 2.0) * d, FAR / (FAR - NEAR) * (d - NEAR), d);
            o.stress = stress;
            o.normal = vec3f(dot(u.r0.xyz, normal), dot(u.r1.xyz, normal), dot(u.r2.xyz, normal));
            return o;
        }

        @vertex fn vsFull(@builtin(vertex_index) i: u32) -> @builtin(position) vec4f {
            return vec4f(f32(i32(i) / 2) * 4.0 - 1.0, f32(i32(i) % 2) * 4.0 - 1.0, 0.999, 1.0);
        }

        // Frame position of a fragment, and whether the model is shown there (inside the lens, or above the scan cut).
        fn frame(frag: vec4f) -> vec2f { return frag.xy / u.view.z; }
        fn shown(p: vec2f) -> bool {
            if (u.clip.w > 0.0) { return distance(p, u.clip.yz) < u.clip.w; }
            return p.y < u.clip.x;
        }

        fn ramp(s: f32) -> vec3f {
            let v = s * u.mode.y;
            if (v >= 1.0) { return u.bad.rgb; }
            let half = mix(u.line.rgb, u.rampHigh.rgb, 0.5);
            if (v < 0.3) { return mix(u.rampLow.rgb, u.rampMid.rgb, v / 0.3); }
            if (v < 0.55) { return mix(u.rampMid.rgb, u.line.rgb, (v - 0.3) / 0.25); }
            if (v < 0.78) { return mix(u.line.rgb, half, (v - 0.55) / 0.23); }
            return mix(half, u.rampHigh.rgb, (v - 0.78) / 0.22);
        }

        @fragment fn fsGround(@builtin(position) frag: vec4f) -> @location(0) vec4f {
            let p = frame(frag);
            if (!shown(p)) { discard; }
            let lens = u.clip.w > 0.0;
            let pitch = select(40.0, 20.0, lens);
            let q = abs(fract(p / pitch + 0.5) - 0.5) * pitch;
            let grid = 1.0 - clamp(min(q.x, q.y) * u.view.z - 0.5, 0.0, 1.0);
            let a = select(1.0, 0.94, lens);
            return vec4f(mix(u.ground.rgb, u.line.rgb, grid * select(0.047, 0.06, lens)) * a, a);
        }

        @fragment fn fsSolid(i: VOut) -> @location(0) vec4f {
            if (!shown(frame(i.pos))) { discard; }
            let n = normalize(i.normal);
            // View space: x right, y down, z toward the viewer. One key light from the upper left, one rim.
            let lit = max(dot(n, normalize(vec3f(-0.45, -0.6, 0.66))), 0.0);
            let rim = pow(1.0 - abs(n.z), 2.5);
            if (u.mode.x < 0.5) {
                return vec4f(mix(u.ground.rgb, u.line.rgb, 0.04 + 0.13 * lit + 0.14 * rim), 1.0);
            }
            var c = mix(u.ground.rgb, ramp(i.stress), 0.3 + 0.52 * lit + 0.18 * rim);
            if (i.stress * u.mode.y >= 1.0) { c = mix(c, u.bad.rgb, 0.3 + 0.45 * u.mode.z); }
            return vec4f(c, 1.0);
        }

        @group(0) @binding(1) var depthTex: texture_depth_2d;
        fn distanceOf(z: f32) -> f32 { return NEAR * FAR / (FAR - z * (FAR - NEAR)); }

        @fragment fn fsLine(i: VOut) -> @location(0) vec4f {
            if (!shown(frame(i.pos))) { discard; }
            let hidden = distanceOf(i.pos.z) > distanceOf(textureLoad(depthTex, vec2i(i.pos.xy), 0)) * 1.004 + 1.0;
            let stress = u.mode.x > 0.5;
            var c = u.line.rgb;
            if (stress) { c = mix(ramp(i.stress), u.line.rgb, 0.35); }
            var a = select(select(0.9, 1.0, stress), 0.2, hidden);
            if (stress && i.stress * u.mode.y >= 1.0) { a *= u.mode.z; }
            return vec4f(c * a, a);
        }
        """;

    private readonly Gpu _gpu;
    private readonly AnchorSolid _solid = AnchorSolid.Shared;
    private readonly AnchorGeometry _wire = AnchorGeometry.Shared;
    private readonly float[] _solidData, _lineData;
    private RenderPipeline* _groundPipe, _solidPipe, _linePipe;
    private TextureFormat _format;
    private Buffer* _uniform, _solidVertices, _solidIndices, _lineVertices;
    private Texture* _depth;
    private TextureView* _depthView;
    private BindGroup* _groundBind, _mainBind, _lineBind;
    private (int W, int H) _size;
    private ImmutableArray<PointStatus> _status;
    private float[]? _field;

    public StageRenderer(Gpu gpu)
    {
        _gpu = gpu;
        _solidData = [.. _solid.Vertices];
        _lineData = new float[_wire.Count * 2 * AnchorSolid.Stride];
        var e = _wire.Edges;
        for (var i = 0; i < _wire.Count; i++)
            for (var end = 0; end < 2; end++)
            {
                var o = (i * 2 + end) * AnchorSolid.Stride;
                (_lineData[o], _lineData[o + 1], _lineData[o + 2]) = (e[i * 7 + end * 3], e[i * 7 + end * 3 + 1], e[i * 7 + end * 3 + 2]);
                _lineData[o + 6] = 1;
            }
        _uniform = gpu.Buffer(13 * 16, BufferUsage.Uniform | BufferUsage.CopyDst);
        _solidVertices = gpu.Buffer((ulong)_solidData.Length * 4, BufferUsage.Vertex | BufferUsage.CopyDst);
        _solidIndices = gpu.Buffer<uint>(_solid.Indices, BufferUsage.Index);
        _lineVertices = gpu.Buffer((ulong)_lineData.Length * 4, BufferUsage.Vertex | BufferUsage.CopyDst);
        gpu.Write<float>(_solidVertices, _solidData);
        gpu.Write<float>(_lineVertices, _lineData);
    }

    public int Triangles => _solid.TriangleCount;

    private void EnsureSized(int width, int height, TextureFormat format)
    {
        var api = _gpu.Api;
        if (_groundPipe == null || _format != format)
        {
            Release(ref _groundPipe); Release(ref _solidPipe); Release(ref _linePipe);
            var module = _gpu.Shader(Wgsl);
            VertexLayout[] layout = [new(AnchorSolid.Stride * 4, [(VertexFormat.Float32x3, 0, 0), (VertexFormat.Float32, 12, 1), (VertexFormat.Float32x3, 16, 2)])];
            _groundPipe = _gpu.RenderPipeline(module, new PipelineSpec("vsFull", "fsGround", [], [format], DepthFormat, DepthWrite: false, DepthCompare: CompareFunction.Always, Cull: CullMode.None, Over: true));
            _solidPipe = _gpu.RenderPipeline(module, new PipelineSpec("vs", "fsSolid", layout, [format], DepthFormat, Cull: CullMode.None));
            _linePipe = _gpu.RenderPipeline(module, new PipelineSpec("vs", "fsLine", layout, [format], Cull: CullMode.None, Lines: true, Over: true));
            api.ShaderModuleRelease(module);
            _format = format;
            _size = default;
        }
        if (_size == (width, height)) return;
        if (_mainBind != null) { api.BindGroupRelease(_groundBind); api.BindGroupRelease(_mainBind); api.BindGroupRelease(_lineBind); }
        if (_depth != null) { api.TextureViewRelease(_depthView); api.TextureDestroy(_depth); api.TextureRelease(_depth); }
        _depth = _gpu.Texture((uint)width, (uint)height, DepthFormat, TextureUsage.RenderAttachment | TextureUsage.TextureBinding);
        _depthView = _gpu.View(_depth);
        // Bind group layouts are derived per pipeline, so each pipeline gets its own group over the same uniform.
        _groundBind = _gpu.Bind(_groundPipe, 0, Gpu.Entry(0, _uniform, 13 * 16));
        _mainBind = _gpu.Bind(_solidPipe, 0, Gpu.Entry(0, _uniform, 13 * 16));
        _lineBind = _gpu.Bind(_linePipe, 0, Gpu.Entry(0, _uniform, 13 * 16), Gpu.Entry(1, _depthView));
        _size = (width, height);
    }

    private void Release(ref RenderPipeline* pipeline)
    {
        if (pipeline != null) _gpu.Api.RenderPipelineRelease(pipeline);
        pipeline = null;
    }

    /// <summary>Draws one frame into the element's target. Returns false when nothing of the model is visible.</summary>
    public bool Render(PartFrame f, TextureView* target, TextureFormat format, int width, int height)
    {
        if (width < 2 || height < 2) return false;
        EnsureSized(width, height, format);
        var gpu = _gpu; var api = gpu.Api;

        // In the photo view only the lens shows the model, in its lite form: home pose, wireframe.
        var lens = !f.Scanning && f.Mode == ViewMode.Photo && f.Lens is not null;
        var visible = lens || f.Cut > 0.5f;
        var encoder = gpu.Encoder();
        if (!visible)
        {
            gpu.End(gpu.Begin(encoder, target, new Color(0, 0, 0, 0)));
            gpu.Submit(encoder);
            return false;
        }

        var stress = !lens && f.DrawMode == ViewMode.Stress;
        UploadStress(f);
        WriteUniform(f, lens, stress, width);

        var pass = gpu.Begin(encoder, target, new Color(0, 0, 0, 0), _depthView);
        api.RenderPassEncoderSetPipeline(pass, _groundPipe);
        api.RenderPassEncoderSetBindGroup(pass, 0, _groundBind, 0, null);
        api.RenderPassEncoderDraw(pass, 3, 1, 0, 0);
        api.RenderPassEncoderSetPipeline(pass, _solidPipe);
        api.RenderPassEncoderSetBindGroup(pass, 0, _mainBind, 0, null);
        api.RenderPassEncoderSetVertexBuffer(pass, 0, _solidVertices, 0, (ulong)_solidData.Length * 4);
        api.RenderPassEncoderSetIndexBuffer(pass, _solidIndices, IndexFormat.Uint32, 0, (ulong)_solid.Indices.Length * 4);
        api.RenderPassEncoderDrawIndexed(pass, (uint)_solid.Indices.Length, 1, 0, 0, 0);
        gpu.End(pass);

        pass = gpu.Begin(encoder, target, null);
        api.RenderPassEncoderSetPipeline(pass, _linePipe);
        api.RenderPassEncoderSetBindGroup(pass, 0, _lineBind, 0, null);
        api.RenderPassEncoderSetVertexBuffer(pass, 0, _lineVertices, 0, (ulong)_lineData.Length * 4);
        api.RenderPassEncoderDraw(pass, (uint)_wire.Count * 2, 1, 0, 0);
        gpu.End(pass);

        gpu.Submit(encoder);
        return true;
    }

    /// <summary>Re-samples the stress field when the point statuses change: per vertex on the solid, per edge on the lines.</summary>
    private void UploadStress(PartFrame f)
    {
        if (!f.Status.IsDefaultOrEmpty && (_status.IsDefault || !_status.SequenceEqual(f.Status)))
        {
            _status = f.Status;
            StressModel.Sample(f.Status, _solid, _solidData);
            _gpu.Write<float>(_solidVertices, _solidData);
        }
        if (ReferenceEquals(_field, f.Field.Field)) return;
        _field = f.Field.Field;
        for (var i = 0; i < _wire.Count; i++)
            _lineData[i * 2 * AnchorSolid.Stride + 3] = _lineData[(i * 2 + 1) * AnchorSolid.Stride + 3] = _field[i];
        _gpu.Write<float>(_lineVertices, _lineData);
    }

    private void WriteUniform(PartFrame f, bool lens, bool stress, int width)
    {
        var pose = lens ? Pose.Home : f.Pose;
        float cy = MathF.Cos((float)pose.Yaw), sy = MathF.Sin((float)pose.Yaw), cp = MathF.Cos((float)pose.Pitch), sp = MathF.Sin((float)pose.Pitch),
            cr = MathF.Cos((float)pose.Roll), sr = MathF.Sin((float)pose.Roll);
        Span<float> u = stackalloc float[13 * 4];
        // Camera.Project written out as three rows (see Proof.Domain/Camera.cs).
        (u[0], u[1], u[2], u[3]) = (cy * cr - sy * sp * sr, -cp * sr, sy * cr + cy * sp * sr, stress ? (float)(f.Load / 140 * 0.1) : 0);
        (u[4], u[5], u[6]) = (cy * sr + sy * sp * cr, cp * cr, sy * sr - cy * sp * cr);
        (u[8], u[9], u[10]) = (-sy * cp, sp, cy * cp);
        (u[12], u[13], u[14], u[15]) = (Camera.F, Camera.Scale, Camera.Cx, Camera.Cy);
        (u[16], u[17], u[18]) = (PartRenderer.W, PartRenderer.H, width / PartRenderer.W);
        (u[20], u[21], u[22], u[23]) = (f.Cut, f.Lens?.X ?? 0, f.Lens?.Y ?? 0, lens ? f.LensR : 0);
        (u[24], u[25], u[26]) = (stress ? 1 : 0, (float)(f.Load * 1.5 / Catalog.YieldMPa), (float)f.Pulse);
        Put(u, 28, f.Ink.Line); Put(u, 32, f.Ink.Ground); Put(u, 36, f.Ink.Bad);
        Put(u, 40, f.Ink.RampLow); Put(u, 44, f.Ink.RampMid); Put(u, 48, f.Ink.RampHigh);
        _gpu.Write<float>(_uniform, u);

        static void Put(Span<float> u, int at, SkiaSharp.SKColor c) => (u[at], u[at + 1], u[at + 2], u[at + 3]) = (c.Red / 255f, c.Green / 255f, c.Blue / 255f, 1);
    }

    public void Dispose()
    {
        var api = _gpu.Api;
        Release(ref _groundPipe); Release(ref _solidPipe); Release(ref _linePipe);
        if (_mainBind != null) { api.BindGroupRelease(_groundBind); api.BindGroupRelease(_mainBind); api.BindGroupRelease(_lineBind); }
        if (_depth != null) { api.TextureViewRelease(_depthView); api.TextureDestroy(_depth); api.TextureRelease(_depth); }
        foreach (var b in new[] { (nint)_uniform, (nint)_solidVertices, (nint)_solidIndices, (nint)_lineVertices })
            if (b != 0) { api.BufferDestroy((Buffer*)b); api.BufferRelease((Buffer*)b); }
    }
}
