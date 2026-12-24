using Microsoft.UI.Xaml.Controls;
using System.Numerics;
using System.Runtime.InteropServices;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using WinRT;

namespace SonoLyrics;

// Owns the D3D11 resources for one immersive/fullscreen session.
internal sealed class FlowRenderer : IDisposable
{
    [ComImport, Guid("63aad0b8-7c24-40ff-85a8-640d944cc325"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISwapChainPanelNative
    {
        void SetSwapChain(nint swapChain);
    }

    private static readonly Lazy<(ReadOnlyMemory<byte> Vertex, ReadOnlyMemory<byte> Pixel)> Shaders = new(() =>
    {
        using var source = typeof(FlowRenderer).Assembly.GetManifestResourceStream("Flow.hlsl")
            ?? throw new InvalidOperationException("Missing background shader");
        using var reader = new StreamReader(source);
        string hlsl = reader.ReadToEnd();
        return (Compiler.Compile(hlsl, "VS", "Flow.hlsl", "vs_5_0"),
                Compiler.Compile(hlsl, "PS", "Flow.hlsl", "ps_5_0"));
    });

    private readonly Stack<IDisposable> resources = new();
    private readonly ID3D11Device device;
    private readonly ID3D11DeviceContext context;
    private readonly ID3D11Buffer constants;
    private readonly IDXGISwapChain2 chain;
    private readonly ISwapChainPanelNative panel;
    private ID3D11RenderTargetView? target;
    private uint width, height;
    private float scale;
    private bool attached;
    public string AdapterName { get; }

    private T Own<T>(T resource) where T : IDisposable
    {
        resources.Push(resource);
        return resource;
    }

    public FlowRenderer(SwapChainPanel host)
    {
        panel = host.As<ISwapChainPanelNative>();
        try
        {
            using var factory = DXGI.CreateDXGIFactory2<IDXGIFactory6>(false);
            using var adapter = LowPowerAdapter(factory);
            D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport,
                [FeatureLevel.Level_11_0], out var gpu, out ID3D11DeviceContext dc).CheckError();
            device = Own(gpu);
            context = Own(dc);
            var shader = Shaders.Value;
            context.VSSetShader(Own(device.CreateVertexShader(shader.Vertex.Span)));
            context.PSSetShader(Own(device.CreatePixelShader(shader.Pixel.Span)));
            context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            constants = Own(device.CreateBuffer(new BufferDescription(48, BindFlags.ConstantBuffer)));
            context.PSSetConstantBuffer(0, constants);

            var desc = new SwapChainDescription1(1, 1, Format.B8G8R8A8_UNorm, false,
                Usage.RenderTargetOutput, 2, Scaling.Stretch, SwapEffect.FlipSequential, AlphaMode.Premultiplied);
            using var swap = factory.CreateSwapChainForComposition(device, desc);
            chain = Own(swap.QueryInterface<IDXGISwapChain2>());
            AdapterName = adapter.Description1.Description;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private static IDXGIAdapter1 LowPowerAdapter(IDXGIFactory6 factory)
    {
        for (uint i = 0; factory.EnumAdapterByGpuPreference(i, GpuPreference.MinimumPower,
                 out IDXGIAdapter1? adapter).Success && adapter != null; i++)
        {
            if ((adapter.Description1.Flags & AdapterFlags.Software) == 0) return adapter;
            adapter.Dispose();
        }
        throw new NotSupportedException("No hardware graphics adapter");
    }

    public void Draw(uint w, uint h, float dpiScale, Vector3 light, Vector3 dark, Vector3 accent, long ms)
    {
        if (w != width || h != height)
        {
            context.UnsetRenderTargets();
            target?.Dispose();
            target = null;
            chain.ResizeBuffers(2, w, h, Format.B8G8R8A8_UNorm, SwapChainFlags.None).CheckError();
            using var back = chain.GetBuffer<ID3D11Texture2D>(0);
            target = device.CreateRenderTargetView(back);
            context.RSSetViewport(0, 0, w, h);
            width = w;
            height = h;
        }
        if (scale != dpiScale)
        {
            chain.MatrixTransform = Matrix3x2.CreateScale(1 / dpiScale);
            scale = dpiScale;
        }

        // Palette vectors also feed the BGRA software path. HLSL returns logical RGB.
        Vector4 Row(Vector3 bgr, int period) =>
            new(bgr.Z, bgr.Y, bgr.X, ms % period * MathF.Tau / period);
        Span<Vector4> frame = stackalloc Vector4[3] { Row(light, 23000), Row(dark, 29000), Row(accent, 37000) };
        context.UpdateSubresource(frame, constants);
        context.OMSetRenderTargets(target!);
        context.Draw(3, 0);
#if LAYOUT_CHECK
        if (sampleRequested) SamplePixels();
#endif
        chain.Present(0, PresentFlags.None).CheckError();
        if (!attached)
        {
            panel.SetSwapChain(chain.NativePointer);
            attached = true;
        }
    }

#if LAYOUT_CHECK
    // RenderTargetBitmap omits swap chains. Read the actual shader output only in tests.
    private bool sampleRequested;
    private byte[]? sample;

    public async Task<byte[]> CaptureSample()
    {
        sampleRequested = true;
        for (int retry = 0; retry < 50 && sampleRequested; retry++) await Task.Delay(20);
        if (sampleRequested || sample == null) throw new InvalidOperationException("GPU frame timeout");
        return sample;
    }

    private void SamplePixels()
    {
        using var back = chain.GetBuffer<ID3D11Texture2D>(0);
        using var copy = device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm,
            width, height, mipLevels: 1, bindFlags: BindFlags.None, usage: ResourceUsage.Staging,
            cpuAccessFlags: CpuAccessFlags.Read));
        context.CopyResource(copy, back);
        var data = context.Map(copy, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            sample = new byte[width * 4];
            Marshal.Copy(data.DataPointer + (int)(data.RowPitch * (height / 2)), sample, 0, sample.Length);
            sampleRequested = false;
        }
        finally { context.Unmap(copy, 0); }
    }
#endif

    public void Dispose()
    {
        try
        {
            if (attached) panel.SetSwapChain(0);
        }
        catch (COMException error) { System.Diagnostics.Debug.WriteLine(error); }
        finally
        {
            attached = false;
            target?.Dispose();
            target = null;
            while (resources.TryPop(out var resource)) resource.Dispose();
        }
    }
}
