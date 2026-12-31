using System.Numerics;

namespace Bloxstrap.Integrations.Shaders
{
    /// <summary>
    /// PSYstrap: works out which colours are the ground and the sky, and where the horizon is, from a tiny copy of the
    /// picture. Reflective and RTX need that. It remembers what it saw and only changes its mind gradually: guessing
    /// from scratch every frame makes reflections flicker.
    /// </summary>
    public sealed class SceneGuess
    {
        public const int Width = 96, Height = 54;
        private const int Colours = 8;

        private struct Shade { public Vector3 Colour; public float Weight; }

        private sealed class Group { public Vector3 Sum; public int Count, Low; public uint Spread; public Vector3 Colour => Sum / Count; }

        private readonly Vector3[] _picture = new Vector3[Width * Height];
        private readonly bool[] _ground = new bool[Width * Height];
        private readonly List<Shade> _floors = new(), _skies = new();
        private float _horizon, _sky;
        private bool _night;
        private Vector3 _low, _high, _tint;
        private float _tintLeft;
        private Vector2 _sun = NoSun;
        private float _sunny, _brightness;

        // without a sun in the picture, the light comes from somewhere above it
        private static readonly Vector2 NoSun = new(.78f, -.3f);

        /// <summary>For the shader: 8 ground colours and 8 sky colours (w: how sure), then the sky low down (w: horizon) and high up (w: is there any), then the sun (x, y, can you see it) and how bright the picture is.</summary>
        public Vector4[] Values { get; } = new Vector4[Colours * 2 + 3];

        public bool Ready { get; private set; }

        public void Forget()
        {
            _floors.Clear();
            _skies.Clear();
            _tintLeft = 0;
            Ready = false;
        }

        /// <param name="data">Width x Height pixels, blue first.</param>
        /// <param name="passed">Seconds since the last one.</param>
        public unsafe void Update(byte* data, int pitch, float passed)
        {
            for (int y = 0; y < Height; y++)
                for (int x = 0; x < Width; x++)
                {
                    byte* pixel = data + y * pitch + x * 4;
                    _picture[y * Width + x] = new Vector3(pixel[2], pixel[1], pixel[0]) / 255;
                }

            // a black night sky, or it would pass for a dark floor
            int black = 0;

            for (int i = 4 * Width; i < 10 * Width; i++)
                black += Black(_picture[i]) ? 1 : 0;

            _night = black > Width * (_night ? 1.2f : 1.7f);

            FindGround(passed);
            float horizon = GroundLine();
            FindSun(passed);
            FindSky(ref horizon, passed);

            if (horizon < .13f)
                horizon = -.25f; // looking down: it's somewhere above the screen

            _horizon = Ready ? _horizon + (horizon - _horizon) * Math.Min(1, passed * 22) : horizon;
            Ready = true;

            for (int i = 0; i < Colours; i++)
            {
                Values[i] = i < _floors.Count ? new Vector4(_floors[i].Colour, _floors[i].Weight) : default;
                Values[Colours + i] = i < _skies.Count ? new Vector4(_skies[i].Colour, _skies[i].Weight) : default;
            }

            Values[Colours * 2] = new Vector4(Vector3.Lerp(new Vector3(.46f, .52f, .58f), _low, _sky), _horizon);
            Values[Colours * 2 + 1] = new Vector4(Vector3.Lerp(new Vector3(.42f, .50f, .60f), _high, _sky), _sky);
            Values[Colours * 2 + 2] = new Vector4(_sun, _sunny, _brightness);
        }

        /// <summary>How different two colours are. The same colour in a bit more or less light hardly counts. Same as in Looks.hlsl.</summary>
        private static float Apart(Vector3 a, Vector3 b)
        {
            float light = Math.Clamp((Vector3.Dot(a, b) + .0004f) / (Vector3.Dot(b, b) + .0004f), .72f, 1.35f);
            return (a - b * light).Length() * 1.9f + Math.Abs(light - 1) * .22f;
        }

        private static void Add(List<Group> groups, Vector3 colour, int x, bool low, float reach)
        {
            Group? best = null;

            foreach (var group in groups)
            {
                float apart = Apart(colour, group.Colour);

                if (apart < reach)
                    (best, reach) = (group, apart);
            }

            if (best is null)
            {
                if (groups.Count >= 40)
                    return;

                groups.Add(best = new Group());
            }

            best.Sum += colour;
            best.Count++;
            best.Low += low ? 1 : 0;
            best.Spread |= 1u << (x * 8 / Width);
        }

        /// <summary>Moves what's remembered towards what was just seen.</summary>
        private void Remember(List<Shade> known, IEnumerable<Vector3> seen, float passed)
        {
            var left = seen.ToList();

            for (int i = known.Count - 1; i >= 0; i--)
            {
                var shade = known[i];
                int match = left.FindIndex(colour => Apart(colour, shade.Colour) < .06f);

                if (match >= 0)
                {
                    shade.Colour = Vector3.Lerp(shade.Colour, left[match], Math.Min(1, passed * 8));
                    shade.Weight = Math.Min(1, shade.Weight + passed / .15f);
                    left.RemoveAt(match);
                }
                else
                    shade.Weight -= passed / .7f;

                if (shade.Weight <= 0)
                    known.RemoveAt(i);
                else
                    known[i] = shade;
            }

            foreach (var colour in left)
            {
                if (known.Count >= Colours)
                    break;

                known.Add(new Shade { Colour = colour, Weight = Ready ? .02f : 1 });
            }
        }

        private void FindGround(float passed)
        {
            // the lower part of the screen, without the middle (that's you) and the hotbar
            const int from = (int)(Height * .58), to = (int)(Height * .88), bottom = (int)(Height * .98);
            var groups = new List<Group>();
            int area = 0, lowArea = 0;

            for (int y = from; y < bottom; y++)
                for (int x = 0; x < Width; x++)
                {
                    if (x > Width * .39 && x < Width * .61)
                        continue;

                    if (_night && Black(_picture[y * Width + x]))
                        continue;

                    if (y < to)
                    {
                        Add(groups, _picture[y * Width + x], x, false, .07f);
                        area++;
                    }
                    else if (y > to + 1)
                    {
                        var near = groups.Where(group => Apart(_picture[y * Width + x], group.Colour) < .09f).MinBy(group => Apart(_picture[y * Width + x], group.Colour));
                        lowArea++;

                        if (near is not null)
                            near.Low++;
                    }
                }

            // Ground is wide and goes on to the bottom of the screen. Players aren't wide, and a wall ends where the ground starts.
            var good = groups.Where(group => group.Count > area * .035 && BitOperations.PopCount(group.Spread) >= 3).OrderByDescending(group => group.Count).ToList();
            var sure = good.Where(group => group.Low > lowArea * .04).ToList();

            if (sure.Count == 0 && good.Count > 0 && good[0].Count > area * .3)
                sure.Add(good[0]); // the bottom of the screen is covered by something, but this can't be much else

            Remember(_floors, good.Where(group => sure.Contains(group) || sure.Any(other => Apart(group.Colour, other.Colour) < .13f)).Take(Colours).Select(group => group.Colour), passed);

            for (int i = 0; i < _picture.Length; i++)
                _ground[i] = !(_night && Black(_picture[i])) && _floors.Any(shade => Apart(_picture[i], shade.Colour) + (1 - shade.Weight) * .2f < .11f);
        }

        /// <summary>A small spot that's a lot brighter than the sky around it. Clouds are bright too, but bigger or not alone.</summary>
        private void FindSun(float passed)
        {
            float total = 0;

            foreach (var colour in _picture)
                total += Light(colour);

            _brightness = Ready ? _brightness + (total / _picture.Length - _brightness) * Math.Min(1, passed * 1.5f) : total / _picture.Length;

            var sum = Vector2.Zero;
            int count = 0, left = Width, right = 0, first = Height, last = 0;
            float sky = 0;
            const int rows = Height * 6 / 10;

            for (int y = 3; y < rows; y++)
                for (int x = 0; x < Width * 8 / 10; x++) // the player list is on the right
                {
                    float light = Light(_picture[y * Width + x]);
                    sky += Math.Min(light, .9f);

                    if (light < .95f)
                        continue;

                    sum += new Vector2(x, y);
                    count++;
                    (left, right, first, last) = (Math.Min(left, x), Math.Max(right, x), Math.Min(first, y), Math.Max(last, y));
                }

            bool found = count >= 3 && right - left < 12 && last - first < 12 && count > (right - left + 1) * (last - first + 1) * .45f
                && sky / ((rows - 3) * (Width * 8 / 10)) < .72f && _sky > .5f;
            _sunny = Ready ? Math.Clamp(_sunny + (found ? passed : -passed) / .5f, 0, 1) : found ? 1 : 0;

            var target = found ? (sum / count + new Vector2(.5f)) / new Vector2(Width, Height) : NoSun;
            _sun = Ready ? Vector2.Lerp(_sun, target, Math.Min(1, passed * (found ? 14 : 3))) : target;
        }

        /// <summary>The highest row where a good part of the picture is still ground. 0 is the top.</summary>
        private float GroundLine()
        {
            int line = Height, empty = 0, above = 0;

            for (int i = 4 * Width; i < 10 * Width; i++)
                above += _ground[i] ? 1 : 0;

            // Ground colours above a big gap, like the top of a wall, don't count. With the same colour all over the top
            // of the screen it's either a ceiling or you're looking down, and then a small gap is enough.
            bool roof = above > Width * 3;

            for (int y = Height - 2; y >= 0 && empty < (roof ? 5 : 9); y--)
            {
                int count = 0;

                for (int x = 0; x < Width; x++)
                    count += _ground[y * Width + x] ? 1 : 0;

                if (count > Width * .28)
                    line = y;

                empty = count < Width * (roof ? .15 : .1) && line < Height ? empty + 1 : 0;
            }

            return (float)line / Height;
        }

        private void FindSky(ref float horizon, float passed)
        {
            const int top = 5; // under Roblox's own buttons
            var ends = new List<int>();
            var groups = new List<Group>();

            FindTint(passed);

            // With a black or strongly coloured sky, something pale at the top is a statue or a sign and not the sky.
            int plain = 0;

            for (int x = 1; x < Width - 1; x += 2)
                plain += Plain(_picture[(top + 1) * Width + x]) ? 1 : 0;

            bool only = plain >= 8;

            for (int x = 1; x < Width - 1; x += 2)
            {
                // sky goes down from the top without any hard edges, except for clouds
                int y = top;

                while (y < Height * .75 && !_ground[y * Width + x] && (Cloudy(_picture[y * Width + x]) || _night && Black(_picture[y * Width + x])
                    || (_picture[y * Width + x] - _picture[(y - 1) * Width + x]).Length() < .1f && (_picture[y * Width + x] - _picture[y * Width + x - 1]).Length() < .1f))
                    y++;

                var middle = _picture[(top + y) / 2 * Width + x];
                bool tinted = Tinted(middle);

                if (only && !Plain(middle))
                    continue;

                if (y - top < (tinted ? 3 : 6) || y >= Height * .75)
                    continue; // nothing, or something pale that goes all the way down

                if (!tinted && !(_night && Black(middle)) && !Fades(_picture[top * Width + x], _picture[(y - 2) * Width + x]) && Light(middle) < .45f && middle.Z < middle.X + .04f)
                    continue; // more like a wall

                ends.Add(y);

                for (int row = top; row < y - 1; row++)
                    Add(groups, _picture[row * Width + x], x, false, .08f);
            }

            bool found = ends.Count >= 4;
            int gaps = found ? BetweenHouses(top, groups) : 0;
            int area = groups.Sum(group => group.Count);
            Remember(_skies, found ? groups.Where(group => group.Count > area * .02).OrderByDescending(group => group.Count).Take(Colours).Select(group => group.Colour) : Enumerable.Empty<Vector3>(), passed);
            _sky = Ready ? Math.Clamp(_sky + (found ? passed : -passed) / .3f, 0, 1) : found ? 1 : 0;

            if (!found)
                return;

            // Where the sky ends is a better horizon: walls can have the same colour as the ground.
            ends.Sort();
            int line = 0;

            // It ends in a flat line there. Next to a pale pole or a slope it ends somewhere else in every column.
            for (int i = ends.Count - 1; i >= 3 && line == 0; i--)
                if (ends[i] - ends[i - 3] <= 1)
                    line = ends[i];

            if (line == 0)
                line = ends[ends.Count / 2];

            line = Math.Max(line, gaps);

            horizon = Math.Max(horizon, (float)line / Height);

            Vector3 low = default, high = default;
            int lows = 0, highs = 0;

            for (int x = 1; x < Width - 1; x += 2)
                for (int y = top; y < line - 1; y++)
                {
                    var colour = _picture[y * Width + x];

                    if (_ground[y * Width + x] || !_skies.Any(shade => Apart(colour, shade.Colour) < .1f))
                        continue;

                    if (y > line - 7) { low += colour; lows++; }
                    if (y < top + 8) { high += colour; highs++; }
                }

            if (lows == 0 || highs == 0)
                return;

            float speed = Ready && _low != default ? Math.Min(1, passed * 5) : 1;
            _low = Vector3.Lerp(_low, low / lows, speed);
            _high = Vector3.Lerp(_high, high / highs, speed);
        }

        /// <summary>
        /// Some games have a green, red or orange sky. Houses often hide most of it, so once it's clear what colour it is,
        /// that's remembered for a while. It's strong, touches the top and gets lighter further down.
        /// </summary>
        private void FindTint(float passed)
        {
            const int top = 5;
            var sum = Vector3.Zero;
            int columns = 0;

            _tintLeft -= passed;

            for (int x = 1; x < Width - 1; x += 2)
            {
                var first = _picture[top * Width + x];
                int y = top + 1;

                if (!Strong(first))
                    continue;

                while (y < Height * .6 && SameTint(first, _picture[y * Width + x]) && !_ground[y * Width + x]
                    && (_picture[y * Width + x] - _picture[(y - 1) * Width + x]).Length() < .1f)
                    y++;

                if (y - top >= 5 && Light(_picture[(y - 2) * Width + x]) > Light(first) * (1 + .03f * (y - top)))
                {
                    sum += Vector3.Normalize(first);
                    columns++;
                }
            }

            if (columns < 4)
                return;

            _tint = Vector3.Normalize(sum);
            _tintLeft = 20;
        }

        /// <summary>The lowest row where a sky with a strong colour or a black one still shows between houses. Adds the colours it has there.</summary>
        private int BetweenHouses(int top, List<Group> groups)
        {
            int line = 0;

            if (_tintLeft <= 0 && !_night)
                return line;

            for (int y = top; y < Height * (_night ? .46 : .6); y++)
            {
                int count = 0, black = 0;

                for (int x = 0; x < Width; x++)
                    if (!_ground[y * Width + x] && Tinted(_picture[y * Width + x]))
                    {
                        Add(groups, _picture[y * Width + x], x, false, .08f);
                        count++;
                    }

                for (int x = 0; _night && x < Width; x++)
                    black += Black(_picture[y * Width + x]) ? 1 : 0;

                // dark windows and trees are black too, so that takes more of it
                if (count >= 4 || black >= 12)
                    line = y + 1;
                else if (line > 0 && y > line + 3)
                    break;
            }

            return line;
        }

        private bool Tinted(Vector3 colour) => _tintLeft > 0 && Strong(colour) && SameTint(_tint, colour);

        private bool Plain(Vector3 colour) => _night && Black(colour) || Tinted(colour);

        private static bool Strong(Vector3 colour)
        {
            float most = Math.Max(colour.X, Math.Max(colour.Y, colour.Z));
            return most > .08f && Math.Min(colour.X, Math.Min(colour.Y, colour.Z)) < most * .4f;
        }

        private static bool SameTint(Vector3 a, Vector3 b) => Vector3.Dot(a, b) > .985f * a.Length() * b.Length();

        /// <summary>White, grey or pink like a cloud, or blue.</summary>
        private static bool Cloudy(Vector3 colour) => colour.Z > colour.X + .08f || Light(colour) > .55f && colour.Z > colour.X * .8f;

        /// <summary>The same colour but a lot lighter further down: a coloured night sky does that, a wall or ceiling doesn't.</summary>
        private static bool Fades(Vector3 high, Vector3 low) => Light(low) > Light(high) * 1.45f + .02f && Vector3.Dot(high, low) > .97f * high.Length() * low.Length();

        private static bool Black(Vector3 colour) => Light(colour) < .045f;

        private static float Light(Vector3 colour) => Vector3.Dot(colour, new Vector3(.299f, .587f, .114f));
    }
}
