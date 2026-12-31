using System.Runtime.InteropServices;

using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Bloxstrap.Integrations.Shaders
{
    /// <summary>
    /// PSYstrap: draws one of the shader looks. Only knows about pictures: gets a texture, fills a render target.
    /// Not thread safe, use it on the thread that made it.
    /// </summary>
    public sealed class LookRenderer : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Constants { public float PixelX, PixelY, OriginX, OriginY, ScaleX, ScaleY, Time, Pad; }

        private readonly ID3D11Device _device;
        private readonly ID3D11DeviceContext _context;
        private readonly string _source;
        private readonly ID3D11VertexShader _vertex;
        private readonly ID3D11SamplerState _sampler, _exact;
        private readonly ID3D11Buffer _constants;
        private readonly Dictionary<string, ID3D11PixelShader> _shaders = new();

        // two small pictures the extra passes go back and forth between
        private readonly ID3D11Texture2D?[] _small = new ID3D11Texture2D?[2];
        private readonly ID3D11RenderTargetView?[] _smallTarget = new ID3D11RenderTargetView?[2];
        private readonly ID3D11ShaderResourceView?[] _smallView = new ID3D11ShaderResourceView?[2];
        private int _width, _height;

        // even smaller ones for looks with light: where it glows, what colour the light around is, one for in between, and light rays
        private readonly ID3D11Texture2D?[] _light = new ID3D11Texture2D?[4];
        private readonly ID3D11RenderTargetView?[] _lightTarget = new ID3D11RenderTargetView?[4];
        private readonly ID3D11ShaderResourceView?[] _lightView = new ID3D11ShaderResourceView?[4];

        // a tiny copy of the picture for SceneGuess, and one it can read
        private readonly SceneGuess _guess = new();
        private readonly ID3D11Buffer _guessed;
        private ID3D11Texture2D? _tiny, _tinyCopy;
        private ID3D11RenderTargetView? _tinyTarget;
        private bool _reading;
        private float _guessTime;

        public LookRenderer(ID3D11Device device, ID3D11DeviceContext context, string source)
        {
            _device = device;
            _context = context;
            _source = source;
            _vertex = device.CreateVertexShader(Compiler.Compile(source, "VS", "Looks.hlsl", "vs_5_0").Span);
            _sampler = device.CreateSamplerState(new SamplerDescription(Filter.MinMagMipLinear, TextureAddressMode.Clamp, TextureAddressMode.Clamp, TextureAddressMode.Clamp));
            _exact = device.CreateSamplerState(new SamplerDescription(Filter.MinMagMipPoint, TextureAddressMode.Clamp, TextureAddressMode.Clamp, TextureAddressMode.Clamp));
            _constants = device.CreateBuffer(new BufferDescription(Marshal.SizeOf<Constants>(), BindFlags.ConstantBuffer));
            _guessed = device.CreateBuffer(new BufferDescription(_guess.Values.Length * 16, BindFlags.ConstantBuffer));
        }

        /// <summary>The small passes a look needs before the real one, first to last.</summary>
        private static string[] ExtraPasses(ShaderLook look) => look switch
        {
            ShaderLook.Cinema => new[] { "Bright", "BlurAcross", "BlurDown" },
            ShaderLook.Reflective => new[] { "Ground", "Clean", "Foot", "Contact", "Settle" },
            _ => Array.Empty<string>()
        };

        /// <summary>Looks that need to know where the ground and the sky are.</summary>
        private static bool NeedsGuess(ShaderLook look) => look is ShaderLook.Reflective or ShaderLook.Rtx;

        private static bool NeedsLight(ShaderLook look) => look is ShaderLook.Rtx;

        /// <summary>From is one of the light pictures, or -1 for the game itself.</summary>
        private static readonly (string Name, int From, int To)[] LightPasses =
        {
            ("Glow", -1, 0), ("NearAcross", 0, 1), ("NearDown", 1, 0), ("SpreadAcross", 0, 1), ("SpreadDown", 1, 0),
            ("Around", -1, 1), ("NearAcross", 1, 2), ("NearDown", 2, 1), ("FarAcross", 1, 2), ("FarDown", 2, 1),
            ("Shine", -1, 3), ("RaysFar", 3, 2), ("RaysNear", 2, 3)
        };

        private ID3D11PixelShader Shader(string name)
        {
            if (!_shaders.TryGetValue(name, out var shader))
                _shaders[name] = shader = _device.CreatePixelShader(Compiler.Compile(_source, name, "Looks.hlsl", "ps_5_0").Span);

            return shader;
        }

        /// <summary>Compiles everything a look needs, so the first frame isn't late.</summary>
        public void Prepare(ShaderLook look)
        {
            foreach (string pass in ExtraPasses(look))
                Shader(pass);

            Shader(look.ToString());

            if (NeedsGuess(look))
                Shader("Tiny");

            if (NeedsLight(look))
                foreach (var pass in LightPasses)
                    Shader(pass.Name);
        }

        private void Resize(int width, int height)
        {
            if (width == _width && height == _height)
                return;

            FreeSmall();

            for (int i = 0; i < 2; i++)
                (_small[i], _smallTarget[i], _smallView[i]) = Make(4);

            for (int i = 0; i < 4; i++)
                (_light[i], _lightTarget[i], _lightView[i]) = Make(8);

            (ID3D11Texture2D, ID3D11RenderTargetView, ID3D11ShaderResourceView) Make(int smaller)
            {
                var texture = _device.CreateTexture2D(new Texture2DDescription(Format.R16G16B16A16_Float, Math.Max(1, width / smaller), Math.Max(1, height / smaller), 1, 1, BindFlags.RenderTarget | BindFlags.ShaderResource));
                return (texture, _device.CreateRenderTargetView(texture), _device.CreateShaderResourceView(texture));
            }

            (_width, _height) = (width, height);
        }

        /// <param name="source">The captured window.</param>
        /// <param name="origin">Top left of the game inside it, 0 to 1.</param>
        /// <param name="scale">How much of it the game is, 0 to 1.</param>
        public void Draw(ShaderLook look, ID3D11ShaderResourceView source, ID3D11RenderTargetView target, int width, int height,
            (float X, float Y) origin, (float X, float Y) scale, float time)
        {
            var constants = new Constants { PixelX = 1f / width, PixelY = 1f / height, OriginX = origin.X, OriginY = origin.Y, ScaleX = scale.X, ScaleY = scale.Y, Time = time };
            _context.UpdateSubresource(constants, _constants);
            _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            _context.VSSetShader(_vertex);
            _context.PSSetSampler(0, _sampler);
            _context.PSSetSampler(1, _exact);
            _context.PSSetConstantBuffer(0, _constants);

            if (NeedsGuess(look))
            {
                _context.PSSetConstantBuffer(1, _guessed);
                Guess(source, time);
            }

            var passes = ExtraPasses(look);
            ID3D11ShaderResourceView? helper = null;

            if (passes.Length > 0 || NeedsLight(look))
                Resize(width, height);

            for (int i = 0; i < passes.Length; i++)
            {
                Pass(passes[i], helper ?? source, null, _smallTarget[i % 2]!, Math.Max(1, width / 4), Math.Max(1, height / 4));
                helper = _smallView[i % 2];
            }

            if (NeedsLight(look))
            {
                _context.PSUnsetShaderResource(2);
                _context.PSUnsetShaderResource(3);
                _context.PSUnsetShaderResource(4);

                foreach (var (name, from, to) in LightPasses)
                    Pass(name, from < 0 ? source : _lightView[from]!, null, _lightTarget[to]!, Math.Max(1, width / 8), Math.Max(1, height / 8));

                // the last one is still being drawn on, and then it can't be read
                _context.OMSetRenderTargets(target);
                _context.PSSetShaderResource(2, _lightView[0]!);
                _context.PSSetShaderResource(3, _lightView[1]!);
                _context.PSSetShaderResource(4, _lightView[3]!);
            }

            Pass(look.ToString(), source, helper, target, width, height);
        }

        /// <summary>
        /// Reading a picture back from the graphics card right away would make it wait, so this uses the one from a frame
        /// or two ago. Only the very first one is waited for.
        /// </summary>
        private unsafe void Guess(ID3D11ShaderResourceView source, float time)
        {
            if (_tiny is null)
            {
                _tiny = _device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, SceneGuess.Width, SceneGuess.Height, 1, 1, BindFlags.RenderTarget));
                _tinyTarget = _device.CreateRenderTargetView(_tiny);
                _tinyCopy = _device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, SceneGuess.Width, SceneGuess.Height, 1, 1, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read));
            }

            if (Math.Abs(time - _guessTime) > 1 && !_reading)
                _guess.Forget(); // it was off for a while

            if (!_reading)
                Copy();

            if (_context.Map(_tinyCopy!, 0, MapMode.Read, _guess.Ready ? Vortice.Direct3D11.MapFlags.DoNotWait : Vortice.Direct3D11.MapFlags.None, out MappedSubresource picture).Failure)
                return;

            try { _guess.Update((byte*)picture.DataPointer, (int)picture.RowPitch, time > _guessTime ? Math.Min(time - _guessTime, .1f) : 1 / 60f); }
            finally { _context.Unmap(_tinyCopy!, 0); }

            _guessTime = time;
            _context.UpdateSubresource(_guess.Values, _guessed);
            Copy();

            void Copy()
            {
                Pass("Tiny", source, null, _tinyTarget!, SceneGuess.Width, SceneGuess.Height);
                _context.CopyResource(_tinyCopy!, _tiny!);
                _reading = true;
            }
        }

        private void Pass(string name, ID3D11ShaderResourceView picture, ID3D11ShaderResourceView? helper, ID3D11RenderTargetView target, int width, int height)
        {
            // a picture can't be read and drawn on at the same time
            _context.PSUnsetShaderResource(0);
            _context.PSUnsetShaderResource(1);

            _context.OMSetRenderTargets(target);
            _context.RSSetViewport(0, 0, width, height);
            _context.PSSetShader(Shader(name));
            _context.PSSetShaderResource(0, picture);

            if (helper is not null)
                _context.PSSetShaderResource(1, helper);

            _context.Draw(3, 0);
        }

        private void FreeSmall()
        {
            for (int i = 0; i < 2; i++)
            {
                _smallView[i]?.Dispose();
                _smallTarget[i]?.Dispose();
                _small[i]?.Dispose();
            }

            for (int i = 0; i < 4; i++)
            {
                _lightView[i]?.Dispose();
                _lightTarget[i]?.Dispose();
                _light[i]?.Dispose();
            }

            (_width, _height) = (0, 0);
        }

        public void Dispose()
        {
            FreeSmall();

            foreach (var shader in _shaders.Values)
                shader.Dispose();

            _tinyTarget?.Dispose();
            _tiny?.Dispose();
            _tinyCopy?.Dispose();
            _guessed.Dispose();
            _constants.Dispose();
            _sampler.Dispose();
            _exact.Dispose();
            _vertex.Dispose();
        }
    }
}
