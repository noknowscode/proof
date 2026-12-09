using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using ProofLab.Core.Bench;
using ProofLab.Core.Geometry;
using ProofLab.Core.Mechanics;
using ProofLab.Core.Rendering;
using Silk.NET.WebGPU;
using Buffer = Silk.NET.WebGPU.Buffer;

namespace ProofLab.Rendering;

/// <summary>Theme role colours in linear RGB, read from the viewport's brush properties on the UI thread.</summary>
public readonly record struct SceneInk(Vector3 Ground, Vector3 Accent, Vector3 Bad, Vector3 Caution, Vector3 Text);

/// <summary>One finished path-traced image: linear radiance sums (rgb) and sample counts (a), row-major.</summary>
public sealed record TraceImage(int Width, int Height, float[] Pixels, int Samples);

/// <summary>
/// The viewport's own view state for one frame: the X-ray lens and the scan between two view modes.
/// Lens position is a fraction of the element; its radius is a fraction of the element's height.
/// </summary>
/// <param name="Scan">Eased progress of the scan, 0..1; negative when no scan is running.</param>
/// <param name="ScanId">Changes once per scan, so the renderer keeps the outgoing frame exactly once.</param>
/// <param name="PixelScale">Target pixels per layout pixel.</param>
public readonly record struct ScopeView(bool Lens, float LensX, float LensY, float LensR, float Scan, int ScanDir, ViewMode ScanFrom, long ScanId, float PixelScale)
{
    public static ScopeView None { get; } = new(false, 0.5f, 0.5f, 0.1f, -1, 1, ViewMode.Lit, 0, 1);
}

/// <summary>
/// Draws the bench on the app's WebGPU device. Raster frame: lamp shadow map → camera depth pre-pass → half-resolution
/// SSAO and blur → forward PBR into HDR → bloom chain → ACES tone map → FXAA.
/// Traced frame: one compute dispatch adds a sample per pixel to the accumulation buffer, then a resolve pass.
/// Both end in the compose pass, which draws the scan between two views, the hidden-line wireframe view and the
/// X-ray lens from the edge pass, into the element's target.
/// Everything here runs on the thread that calls <c>RenderOverride</c>.
/// </summary>
internal sealed unsafe class SceneRenderer : IDisposable
{
    private const int GlobalFloats = 204, MaxLiveSamples = 768;
    private const TextureFormat Hdr = TextureFormat.Rgba16float, DepthFormat = TextureFormat.Depth32float;
    private static readonly Vector3 Centre = new(0, -55, 0);

    private readonly Gpu _gpu;
    private readonly PartMesh _mesh = AnchorMesh.Shared;
    private readonly float[] _globals = new float[GlobalFloats];
    private readonly List<(char Kind, nint Handle)> _sized = [];
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private RenderPipeline* _shadowPipe, _prePipe, _mainPipe, _ssaoPipe, _blurPipe, _brightPipe, _downPipe, _upPipe, _tonePipe, _resolvePipe, _fxaaPipe, _wirePipe, _composePipe;
    private ComputePipeline* _tracePipe;
    private Buffer* _vertices, _indices, _sim, _globalBuffer, _shadowUniform, _preUniform, _fxUniform, _nodes, _tris, _accum, _readback, _lineIndices, _scopeUniform;
    private Texture* _shadow, _mark, _depth, _hdr, _aoA, _aoB, _bloom0, _bloom1, _bloom2, _ldr, _post, _prev, _wire;
    private TextureView* _shadowView, _markView, _depthView, _hdrView, _aoAView, _aoBView, _bloom0View, _bloom1View, _bloom2View, _ldrView, _postView, _prevView, _wireView;
    private Sampler* _linear, _compare;
    private BindGroup* _shadowBind, _preBind, _mainBind, _ssaoBind, _blurBind, _brightBind, _down1Bind, _down2Bind, _up1Bind, _up0Bind, _toneBind, _resolveBind, _fxaaBind, _traceBind, _wireBind, _composeBind;

    private (int W, int H, int Iw, int Ih, TextureFormat Format) _size;
    private int _shadowSize, _indexCount, _vertexCount, _lineCount;
    private long _scanId;
    private bool _prevValid;
    private ulong _nodeBytes, _triBytes, _accumBytes;
    private string _markSerial = "\0";
    private LoadReport? _simReport;
    private bool _simCleared;
    private object? _traceKey;
    private int _traceFrame;
    private bool _mapPending;
    private (int W, int H, int Samples) _mapImage;

    public SceneRenderer(Gpu gpu)
    {
        _gpu = gpu;
        gpu.Guard("pipelines", BuildStatic);
    }

    /// <summary>Samples accumulated by the path tracer for the current view.</summary>
    public int Samples => _traceFrame;
    public int Triangles => _mesh.TriangleCount;
    public int Edges => _mesh.EdgeCount;
    public (int W, int H) InternalSize => (_size.Iw, _size.Ih);

    /// <summary>Called with the accumulation buffer's contents once a readback requested by <see cref="RequestReadback"/> lands.</summary>
    public Action<TraceImage>? ReadbackReady { get; set; }
    public bool ReadbackPending => _mapPending;

    /// <summary>Called when the device refuses to map the readback buffer.</summary>
    public Action? ReadbackFailed { get; set; }

    private void BuildStatic()
    {
        var gpu = _gpu;
        VertexLayout[] layout =
        [
            new(32, [(VertexFormat.Float32x3, 0, 0), (VertexFormat.Float32, 12, 1), (VertexFormat.Float32x3, 16, 2)]),
            new(16, [(VertexFormat.Float32x4, 0, 3)]),
        ];
        var depth = gpu.Shader(Shaders.Depth);
        _shadowPipe = gpu.RenderPipeline(depth, new PipelineSpec("vsDepth", "fsDepth", layout, [], DepthFormat, Cull: CullMode.None, DepthBias: 2, SlopeBias: 2.5f));
        _prePipe = gpu.RenderPipeline(depth, new PipelineSpec("vsDepth", "fsDepth", layout, [], DepthFormat, Cull: CullMode.None));
        _wirePipe = gpu.RenderPipeline(depth, new PipelineSpec("vsDepth", "fsWire", layout, [TextureFormat.Rgba8Unorm], Cull: CullMode.None, Additive: true, Lines: true));
        gpu.Api.ShaderModuleRelease(depth);

        var main = gpu.Shader(Shaders.Common + Shaders.Main);
        _mainPipe = gpu.RenderPipeline(main, new PipelineSpec("vsMain", "fsMain", layout, [Hdr], DepthFormat, DepthWrite: false, DepthCompare: CompareFunction.LessEqual, Cull: CullMode.None));
        gpu.Api.ShaderModuleRelease(main);

        var post = gpu.Shader(Shaders.GlobalsOnly + Shaders.Post);
        PipelineSpec Full(string fragment, TextureFormat target, bool additive = false) => new("vsFull", fragment, [], [target], Cull: CullMode.None, Additive: additive);
        _ssaoPipe = gpu.RenderPipeline(post, Full("fsSsao", TextureFormat.R8Unorm));
        _blurPipe = gpu.RenderPipeline(post, Full("fsBlur", TextureFormat.R8Unorm));
        _brightPipe = gpu.RenderPipeline(post, Full("fsBright", Hdr));
        _downPipe = gpu.RenderPipeline(post, Full("fsDown", Hdr));
        _upPipe = gpu.RenderPipeline(post, Full("fsUp", Hdr, additive: true));
        _tonePipe = gpu.RenderPipeline(post, Full("fsTone", TextureFormat.Rgba8Unorm));
        _resolvePipe = gpu.RenderPipeline(post, Full("fsResolve", TextureFormat.Rgba8Unorm));
        _fxaaPipe = gpu.RenderPipeline(post, Full("fsFxaa", TextureFormat.Rgba8Unorm));
        gpu.Api.ShaderModuleRelease(post);

        var trace = gpu.Shader(Shaders.Common + TraceShader.Source);
        _tracePipe = gpu.ComputePipeline(trace, "csTrace");
        gpu.Api.ShaderModuleRelease(trace);

        // Mesh plus the bench mat (group 10): one vertex stream, one draw.
        const float Mat = 3200;
        var vertices = new MeshVertex[_mesh.Vertices.Length + 4];
        _mesh.Vertices.CopyTo(vertices, 0);
        var first = (uint)_mesh.Vertices.Length;
        Vector2[] corners = [new(-1, -1), new(1, -1), new(1, 1), new(-1, 1)];
        for (var i = 0; i < 4; i++)
            vertices[first + i] = new MeshVertex { Position = new Vector3(corners[i].X * Mat, corners[i].Y * Mat + Centre.Y, Sl24.BenchZ), Normal = Vector3.UnitZ, Group = 10 };
        uint[] indices = [.. _mesh.Indices, first, first + 1, first + 2, first, first + 2, first + 3];
        (_vertexCount, _indexCount) = (vertices.Length, indices.Length);
        _vertices = gpu.Buffer<MeshVertex>(vertices, BufferUsage.Vertex);
        _indices = gpu.Buffer<uint>(indices, BufferUsage.Index);
        _lineCount = _mesh.Lines.Length;
        _lineIndices = gpu.Buffer<uint>(_mesh.Lines, BufferUsage.Index);
        _scopeUniform = gpu.Buffer(96, BufferUsage.Uniform | BufferUsage.CopyDst);
        _sim = gpu.Buffer((ulong)_vertexCount * 16, BufferUsage.Vertex | BufferUsage.CopyDst);
        _simCleared = true;

        var bvh = Bvh.Build(_mesh);
        _nodeBytes = (ulong)(bvh.Nodes.Length * sizeof(BvhNode));
        _triBytes = (ulong)(bvh.Triangles.Length * sizeof(BvhTriangle));
        _nodes = gpu.Buffer<BvhNode>(bvh.Nodes, BufferUsage.Storage);
        _tris = gpu.Buffer<BvhTriangle>(bvh.Triangles, BufferUsage.Storage);

        _globalBuffer = gpu.Buffer(GlobalFloats * 4, BufferUsage.Uniform | BufferUsage.CopyDst);
        _shadowUniform = gpu.Buffer(80, BufferUsage.Uniform | BufferUsage.CopyDst);
        _preUniform = gpu.Buffer(80, BufferUsage.Uniform | BufferUsage.CopyDst);
        _fxUniform = gpu.Buffer(16, BufferUsage.Uniform | BufferUsage.CopyDst);
        _linear = gpu.Sampler(FilterMode.Linear, AddressMode.ClampToEdge);
        _compare = gpu.Sampler(FilterMode.Linear, AddressMode.ClampToEdge, CompareFunction.LessEqual);
        _shadowBind = gpu.Bind(_shadowPipe, 0, Gpu.Entry(0, _shadowUniform, 80));
        _preBind = gpu.Bind(_prePipe, 0, Gpu.Entry(0, _preUniform, 80));

        _mark = gpu.Texture(MarkPlate.Width, MarkPlate.Height, TextureFormat.R8Unorm, TextureUsage.TextureBinding | TextureUsage.CopyDst);
        _markView = gpu.View(_mark);
    }

    /// <summary>Renders one frame into <paramref name="target"/>. Returns true when another frame should follow (the tracer is still converging).</summary>
    public bool Render(SceneFrame frame, OrbitCamera camera, SceneInk ink, TextureView* target, TextureFormat format, int width, int height, bool moving, int forceTraceSamples, in ScopeView scope)
    {
        var gpu = _gpu;
        var api = gpu.Api;
        var settings = frame.Settings;
        EnsureSized(width, height, settings.RenderScale, format);
        EnsureShadow(settings.Shadows ? settings.ShadowSize : 16);
        if (frame.Serial != _markSerial)
        {
            _markSerial = frame.Serial;
            gpu.Upload(_mark, MarkPlate.Draw(frame.Serial), MarkPlate.Width, MarkPlate.Height, 1);
        }
        UploadSim(frame);

        var tracing = forceTraceSamples > 0 || (frame.Trace && frame.Mode is ViewMode.Lit or ViewMode.Raking && !moving);
        var limit = forceTraceSamples > 0 ? forceTraceSamples : MaxLiveSamples;
        var key = (camera, frame.Lamp, frame.Mode, frame.Ambient, frame.Unit, _size.Iw, _size.Ih, settings.TraceBounces, ink);
        if (!key.Equals(_traceKey))
        {
            _traceKey = key;
            _traceFrame = 0;
        }

        // The certificate is always the plain traced image: no lens, no scan, no wireframe.
        var plain = forceTraceSamples > 0 || !frame.HasUnit;
        var wireView = frame.Mode == ViewMode.Wire && !plain;
        var lens = scope.Lens && !plain;
        var scanning = scope.Scan >= 0 && !plain && _prevValid;

        WriteGlobals(frame, camera, ink);
        var encoder = gpu.Encoder();
        if (scope.ScanId != _scanId)
        {
            // A view switch: keep the outgoing frame before anything overwrites it.
            _scanId = scope.ScanId;
            gpu.Copy(encoder, _post, _prev, (uint)_size.W, (uint)_size.H);
            _prevValid = true;
            scanning = scope.Scan >= 0 && !plain;
        }
        var needWire = wireView || lens || (scanning && scope.ScanFrom == ViewMode.Wire);
        var more = false;
        if (tracing && frame.HasUnit)
        {
            if (_traceFrame < limit)
            {
                var pass = api.CommandEncoderBeginComputePass(encoder, null);
                api.ComputePassEncoderSetPipeline(pass, _tracePipe);
                api.ComputePassEncoderSetBindGroup(pass, 0, _traceBind, 0, null);
                api.ComputePassEncoderDispatchWorkgroups(pass, (uint)(_size.Iw + 7) / 8, (uint)(_size.Ih + 7) / 8, 1);
                api.ComputePassEncoderEnd(pass);
                api.ComputePassEncoderRelease(pass);
                _traceFrame++;
            }
            more = _traceFrame < limit;
            Fullscreen(encoder, _ldrView, _resolvePipe, _resolveBind);
            if (needWire) DrawMesh(encoder, gpu.Begin(encoder, null, null, _depthView), _prePipe, _preBind);
        }
        else
        {
            Raster(encoder, frame);
        }

        Span<float> fx = [1f / width, 1f / height, settings.Fxaa && !tracing ? 1 : 0, 0];
        gpu.Write<float>(_fxUniform, fx);
        Fullscreen(encoder, _postView, _fxaaPipe, _fxaaBind);

        if (needWire)
        {
            var pass = gpu.Begin(encoder, _wireView, new Color(0, 0, 0, 0));
            api.RenderPassEncoderSetPipeline(pass, _wirePipe);
            api.RenderPassEncoderSetBindGroup(pass, 0, _wireBind, 0, null);
            api.RenderPassEncoderSetVertexBuffer(pass, 0, _vertices, 0, (ulong)_vertexCount * 32);
            api.RenderPassEncoderSetVertexBuffer(pass, 1, _sim, 0, (ulong)_vertexCount * 16);
            api.RenderPassEncoderSetIndexBuffer(pass, _lineIndices, IndexFormat.Uint32, 0, (ulong)_lineCount * 4);
            api.RenderPassEncoderDrawIndexed(pass, (uint)_lineCount, 1, 0, 0, 0);
            gpu.End(pass);
        }

        static Vector3 Display(Vector3 linear) => new(MathF.Pow(linear.X, 1 / 2.2f), MathF.Pow(linear.Y, 1 / 2.2f), MathF.Pow(linear.Z, 1 / 2.2f));
        Span<float> sc = stackalloc float[24];
        (sc[0], sc[1], sc[2], sc[3]) = (scope.LensX * width, scope.LensY * height, scope.LensR * height, !lens ? 0 : wireView ? 2 : 1);
        (sc[4], sc[5], sc[6], sc[7]) = (scanning ? (scope.ScanDir > 0 ? scope.Scan : 1 - scope.Scan) * height : -1, scope.ScanDir, wireView ? 1 : 0, scope.ScanFrom == ViewMode.Wire ? 1 : 0);
        (sc[8], sc[9], sc[10]) = (MathF.Max(scope.PixelScale, 0.5f), 1f / width, 1f / height);
        Display(ink.Ground).CopyTo(sc[12..]); Display(ink.Text).CopyTo(sc[16..]); Display(ink.Accent).CopyTo(sc[20..]);
        gpu.Write<float>(_scopeUniform, sc);
        Fullscreen(encoder, target, _composePipe, _composeBind);

        gpu.Submit(encoder);
        PumpReadback();
        return more || _mapPending;
    }

    private void DrawMesh(CommandEncoder* encoder, RenderPassEncoder* pass, RenderPipeline* pipeline, BindGroup* bind)
    {
        var api = _gpu.Api;
        api.RenderPassEncoderSetPipeline(pass, pipeline);
        api.RenderPassEncoderSetBindGroup(pass, 0, bind, 0, null);
        api.RenderPassEncoderSetVertexBuffer(pass, 0, _vertices, 0, (ulong)_vertexCount * 32);
        api.RenderPassEncoderSetVertexBuffer(pass, 1, _sim, 0, (ulong)_vertexCount * 16);
        api.RenderPassEncoderSetIndexBuffer(pass, _indices, IndexFormat.Uint32, 0, (ulong)_indexCount * 4);
        api.RenderPassEncoderDrawIndexed(pass, (uint)_indexCount, 1, 0, 0, 0);
        _gpu.End(pass);
    }

    private void Raster(CommandEncoder* encoder, SceneFrame frame)
    {
        var gpu = _gpu;
        var api = gpu.Api;
        void DrawMesh(RenderPassEncoder* pass, RenderPipeline* pipeline, BindGroup* bind) => this.DrawMesh(encoder, pass, pipeline, bind);

        if (frame.HasUnit)
        {
            DrawMesh(gpu.Begin(encoder, null, null, _shadowView), _shadowPipe, _shadowBind);
            DrawMesh(gpu.Begin(encoder, null, null, _depthView), _prePipe, _preBind);
            Fullscreen(encoder, _aoAView, _ssaoPipe, _ssaoBind);
            Fullscreen(encoder, _aoBView, _blurPipe, _blurBind);
            DrawMesh(gpu.Begin(encoder, _hdrView, GroundClear(), _depthView, clearDepth: false), _mainPipe, _mainBind);
        }
        else
        {
            gpu.End(gpu.Begin(encoder, _hdrView, GroundClear()));
        }

        if (frame.Settings.Bloom && frame.HasUnit)
        {
            Fullscreen(encoder, _bloom0View, _brightPipe, _brightBind);
            Fullscreen(encoder, _bloom1View, _downPipe, _down1Bind);
            Fullscreen(encoder, _bloom2View, _downPipe, _down2Bind);
            Fullscreen(encoder, _bloom1View, _upPipe, _up1Bind, load: true);
            Fullscreen(encoder, _bloom0View, _upPipe, _up0Bind, load: true);
        }
        Fullscreen(encoder, _ldrView, _tonePipe, _toneBind);
    }

    private Color GroundClear() => new(_globals[104], _globals[105], _globals[106], 1);

    /// <summary>The linear value that the ACES fit maps to <paramref name="c"/>, so the far field lands on the page ground.</summary>
    private static Vector3 InverseTone(Vector3 c)
    {
        static float One(float y)
        {
            y = Math.Clamp(y, 0, 0.98f);
            float a = 2.51f - 2.43f * y, b = 0.03f - 0.59f * y, k = -0.14f * y;
            return (-b + MathF.Sqrt(b * b - 4 * a * k)) / (2 * a);
        }
        return new Vector3(One(c.X), One(c.Y), One(c.Z));
    }

    private void Fullscreen(CommandEncoder* encoder, TextureView* target, RenderPipeline* pipeline, BindGroup* bind, bool load = false)
    {
        var api = _gpu.Api;
        var pass = _gpu.Begin(encoder, target, load ? null : new Color(0, 0, 0, 1));
        api.RenderPassEncoderSetPipeline(pass, pipeline);
        api.RenderPassEncoderSetBindGroup(pass, 0, bind, 0, null);
        api.RenderPassEncoderDraw(pass, 3, 1, 0, 0);
        _gpu.End(pass);
    }

    // ---------- uniforms ----------

    private void WriteGlobals(SceneFrame frame, OrbitCamera camera, SceneInk ink)
    {
        var g = _globals;
        var aspect = (float)_size.Iw / _size.Ih;
        var viewProj = camera.View * OrbitCamera.Projection(aspect);
        Matrix4x4.Invert(viewProj, out var inverse);

        // The Wire view draws its edges in the compose pass; the surface under it (and inside its lens) is the Lit view.
        var mode = frame.Mode == ViewMode.Wire ? ViewMode.Lit : frame.Mode;
        var lamp = frame.Lamp;
        var lampPos = Centre + lamp.Direction * 900f;
        var lampUp = MathF.Abs(lamp.Direction.Z) > 0.97f ? Vector3.UnitX : Vector3.UnitZ;
        var lightViewProj = Matrix4x4.CreateLookAt(lampPos, Centre, lampUp) * Matrix4x4.CreatePerspectiveFieldOfView(80f * MathF.PI / 180f, 1, 120, 2600);
        var lit = mode is ViewMode.Lit or ViewMode.Section;
        var lampPower = (float)lamp.Intensity * (lit ? 1.1f : 3.4f);
        var studio = mode == ViewMode.Raking ? (float)frame.Ambient : 1.5f;

        PutMatrix(0, viewProj); PutMatrix(16, inverse); PutMatrix(32, lightViewProj);
        Put(48, camera.Position, (float)_clock.Elapsed.TotalSeconds);
        Put(52, lampPos, lampPower);
        Put(56, Lighting.KelvinToRgb(lamp.Kelvin), MathF.Cos(38f * MathF.PI / 180f));
        Put(60, Vector3.Normalize(Centre - lampPos), MathF.Cos(27f * MathF.PI / 180f));
        Put(64, new Vector3((int)mode, studio, (float)frame.Exaggeration), (float)frame.SectionCut);
        Put(68, new Vector3(frame.Settings.Shadows ? 1 : 0, frame.Settings.Ssao ? frame.Settings.SsaoSamples : 0, Math.Min(frame.Defects.Length, 8)), Math.Min(frame.Findings.Length, 8));
        Put(72, new Vector3(_size.Iw, _size.Ih, 1f / _size.Iw), 1f / _size.Ih);
        Put(76, ink.Ground, Sl24.BenchZ);
        var selected = -1;
        for (var i = 0; i < Math.Min(frame.Findings.Length, 8); i++)
        {
            Put(172 + i * 4, frame.Findings[i].Position, 0);
            if (frame.Findings[i].Id == frame.SelectedFinding) selected = i;
        }
        Put(80, ink.Accent, selected);
        Put(84, ink.Bad, frame.Settings.Bloom ? 0.07f : 0f);
        Put(88, ink.Caution, 1.0f);
        Put(92, ink.Text, Math.Max(0, _traceFrame));
        Put(96, new Vector3(Sl24.Plate.X, Sl24.Plate.Y, Sl24.Plate.Z), Sl24.Plate.W);
        Put(100, new Vector3(frame.Settings.TraceBounces, _size.Iw, _size.Ih), 1f / Math.Max(_shadowSize, 1));
        Put(104, InverseTone(ink.Ground), 0);
        for (var i = 0; i < Math.Min(frame.Defects.Length, 8); i++)
        {
            var d = frame.Defects[i];
            Put(108 + i * 8, d.Position, d.Radius);
            Put(112 + i * 8, Vector3.Normalize(d.Direction), (int)d.Kind + Math.Clamp(d.Depth, 0, 1.9f) * 0.5f);
        }
        _gpu.Write<float>(_globalBuffer, g);

        Span<float> pass = stackalloc float[20];
        var stress = mode == ViewMode.Stress ? 1f : 0f;
        MemoryMarshal.Write(MemoryMarshal.AsBytes(pass), in lightViewProj);
        (pass[16], pass[17], pass[18], pass[19]) = (stress, (float)frame.Exaggeration, (float)frame.SectionCut, mode == ViewMode.Section ? 1 : 0);
        _gpu.Write<float>(_shadowUniform, pass);
        MemoryMarshal.Write(MemoryMarshal.AsBytes(pass), in viewProj);
        _gpu.Write<float>(_preUniform, pass);

        void PutMatrix(int at, Matrix4x4 m) => MemoryMarshal.Write(MemoryMarshal.AsBytes(g.AsSpan(at, 16)), in m);
    }

    private void Put(int at, Vector3 v, float w) => (_globals[at], _globals[at + 1], _globals[at + 2], _globals[at + 3]) = (v.X, v.Y, v.Z, w);

    private void UploadSim(SceneFrame frame)
    {
        var report = frame.Mode == ViewMode.Stress ? frame.Report : null;
        if (ReferenceEquals(report, _simReport) && (report is not null || _simCleared)) return;
        _simReport = report;
        var data = new float[_vertexCount * 4];
        if (report is not null)
        {
            for (var i = 0; i < report.Utilisation.Length; i++)
            {
                var d = report.Displacement[i];
                (data[i * 4], data[i * 4 + 1], data[i * 4 + 2], data[i * 4 + 3]) = (d.X, d.Y, d.Z, report.Utilisation[i]);
            }
        }
        _simCleared = report is null;
        _gpu.Write<float>(_sim, data);
    }

    // ---------- sized resources ----------

    private void EnsureShadow(int size)
    {
        if (size == _shadowSize) return;
        if (_shadowView != null) { _gpu.Api.TextureViewRelease(_shadowView); _gpu.Api.TextureRelease(_shadow); }
        _shadowSize = size;
        _shadow = _gpu.Texture((uint)size, (uint)size, DepthFormat, TextureUsage.RenderAttachment | TextureUsage.TextureBinding);
        _shadowView = _gpu.View(_shadow);
        if (_size.W > 0) BuildBindGroups();
    }

    private void EnsureSized(int width, int height, double scale, TextureFormat format)
    {
        int iw = Math.Max(16, (int)Math.Round(width * scale)), ih = Math.Max(16, (int)Math.Round(height * scale));
        if (_size == (width, height, iw, ih, format)) return;
        _size = (width, height, iw, ih, format);
        if (_composePipe == null || _composeFormat != format)
        {
            if (_composePipe != null) _gpu.Api.RenderPipelineRelease(_composePipe);
            var post = _gpu.Shader(Shaders.GlobalsOnly + Shaders.Post);
            _composePipe = _gpu.RenderPipeline(post, new PipelineSpec("vsFull", "fsCompose", [], [format], Cull: CullMode.None));
            _gpu.Api.ShaderModuleRelease(post);
            _composeFormat = format;
        }
        ReleaseSized();
        const TextureUsage Target = TextureUsage.RenderAttachment | TextureUsage.TextureBinding;
        (_depth, _depthView) = Sized((uint)iw, (uint)ih, DepthFormat, Target);
        (_hdr, _hdrView) = Sized((uint)iw, (uint)ih, Hdr, Target);
        (_aoA, _aoAView) = Sized((uint)(iw + 1) / 2, (uint)(ih + 1) / 2, TextureFormat.R8Unorm, Target);
        (_aoB, _aoBView) = Sized((uint)(iw + 1) / 2, (uint)(ih + 1) / 2, TextureFormat.R8Unorm, Target);
        (_bloom0, _bloom0View) = Sized((uint)iw / 2, (uint)ih / 2, Hdr, Target);
        (_bloom1, _bloom1View) = Sized((uint)iw / 4, (uint)ih / 4, Hdr, Target);
        (_bloom2, _bloom2View) = Sized((uint)iw / 8, (uint)ih / 8, Hdr, Target);
        (_ldr, _ldrView) = Sized((uint)iw, (uint)ih, TextureFormat.Rgba8Unorm, Target);
        (_post, _postView) = Sized((uint)width, (uint)height, TextureFormat.Rgba8Unorm, Target | TextureUsage.CopySrc);
        (_prev, _prevView) = Sized((uint)width, (uint)height, TextureFormat.Rgba8Unorm, TextureUsage.TextureBinding | TextureUsage.CopyDst);
        (_wire, _wireView) = Sized((uint)iw, (uint)ih, TextureFormat.Rgba8Unorm, Target);
        _prevValid = false;
        _accumBytes = (ulong)iw * (ulong)ih * 16;
        _accum = _gpu.Buffer(_accumBytes, BufferUsage.Storage | BufferUsage.CopySrc);
        _sized.Add(('b', (nint)_accum));
        _traceKey = null;
        if (_shadowView != null) BuildBindGroups();
    }

    private TextureFormat _composeFormat;

    private (nint, nint) SizedRaw(uint w, uint h, TextureFormat format, TextureUsage usage)
    {
        var texture = _gpu.Texture(w, h, format, usage);
        var view = _gpu.View(texture);
        _sized.Add(('t', (nint)texture));
        _sized.Add(('v', (nint)view));
        return ((nint)texture, (nint)view);
    }

    private (Pointer<Texture>, Pointer<TextureView>) Sized(uint w, uint h, TextureFormat format, TextureUsage usage)
    {
        var (t, v) = SizedRaw(w, h, format, usage);
        return (new Pointer<Texture>((Texture*)t), new Pointer<TextureView>((TextureView*)v));
    }

    private readonly List<nint> _binds = [];

    private void BuildBindGroups()
    {
        var gpu = _gpu;
        foreach (var b in _binds) gpu.Api.BindGroupRelease((BindGroup*)b);
        _binds.Clear();
        BindGroup* Keep(BindGroup* b) { _binds.Add((nint)b); return b; }
        const ulong G = GlobalFloats * 4;
        _mainBind = Keep(gpu.Bind(_mainPipe, 0, Gpu.Entry(0, _globalBuffer, G), Gpu.Entry(1, _shadowView), Gpu.Entry(2, _compare), Gpu.Entry(3, _aoBView), Gpu.Entry(4, _markView), Gpu.Entry(5, _linear)));
        _ssaoBind = Keep(gpu.Bind(_ssaoPipe, 0, Gpu.Entry(0, _globalBuffer, G), Gpu.Entry(1, _depthView)));
        _blurBind = Keep(gpu.Bind(_blurPipe, 0, Gpu.Entry(0, _aoAView)));
        _brightBind = Keep(gpu.Bind(_brightPipe, 0, Gpu.Entry(0, _hdrView), Gpu.Entry(1, _linear)));
        _down1Bind = Keep(gpu.Bind(_downPipe, 0, Gpu.Entry(0, _bloom0View), Gpu.Entry(1, _linear)));
        _down2Bind = Keep(gpu.Bind(_downPipe, 0, Gpu.Entry(0, _bloom1View), Gpu.Entry(1, _linear)));
        _up1Bind = Keep(gpu.Bind(_upPipe, 0, Gpu.Entry(0, _bloom2View), Gpu.Entry(1, _linear)));
        _up0Bind = Keep(gpu.Bind(_upPipe, 0, Gpu.Entry(0, _bloom1View), Gpu.Entry(1, _linear)));
        _toneBind = Keep(gpu.Bind(_tonePipe, 0, Gpu.Entry(0, _globalBuffer, G), Gpu.Entry(1, _hdrView), Gpu.Entry(2, _bloom0View), Gpu.Entry(3, _linear)));
        _resolveBind = Keep(gpu.Bind(_resolvePipe, 0, Gpu.Entry(0, _globalBuffer, G), Gpu.Entry(1, _accum, _accumBytes)));
        _fxaaBind = Keep(gpu.Bind(_fxaaPipe, 0, Gpu.Entry(0, _ldrView), Gpu.Entry(1, _linear), Gpu.Entry(2, _fxUniform, 16)));
        _wireBind = Keep(gpu.Bind(_wirePipe, 0, Gpu.Entry(0, _preUniform, 80), Gpu.Entry(1, _depthView)));
        _composeBind = Keep(gpu.Bind(_composePipe, 0, Gpu.Entry(0, _postView), Gpu.Entry(1, _prevView), Gpu.Entry(2, _wireView), Gpu.Entry(3, _linear), Gpu.Entry(4, _scopeUniform, 96)));
        _traceBind = Keep(gpu.Bind(_tracePipe, 0, Gpu.Entry(0, _globalBuffer, G), Gpu.Entry(1, _nodes, _nodeBytes), Gpu.Entry(2, _tris, _triBytes),
            Gpu.Entry(3, _accum, _accumBytes), Gpu.Entry(4, _markView), Gpu.Entry(5, _linear)));
    }

    private void ReleaseSized()
    {
        var api = _gpu.Api;
        foreach (var (kind, handle) in _sized)
        {
            if (kind == 't') api.TextureRelease((Texture*)handle);
            else if (kind == 'v') api.TextureViewRelease((TextureView*)handle);
            else api.BufferRelease((Buffer*)handle);
        }
        _sized.Clear();
    }

    // ---------- readback of the traced image ----------

    /// <summary>Copies the accumulation buffer back to the CPU; <see cref="ReadbackReady"/> fires from a later frame.</summary>
    public void RequestReadback()
    {
        if (_mapPending || _accum == null) return;
        var gpu = _gpu;
        _readback = gpu.Buffer(_accumBytes, BufferUsage.MapRead | BufferUsage.CopyDst);
        var encoder = gpu.Encoder();
        gpu.Api.CommandEncoderCopyBufferToBuffer(encoder, _accum, 0, _readback, 0, _accumBytes);
        gpu.Submit(encoder);
        _mapImage = (_size.Iw, _size.Ih, _traceFrame);
        _mapPending = true;
        gpu.MapRead(_readback, _accumBytes);
    }

    private void PumpReadback()
    {
        if (!_mapPending || _gpu.MapState == 0) return;
        if (_gpu.MapState < 0)
        {
            // The map was refused: drop the request so the certificate reports a failure, never a hang.
            _gpu.Api.BufferRelease(_readback);
            _readback = null;
            _mapPending = false;
            ReadbackFailed?.Invoke();
            return;
        }
        var api = _gpu.Api;
        var bytes = (int)(ulong)((long)_mapImage.W * _mapImage.H * 16);
        var pixels = new float[_mapImage.W * _mapImage.H * 4];
        new ReadOnlySpan<float>(api.BufferGetConstMappedRange(_readback, 0, (nuint)bytes), pixels.Length).CopyTo(pixels);
        api.BufferUnmap(_readback);
        api.BufferRelease(_readback);
        _readback = null;
        _mapPending = false;
        ReadbackReady?.Invoke(new TraceImage(_mapImage.W, _mapImage.H, pixels, _mapImage.Samples));
    }

    public void Dispose()
    {
        ReleaseSized();
        foreach (var b in _binds) _gpu.Api.BindGroupRelease((BindGroup*)b);
        _binds.Clear();
    }
}

/// <summary>A typed pointer that can sit in a tuple (raw pointers cannot be generic arguments).</summary>
internal readonly unsafe struct Pointer<T>(T* value) where T : unmanaged
{
    public T* Value { get; } = value;
    public static implicit operator T*(Pointer<T> p) => p.Value;
}
