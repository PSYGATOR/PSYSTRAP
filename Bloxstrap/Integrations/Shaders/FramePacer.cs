namespace Bloxstrap.Integrations.Shaders
{
    /// <summary>
    /// PSYstrap: the timing of the frame generator. Windows only tells us which screen refresh a frame showed up in, so 60 FPS
    /// on a 144 Hz screen looks like it comes in turns of 14 and 21 ms. This evens that out, decides which moment to show on
    /// every refresh, and whether making frames is any use right now. All times in seconds.
    /// </summary>
    public sealed class FramePacer
    {
        private const double Pause = .25;      // no frame for this long: Roblox hangs for a moment
        private const double Gone = 2;         // and for this long: it's loading, so stop
        private const double SlowestRate = 14; // under this it would have to hold frames back too long

        private readonly Queue<double> _seen = new();
        private double _last, _frame, _late, _delay, _since, _between = 1 / 60d;

        /// <summary>Seconds between two screen refreshes.</summary>
        public double Refresh { get; set; } = 1 / 60d;

        /// <summary>Real frames a second, as far as they reach the screen.</summary>
        public double Rate => _seen.Count < 2 ? 0 : (_seen.Count - 1) / Math.Max(_last - _seen.Peek(), 1e-6);

        /// <summary>What Roblox makes going by the FPS counter, 0 if that doesn't work. Can be more than what reaches the screen.</summary>
        public double Counted { get; set; }

        /// <summary>What Roblox made while it wasn't working, so you can see what it costs. 0: don't know.</summary>
        public double Before { get; private set; }

        /// <summary>There's room for more frames, and enough real ones to work with.</summary>
        public bool Working { get; private set; }

        /// <summary>The frame that was just added comes after a hang, so there's nothing to draw between it and the last one.</summary>
        public bool AfterHang { get; private set; }

        /// <summary>How far behind the real thing it shows.</summary>
        public double Delay => _delay;

        /// <summary>Call for every real frame.</summary>
        /// <param name="shown">When it came on screen.</param>
        /// <param name="now">When we got it.</param>
        /// <returns>When it would have come with even timing.</returns>
        public double Add(double shown, double now)
        {
            AfterHang = shown - _last > Pause || shown < _last;

            if (AfterHang)
            {
                // the timing starts again, but it goes on making frames: stopping would show as a jump
                Working &= shown - _last < Gone && shown > _last;
                _seen.Clear();
                (_late, _delay) = (0, 0);
                _since = now;
            }

            _seen.Enqueue(shown);
            _last = shown;

            while (_seen.Count > 2 && shown - _seen.Peek() > .5)
                _seen.Dequeue();

            if (_seen.Count > 3)
                _between = 1 / Math.Max(Rate, 1);

            double between = _between; // right after a hang: what it was before
            double expected = _frame + between;

            // Mostly the real time: Roblox's own steps are uneven, and what moved in one fits that better than an even beat.
            // After a hitch it just starts from there again.
            _frame = _seen.Count < 3 || Math.Abs(shown - expected) > Math.Max(between, Refresh) * 1.3 ? Math.Max(shown, _frame + 1e-4) : expected + (shown - expected) * .5;

            // a frame has to be here before the one before it was shown completely
            _late = Math.Max(now - _frame, _late - between * .04);
            double delay = between + Math.Clamp(_late, 0, .05);
            _delay = _delay == 0 ? delay : _delay + (delay - _delay) * (delay > _delay ? .3 : .04);

            Decide(now);
            return _frame;
        }

        /// <summary>The moment to show on the refresh at this time.</summary>
        public double Moment(double now)
        {
            if (now - _last > Gone)
                Working = false;

            return now - _delay;
        }

        private void Decide(double now)
        {
            if (_seen.Count < 6)
                return;

            double full = Math.Max(Rate, Counted) * Refresh; // 1: every refresh has a real frame
            if (!Working && Counted > 0)
                Before = Before == 0 ? Counted : Before + (Counted - Before) * .02;

            bool working = full < (Working ? .9 : .8) && Rate > (Working ? SlowestRate - 2 : SlowestRate);

            if (working == Working)
            {
                _since = now;
                return;
            }

            // a short dip isn't worth it: it takes some of the graphics card too, so that would make a fast game slower
            if (now - _since < (working ? 2 : .7))
                return;

            Working = working;
            _since = now;
            App.Logger.WriteLine("FramePacer", $"{(working ? "Making" : "Not making")} frames: Roblox shows {Rate:0} a second on a {1 / Refresh:0} Hz screen");
        }
    }
}
