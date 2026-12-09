using System.Runtime.InteropServices;
using Silk.NET.Core.Native;
using Silk.NET.WebGPU;
using Buffer = Silk.NET.WebGPU.Buffer;

namespace Proof.Rendering;

/// <summary>One vertex buffer's layout: stride, step mode and its attributes (format, byte offset, shader location).</summary>
internal readonly record struct VertexLayout(ulong Stride, (VertexFormat Format, ulong Offset, uint Location)[] Attributes);

/// <summary>Everything that varies between the render pipelines this app builds.</summary>
internal readonly record struct PipelineSpec(
    string Vertex, string? Fragment, VertexLayout[] Buffers, TextureFormat[] Targets,
    TextureFormat? Depth = null, bool DepthWrite = true, CompareFunction DepthCompare = CompareFunction.Less,
    CullMode Cull = CullMode.Back, bool Additive = false, int DepthBias = 0, float SlopeBias = 0, bool Lines = false, bool Over = false);

/// <summary>
/// Thin helpers over the webgpu.h C API that <c>WebGpuCanvasElement</c> hands out (Silk.NET.WebGPU 2.23).
/// It owns nothing it did not create: the device and queue belong to the Uno WebGPU backend.
/// Pipelines use automatic bind group layouts, so every binding a shader declares must be used by its entry point.
/// </summary>
internal sealed unsafe class Gpu : IDisposable
{
    private readonly Dictionary<string, nint> _names = [];
    // Native code calls back through static [UnmanagedCallersOnly] functions with this handle as user data:
    // WebAssembly cannot turn an instance delegate into a native function pointer.
    private readonly GCHandle _self;
    private volatile int _mapState;
    private string _scope = "";

    public Gpu(WebGPU api, Device* device, Queue* queue)
    {
        Api = api;
        Device = device;
        Queue = queue;
        _self = GCHandle.Alloc(this);
    }

    /// <summary>Diagnostics: skip the error scopes so the platform reports validation errors itself (<c>PROOFLAB_UNGUARDED=1</c>).</summary>
    private static readonly bool Unguarded = Environment.GetEnvironmentVariable("PROOFLAB_UNGUARDED") == "1";

    private void* Self => (void*)GCHandle.ToIntPtr(_self);

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static void OnError(ErrorType type, byte* message, void* user)
    {
        if (type == ErrorType.NoError || GCHandle.FromIntPtr((nint)user).Target is not Gpu gpu) return;
        lock (gpu.Errors) gpu.Errors.Add($"{gpu._scope}: {type}: {SilkMarshal.PtrToString((nint)message)}");
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvCdecl)])]
    private static void OnMapped(BufferMapAsyncStatus status, void* user)
    {
        if (GCHandle.FromIntPtr((nint)user).Target is Gpu gpu) gpu._mapState = status == BufferMapAsyncStatus.Success ? 1 : -1;
    }

    /// <summary>Asks for a buffer to be mapped for reading; <see cref="MapState"/> turns 1 (ready) or -1 (failed) on a later frame.</summary>
    public void MapRead(Buffer* buffer, ulong size)
    {
        _mapState = 0;
        Api.BufferMapAsync(buffer, MapMode.Read, 0, (nuint)size, new PfnBufferMapCallback(&OnMapped), Self);
    }

    /// <summary>0 while a map requested by <see cref="MapRead"/> is pending, 1 once it is readable, -1 if it failed.</summary>
    public int MapState => _mapState;

    public WebGPU Api { get; }
    public Device* Device { get; }
    public Queue* Queue { get; }

    /// <summary>Validation errors caught by <see cref="Guard"/>. Empty after a healthy Init.</summary>
    public List<string> Errors { get; } = [];

    /// <summary>A cached, null-terminated UTF-8 copy of a short name (entry points, labels). Freed on Dispose.</summary>
    public byte* Name(string s)
    {
        if (!_names.TryGetValue(s, out var p)) _names[s] = p = SilkMarshal.StringToPtr(s);
        return (byte*)p;
    }

    /// <summary>Runs <paramref name="body"/> inside a validation error scope; anything it trips lands in <see cref="Errors"/>.</summary>
    public void Guard(string scope, Action body)
    {
        if (Unguarded) { body(); return; }
        _scope = scope;
        Api.DevicePushErrorScope(Device, ErrorFilter.Validation);
        body();
        Api.DevicePopErrorScope(Device, new PfnErrorCallback(&OnError), Self);
    }

    public Limits Limits()
    {
        SupportedLimits l = default;
        Api.DeviceGetLimits(Device, &l);
        return l.Limits;
    }

    // ---------- resources ----------

    public ShaderModule* Shader(string wgsl)
    {
        var code = (byte*)SilkMarshal.StringToPtr(wgsl);
        var source = new ShaderModuleWGSLDescriptor { Chain = new ChainedStruct { SType = SType.ShaderModuleWgslDescriptor }, Code = code };
        var descriptor = new ShaderModuleDescriptor { NextInChain = (ChainedStruct*)&source };
        // Its own scope, so each module reports its own compile error.
        var outer = _scope;
        _scope = $"shader {wgsl.Length}";
        if (!Unguarded) Api.DevicePushErrorScope(Device, ErrorFilter.Validation);
        var module = Api.DeviceCreateShaderModule(Device, &descriptor);
        if (!Unguarded) Api.DevicePopErrorScope(Device, new PfnErrorCallback(&OnError), Self);
        _scope = outer;
        SilkMarshal.Free((nint)code);
        return module;
    }

    public Buffer* Buffer(ulong size, BufferUsage usage)
    {
        var descriptor = new BufferDescriptor { Size = (size + 3) & ~3UL, Usage = usage };
        return Api.DeviceCreateBuffer(Device, &descriptor);
    }

    public Buffer* Buffer<T>(ReadOnlySpan<T> data, BufferUsage usage) where T : unmanaged
    {
        var buffer = Buffer((ulong)Math.Max(4, data.Length * sizeof(T)), usage | BufferUsage.CopyDst);
        Write(buffer, data);
        return buffer;
    }

    public void Write<T>(Buffer* buffer, ReadOnlySpan<T> data, ulong offset = 0) where T : unmanaged
    {
        if (data.IsEmpty) return;
        fixed (T* p = data) Api.QueueWriteBuffer(Queue, buffer, offset, p, (nuint)(data.Length * sizeof(T)));
    }

    public void Write<T>(Buffer* buffer, in T value) where T : unmanaged
    {
        fixed (T* p = &value) Api.QueueWriteBuffer(Queue, buffer, 0, p, (nuint)sizeof(T));
    }

    public Texture* Texture(uint width, uint height, TextureFormat format, TextureUsage usage)
    {
        var descriptor = new TextureDescriptor
        {
            Size = new Extent3D(Math.Max(1, width), Math.Max(1, height), 1), Format = format, Usage = usage,
            Dimension = TextureDimension.Dimension2D, MipLevelCount = 1, SampleCount = 1,
        };
        return Api.DeviceCreateTexture(Device, &descriptor);
    }

    public TextureView* View(Texture* texture) => Api.TextureCreateView(texture, null);

    public void Upload(Texture* texture, ReadOnlySpan<byte> pixels, uint width, uint height, uint bytesPerPixel)
    {
        var destination = new ImageCopyTexture { Texture = texture, Aspect = TextureAspect.All };
        var layout = new TextureDataLayout { BytesPerRow = width * bytesPerPixel, RowsPerImage = height };
        var size = new Extent3D(width, height, 1);
        fixed (byte* p = pixels) Api.QueueWriteTexture(Queue, &destination, p, (nuint)pixels.Length, &layout, &size);
    }

    /// <summary>Copies one whole texture to another of the same size and format, on the GPU.</summary>
    public void Copy(CommandEncoder* encoder, Texture* from, Texture* to, uint width, uint height)
    {
        var source = new ImageCopyTexture { Texture = from, Aspect = TextureAspect.All };
        var destination = new ImageCopyTexture { Texture = to, Aspect = TextureAspect.All };
        var size = new Extent3D(width, height, 1);
        Api.CommandEncoderCopyTextureToTexture(encoder, &source, &destination, &size);
    }

    public Sampler* Sampler(FilterMode filter, AddressMode address, CompareFunction compare = CompareFunction.Undefined)
    {
        var descriptor = new SamplerDescriptor
        {
            AddressModeU = address, AddressModeV = address, AddressModeW = address,
            MagFilter = filter, MinFilter = filter, MipmapFilter = MipmapFilterMode.Nearest,
            LodMinClamp = 0, LodMaxClamp = 32, Compare = compare, MaxAnisotropy = 1,
        };
        return Api.DeviceCreateSampler(Device, &descriptor);
    }

    // ---------- pipelines ----------

    public RenderPipeline* RenderPipeline(ShaderModule* module, in PipelineSpec spec)
    {
        var attributeCount = 0;
        foreach (var b in spec.Buffers) attributeCount += b.Attributes.Length;
        var attributes = stackalloc VertexAttribute[Math.Max(1, attributeCount)];
        var buffers = stackalloc VertexBufferLayout[Math.Max(1, spec.Buffers.Length)];
        var next = 0;
        for (var i = 0; i < spec.Buffers.Length; i++)
        {
            var first = next;
            foreach (var (format, offset, location) in spec.Buffers[i].Attributes)
                attributes[next++] = new VertexAttribute { Format = format, Offset = offset, ShaderLocation = location };
            buffers[i] = new VertexBufferLayout
            {
                ArrayStride = spec.Buffers[i].Stride, StepMode = VertexStepMode.Vertex,
                AttributeCount = (nuint)(next - first), Attributes = attributes + first,
            };
        }

        var blend = new BlendState
        {
            Color = new BlendComponent { Operation = BlendOperation.Add, SrcFactor = BlendFactor.One, DstFactor = BlendFactor.One },
            Alpha = new BlendComponent { Operation = BlendOperation.Add, SrcFactor = BlendFactor.One, DstFactor = BlendFactor.One },
        };
        // Premultiplied "over": what the element's target expects, since the backend composites it as premultiplied alpha.
        var over = new BlendState
        {
            Color = new BlendComponent { Operation = BlendOperation.Add, SrcFactor = BlendFactor.One, DstFactor = BlendFactor.OneMinusSrcAlpha },
            Alpha = new BlendComponent { Operation = BlendOperation.Add, SrcFactor = BlendFactor.One, DstFactor = BlendFactor.OneMinusSrcAlpha },
        };
        var targets = stackalloc ColorTargetState[Math.Max(1, spec.Targets.Length)];
        for (var i = 0; i < spec.Targets.Length; i++)
            targets[i] = new ColorTargetState { Format = spec.Targets[i], WriteMask = ColorWriteMask.All, Blend = spec.Additive ? &blend : spec.Over ? &over : null };
        var fragment = new FragmentState
        {
            Module = module, EntryPoint = spec.Fragment is null ? null : Name(spec.Fragment),
            TargetCount = (nuint)spec.Targets.Length, Targets = targets,
        };
        var keep = new StencilFaceState { Compare = CompareFunction.Always, FailOp = StencilOperation.Keep, DepthFailOp = StencilOperation.Keep, PassOp = StencilOperation.Keep };
        var depth = new DepthStencilState
        {
            Format = spec.Depth ?? TextureFormat.Depth32float, DepthWriteEnabled = spec.DepthWrite, DepthCompare = spec.DepthCompare,
            StencilFront = keep, StencilBack = keep, DepthBias = spec.DepthBias, DepthBiasSlopeScale = spec.SlopeBias,
        };
        var descriptor = new RenderPipelineDescriptor
        {
            Vertex = new VertexState { Module = module, EntryPoint = Name(spec.Vertex), BufferCount = (nuint)spec.Buffers.Length, Buffers = buffers },
            Primitive = new PrimitiveState { Topology = spec.Lines ? PrimitiveTopology.LineList : PrimitiveTopology.TriangleList, FrontFace = FrontFace.Ccw, CullMode = spec.Cull },
            DepthStencil = spec.Depth is null ? null : &depth,
            Multisample = new MultisampleState { Count = 1, Mask = uint.MaxValue },
            Fragment = spec.Fragment is null ? null : &fragment,
        };
        return Api.DeviceCreateRenderPipeline(Device, &descriptor);
    }

    public ComputePipeline* ComputePipeline(ShaderModule* module, string entry)
    {
        var descriptor = new ComputePipelineDescriptor { Compute = new ProgrammableStageDescriptor { Module = module, EntryPoint = Name(entry) } };
        return Api.DeviceCreateComputePipeline(Device, &descriptor);
    }

    public static BindGroupEntry Entry(uint binding, Buffer* buffer, ulong size) => new() { Binding = binding, Buffer = buffer, Size = size };
    public static BindGroupEntry Entry(uint binding, TextureView* view) => new() { Binding = binding, TextureView = view };
    public static BindGroupEntry Entry(uint binding, Sampler* sampler) => new() { Binding = binding, Sampler = sampler };

    public BindGroup* Bind(RenderPipeline* pipeline, uint group, params ReadOnlySpan<BindGroupEntry> entries)
    {
        var layout = Api.RenderPipelineGetBindGroupLayout(pipeline, group);
        var result = Bind(layout, entries);
        Api.BindGroupLayoutRelease(layout);
        return result;
    }

    public BindGroup* Bind(ComputePipeline* pipeline, uint group, params ReadOnlySpan<BindGroupEntry> entries)
    {
        var layout = Api.ComputePipelineGetBindGroupLayout(pipeline, group);
        var result = Bind(layout, entries);
        Api.BindGroupLayoutRelease(layout);
        return result;
    }

    private BindGroup* Bind(BindGroupLayout* layout, ReadOnlySpan<BindGroupEntry> entries)
    {
        fixed (BindGroupEntry* p = entries)
        {
            var descriptor = new BindGroupDescriptor { Layout = layout, EntryCount = (nuint)entries.Length, Entries = p };
            return Api.DeviceCreateBindGroup(Device, &descriptor);
        }
    }

    // ---------- passes ----------

    public CommandEncoder* Encoder() => Api.DeviceCreateCommandEncoder(Device, null);

    /// <summary>Begins a pass with zero or one colour target and an optional depth target.</summary>
    public RenderPassEncoder* Begin(CommandEncoder* encoder, TextureView* color, Color? clear, TextureView* depth = null, bool clearDepth = true)
    {
        var colorAttachment = new RenderPassColorAttachment
        {
            View = color, DepthSlice = uint.MaxValue, LoadOp = clear is null ? LoadOp.Load : LoadOp.Clear, StoreOp = StoreOp.Store,
            ClearValue = clear ?? default,
        };
        var depthAttachment = new RenderPassDepthStencilAttachment
        {
            View = depth, DepthLoadOp = clearDepth ? LoadOp.Clear : LoadOp.Load, DepthStoreOp = StoreOp.Store, DepthClearValue = 1f,
        };
        var descriptor = new RenderPassDescriptor
        {
            ColorAttachmentCount = color is null ? 0u : 1u, ColorAttachments = color is null ? null : &colorAttachment,
            DepthStencilAttachment = depth is null ? null : &depthAttachment,
        };
        return Api.CommandEncoderBeginRenderPass(encoder, &descriptor);
    }

    public void End(RenderPassEncoder* pass)
    {
        Api.RenderPassEncoderEnd(pass);
        Api.RenderPassEncoderRelease(pass);
    }

    public void Submit(CommandEncoder* encoder)
    {
        var commands = Api.CommandEncoderFinish(encoder, null);
        Api.QueueSubmit(Queue, 1, &commands);
        Api.CommandBufferRelease(commands);
        Api.CommandEncoderRelease(encoder);
    }

    public void Dispose()
    {
        if (_self.IsAllocated) _self.Free();
        foreach (var p in _names.Values) SilkMarshal.Free(p);
        _names.Clear();
    }
}
