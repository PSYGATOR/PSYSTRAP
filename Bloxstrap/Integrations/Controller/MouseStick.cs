namespace Bloxstrap.Integrations.Controller
{
    /// <summary>
    /// PSYstrap: turns mouse movement into a camera stick. A mouse says how far to turn, a stick says how fast, so this holds the
    /// stick just long enough to turn as far as the mouse would have. Add comes from RawMouse, Next from the controller thread.
    /// </summary>
    public sealed class MouseStick
    {
        // Measured in Roblox: a pixel of raw mouse is half a degree, a full stick is 240 degrees a second. Roblox always sets its
        // controller sensitivity back to 1 when it starts, so it can't go any faster.
        private const float FullStick = 480;

        // Seconds of turning it may be behind the mouse. Just enough for small quick movements: with more, the camera keeps going
        // after a big one has stopped, and that feels a lot worse than turning a bit less.
        private const float Longest = .025f;

        private readonly object _lock = new();
        private readonly List<(double Time, float X, float Y)> _moves = new();
        private float _x, _y; // pixels that still have to be turned
        private double _last;

        public bool Moving { get; private set; }

        public static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

        /// <param name="correction">Not a new movement, the last one was a bit more or less than this knew.</param>
        public void Add(float x, float y, bool correction = false)
        {
            lock (_lock)
            {
                // the other way now, so forget what's left
                _x = _x * x < 0 && !correction ? x : _x + x;
                _y = _y * y < 0 && !correction ? y : _y + y;
            }
        }

        public void Clear()
        {
            lock (_lock)
            {
                _moves.Clear();
                (_x, _y) = (0, 0);
                Moving = false;
            }
        }

        /// <param name="speed">1 turns as much as the mouse normally does.</param>
        /// <param name="frame">Seconds between two of Roblox's frames.</param>
        /// <returns>The stick, -1 to 1. Up is plus.</returns>
        public (float X, float Y) Next(double now, float speed, float frame)
        {
            // Roblox looks at the stick once a frame. Every movement fades in and out again over a bit more than two frames, so it
            // turns the same amount no matter when Roblox looks. Shorter than that and small movements come out random.
            float half = Math.Clamp(frame * 1.2f + .005f, .009f, .045f);
            float full = FullStick / Math.Max(speed, .1f); // pixels a second at full stick

            lock (_lock)
            {
                // when it starts moving, the time since the last call was spent standing still
                float most = full * (Moving ? (float)Math.Clamp(now - _last, .001, .03) : .002f);
                _last = now;

                var step = (X: Take(ref _x, most, full), Y: Take(ref _y, most, full));

                if (step != (0, 0))
                    _moves.Add((now, step.X, step.Y));

                _moves.RemoveAll(move => now - move.Time >= half * 2);

                float x = 0, y = 0;

                foreach (var move in _moves)
                {
                    float part = (1 - Math.Abs((float)(now - move.Time) - half) / half) / half;
                    x += move.X * part;
                    y += move.Y * part;
                }

                Moving = _moves.Count > 0 || _x != 0 || _y != 0;
                return (Stick(x / full), -Stick(y / full));
            }
        }

        private static float Take(ref float left, float most, float full)
        {
            left = Math.Clamp(left, -full * Longest, full * Longest);
            float taken = Math.Clamp(left, -most, most);
            left -= taken;
            return taken;
        }

        /// <summary>
        /// Roblox ignores the first tenth of a stick and turns slower than the stick says, more so near the middle. This is that
        /// the other way around.
        /// </summary>
        private static float Stick(float turn) =>
            turn == 0 ? 0 : Math.Sign(turn) * (.1f + .9f * MathF.Log(1 + Math.Min(Math.Abs(turn), 1) * (MathF.Exp(2) - 1)) / 2);
    }
}
