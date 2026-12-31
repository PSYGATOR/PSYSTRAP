using System.Runtime.InteropServices;

using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace Bloxstrap.Integrations.Shaders
{
    /// <summary>
    /// PSYstrap: draws the frames between two real ones. Keeps the last few frames, works out how everything moved from
    /// one to the next (once per real frame) and can then draw any moment in between.
    /// Not thread safe, use it on the thread that made it.
    /// </summary>
    public sealed class FrameGenerator : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Constants { public float PixelX, PixelY, CellX, CellY, Mip, Phase, Pad1, Pad2; }

        /// <summary>A texture that can be drawn on and read.</summary>
        private sealed class Picture : IDisposable
        {
            public readonly ID3D11Texture2D Texture;
            public readonly ID3D11RenderTargetView Target;
            public readonly ID3D11ShaderResourceView View;
            public readonly int Width, Height;

            public Picture(ID3D11Device device, Format format, int width, int height, bool mips = false)
            {
                (Width, Height) = (Math.Max(1, width), Math.Max(1, height));
                Texture = device.CreateTexture2D(new Texture2DDescription(format, Width, Height, 1, mips ? 0 : 1, BindFlags.RenderTarget | BindFlags.ShaderResource,
                    miscFlags: mips ? ResourceOptionFlags.GenerateMips : ResourceOptionFlags.None));
                Target = device.CreateRenderTargetView(Texture);
                View = device.CreateShaderResourceView(Texture);
            }

            public void Dispose()
            {
                View.Dispose();
                Target.Dispose();
                Texture.Dispose();
            }
        }

        /// <summary>A real frame, and how things moved since the one before it.</summary>
        private sealed class Frame : IDisposable
        {
            public readonly Picture Colour, Small, Movement, Still, Trust;
            public double Time;
            public bool KnowsStill; // its Still is about the frame before it, not left over from an old one

            public Frame(ID3D11Device device, int width, int height)
            {
                Colour = new Picture(device, Format.B8G8R8A8_UNorm, width, height);
                Small = new Picture(device, Format.R11G11B10_Float, width / 2, height / 2, true);
                Movement = new Picture(device, Format.R16G16B16A16_Float, width / 4, height / 4, true);
                Still = new Picture(device, Format.R8G8_UNorm, width, height);
                Trust = new Picture(device, Format.R8G8B8A8_UNorm, width / 4, height / 4, true);
            }

            public void Dispose()
            {
                Colour.Dispose();
                Small.Dispose();
                Movement.Dispose();
                Still.Dispose();
                Trust.Dispose();
            }
        }

        private const int Kept = 4;

        private readonly ID3D11Device _device;
        private readonly ID3D11DeviceContext _context;
        private readonly ID3D11VertexShader _vertex;
        private readonly ID3D11PixelShader _same, _half, _search, _refine, _calm, _pick, _edges, _still, _trust, _between;
        private readonly ID3D11ComputeShader _findCamera;
        private readonly ID3D11Texture2D _camera;
        private readonly ID3D11ShaderResourceView _cameraView;
        private readonly ID3D11UnorderedAccessView _cameraTarget;
        private readonly ID3D11SamplerState _smooth, _exact;
        private readonly ID3D11Buffer _constants;

        private readonly List<Frame> _frames = new(); // oldest first
        private readonly List<Frame> _spare = new();
        private Picture[] _steps = Array.Empty<Picture>();
        private Picture? _result, _rough, _lines;
        private int _width, _height;

        public FrameGenerator(ID3D11Device device, ID3D11DeviceContext context, string source)
        {
            _device = device;
            _context = context;
            _vertex = device.CreateVertexShader(Compiler.Compile(source, "VS", "Frames.hlsl", "vs_5_0").Span);
            _same = Load("Same");
            _half = Load("Half");
            _search = Load("Search");
            _refine = Load("Refine");
            _calm = Load("Calm");
            _pick = Load("Pick");
            _edges = Load("Edges");
            _still = Load("Still");
            _trust = Load("Trust");
            _between = Load("Between");
            _findCamera = device.CreateComputeShader(Compiler.Compile(source, "FindCamera", "Frames.hlsl", "cs_5_0").Span);
            _camera = device.CreateTexture2D(new Texture2DDescription(Format.R32G32B32A32_Float, 1, 1, 1, 1, BindFlags.UnorderedAccess | BindFlags.ShaderResource));
            _cameraView = device.CreateShaderResourceView(_camera);
            _cameraTarget = device.CreateUnorderedAccessView(_camera);
            _smooth = device.CreateSamplerState(new SamplerDescription(Filter.MinMagMipLinear, TextureAddressMode.Clamp, TextureAddressMode.Clamp, TextureAddressMode.Clamp));
            _exact = device.CreateSamplerState(new SamplerDescription(Filter.MinMagMipPoint, TextureAddressMode.Clamp, TextureAddressMode.Clamp, TextureAddressMode.Clamp));
            _constants = device.CreateBuffer(new BufferDescription(Marshal.SizeOf<Constants>(), BindFlags.ConstantBuffer));

            ID3D11PixelShader Load(string name) => device.CreatePixelShader(Compiler.Compile(source, name, "Frames.hlsl", "ps_5_0").Span);
        }

        /// <summary>Times of the oldest and newest frame it still has. Nothing to draw before there are two.</summary>
        public (double From, double To)? Range => _frames.Count < 2 ? null : (_frames[0].Time, _frames[^1].Time);

        /// <summary>Starts over, for when the next frame has nothing to do with the last one.</summary>
        public void Forget()
        {
            _spare.AddRange(_frames);
            _frames.Clear();
        }

        private void Resize(int width, int height)
        {
            if (width == _width && height == _height)
                return;

            Free();
            (_width, _height) = (width, height);

            for (int i = 0; i < Kept; i++)
                _spare.Add(new Frame(_device, width, height));

            // how movement is found: from big squares to small ones
            _steps = new[] { 32, 32, 16, 16, 8, 8 }.Select(size => new Picture(_device, Format.R16G16B16A16_Float, width / size, height / size)).ToArray();
            _result = new Picture(_device, Format.B8G8R8A8_UNorm, width, height);
            _lines = new Picture(_device, Format.R8G8_UNorm, width, height, true);
            _rough = new Picture(_device, Format.R16G16B16A16_Float, width / 4, height / 4);
        }

        /// <param name="left">Where the game starts inside the captured window, in pixels.</param>
        /// <param name="time">When it was on screen, in seconds.</param>
        public void Add(ID3D11Texture2D captured, int left, int top, int width, int height, double time)
        {
            Resize(width, height);

            if (_spare.Count == 0)
            {
                _spare.Add(_frames[0]);
                _frames.RemoveAt(0);
            }

            var frame = _spare[^1];
            _spare.RemoveAt(_spare.Count - 1);
            (frame.Time, frame.KnowsStill) = (time, false);

            _context.CopySubresourceRegion(frame.Colour.Texture, 0, 0, 0, 0, captured, 0, new Box(left, top, 0, left + width, top + height, 1));

            Begin();
            Pass(_half, frame.Small, 0, 0, frame.Colour);
            _context.GenerateMips(frame.Small.View);

            if (_frames.Count > 0)
                FindMovement(_frames[^1], frame);

            _frames.Add(frame);
        }

        private void FindMovement(Frame from, Frame to)
        {
            Pass(_search, _steps[0], 5, 0, from.Small, to.Small);
            Pass(_refine, _steps[1], 4, 0, from.Small, to.Small, _steps[0]);
            Pass(_refine, _steps[2], 3, 0, from.Small, to.Small, _steps[1]);
            Pass(_refine, _steps[3], 2, 0, from.Small, to.Small, _steps[2]);
            FindCamera(_steps[3]);
            PassWithCamera(_refine, _steps[4], 1, from.Small, to.Small, _steps[3]);
            Pass(_calm, _steps[5], 0, 0, null, null, _steps[4]);
            PassWithCamera(_pick, _rough!, 1, from.Small, to.Small, _steps[5]);
            Pass(_calm, to.Movement, 0, 0, null, null, _rough);
            _context.GenerateMips(to.Movement.View);
            Pass(_edges, _lines!, 0, 0, from.Colour, to.Colour);
            _context.GenerateMips(_lines!.View);
            Pass(_still, to.Still, 0, 0, _lines, from.KnowsStill ? from.Still : null);
            to.KnowsStill = true;
            Pass(_trust, to.Trust, 0, 0, from.Small, to.Small, to.Movement);
            _context.GenerateMips(to.Trust.View);
        }

        private void FindCamera(Picture movement)
        {
            Unbind();
            _context.OMSetRenderTargets((ID3D11RenderTargetView)null!);
            _context.CSSetShader(_findCamera);
            _context.CSSetConstantBuffer(0, _constants);
            _context.CSSetShaderResource(2, movement.View);
            _context.CSSetUnorderedAccessView(0, _cameraTarget);
            _context.Dispatch(1, 1, 1);
            _context.CSUnsetShaderResource(2);
            _context.CSUnsetUnorderedAccessView(0);
        }

        /// <summary>The picture at that moment. Only good until the next call. Null when there aren't two frames yet.</summary>
        public ID3D11ShaderResourceView? At(double time)
        {
            if (!Find(time, out var from, out var to, out float phase))
                return null;

            if (phase is 0 or 1)
                return (phase == 0 ? from : to).Colour.View;

            Between(from, to, phase, _result!.Target);
            return _result.View;
        }

        /// <summary>Draws the picture at that moment straight on a target of the same size, which saves copying it. False when there aren't two frames yet.</summary>
        public bool Draw(double time, ID3D11RenderTargetView target)
        {
            if (!Find(time, out var from, out var to, out float phase))
                return false;

            if (phase is 0 or 1)
                Show((phase == 0 ? from : to).Colour.View, target, _width, _height);
            else
                Between(from, to, phase, target);

            return true;
        }

        private bool Find(double time, out Frame from, out Frame to, out float phase)
        {
            (from, to, phase) = (null!, null!, 0);

            if (_frames.Count < 2)
                return false;

            int next = 1;

            while (next < _frames.Count - 1 && time > _frames[next].Time)
                next++;

            (from, to) = (_frames[next - 1], _frames[next]);
            phase = (float)Math.Clamp((time - from.Time) / Math.Max(to.Time - from.Time, 1e-6), 0, 1);
            phase = phase < .02f ? 0 : phase > .98f ? 1 : phase; // that close, it's the real one
            return true;
        }

        private void Between(Frame from, Frame to, float phase, ID3D11RenderTargetView target)
        {
            Begin();
            Pass(_between, target, _width, _height, 0, phase, null, new[] { from.Colour, to.Colour, to.Movement, to.Still, to.Trust });
        }

        /// <summary>Puts a picture on a render target as it is.</summary>
        public void Show(ID3D11ShaderResourceView picture, ID3D11RenderTargetView target, int width, int height)
        {
            Begin();
            Unbind();
            _context.OMSetRenderTargets(target);
            _context.RSSetViewport(0, 0, width, height);
            _context.PSSetShader(_same);
            _context.PSSetShaderResource(0, picture);
            _context.Draw(3, 0);
        }

        private void Begin()
        {
            _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            _context.VSSetShader(_vertex);
            _context.PSSetSampler(0, _smooth);
            _context.PSSetSampler(1, _exact);
            _context.PSSetConstantBuffer(0, _constants);
        }

        private void Unbind()
        {
            // a picture can't be read and drawn on at the same time
            for (int i = 0; i < 5; i++)
                _context.PSUnsetShaderResource(i);
        }

        private void PassWithCamera(ID3D11PixelShader shader, Picture target, float mip, params Picture?[] pictures) => Pass(shader, target, mip, 0, _cameraView, pictures);

        private void Pass(ID3D11PixelShader shader, Picture target, float mip, float phase, params Picture?[] pictures) => Pass(shader, target, mip, phase, null, pictures);

        private void Pass(ID3D11PixelShader shader, Picture target, float mip, float phase, ID3D11ShaderResourceView? camera, Picture?[] pictures) =>
            Pass(shader, target.Target, target.Width, target.Height, mip, phase, camera, pictures);

        private void Pass(ID3D11PixelShader shader, ID3D11RenderTargetView target, int width, int height, float mip, float phase, ID3D11ShaderResourceView? camera, Picture?[] pictures)
        {
            var constants = new Constants { PixelX = 1f / _width, PixelY = 1f / _height, CellX = 1f / width, CellY = 1f / height, Mip = mip, Phase = phase };
            _context.UpdateSubresource(constants, _constants);

            Unbind();
            _context.OMSetRenderTargets(target);
            _context.RSSetViewport(0, 0, width, height);
            _context.PSSetShader(shader);

            for (int i = 0; i < pictures.Length; i++)
                if (pictures[i] is Picture picture)
                    _context.PSSetShaderResource(i, picture.View);

            if (camera is not null)
                _context.PSSetShaderResource(3, camera);

            _context.Draw(3, 0);
        }

        private void Free()
        {
            Forget();
            _spare.ForEach(frame => frame.Dispose());
            _spare.Clear();

            foreach (var step in _steps)
                step.Dispose();

            _steps = Array.Empty<Picture>();
            _result?.Dispose();
            _result = null;
            _rough?.Dispose();
            _rough = null;
            _lines?.Dispose();
            _lines = null;
            (_width, _height) = (0, 0);
        }

        public void Dispose()
        {
            Free();

            foreach (var shader in new[] { _same, _half, _search, _refine, _calm, _pick, _edges, _still, _trust, _between })
                shader.Dispose();

            _findCamera.Dispose();
            _cameraTarget.Dispose();
            _cameraView.Dispose();
            _camera.Dispose();
            _constants.Dispose();
            _smooth.Dispose();
            _exact.Dispose();
            _vertex.Dispose();
        }
    }
}
