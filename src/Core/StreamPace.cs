using System;
using System.Globalization;

namespace KerbalNews
{
    /// <summary>
    /// How often the livestream picture is redrawn. Every stream frame is one more drawing of the whole scene from the
    /// broadcast camera, so the rate is paid for in game frame time. The picture used to be drawn 3 times a second; it now
    /// aims for 6, and gives some of that back when a frame is expensive: the extra frames may never take more than
    /// <see cref="ExtraMsPerSecond"/> of each second (3% of the game's time, under one frame a second at 30).
    /// </summary>
    public class StreamPace
    {
        public const double BaseFps = 3, TopFps = 6;
        /// <summary>The most main-thread time, in ms per second, that the frames above <see cref="BaseFps"/> may take.</summary>
        public const double ExtraMsPerSecond = 30;

        double cost;        // smoothed ms per stream frame; 0 until measured
        int seen;
        int winFrames;
        double winMs, winStart = -1;

        /// <summary>Smoothed cost of one stream frame in ms (0 before anything was measured).</summary>
        public double CostMs { get { return cost; } }

        public double Fps
        {
            get
            {
                if (cost <= 0) return TopFps;
                return Math.Max(BaseFps, Math.Min(TopFps, BaseFps + ExtraMsPerSecond / cost));
            }
        }

        /// <summary>Records what drawing one stream frame cost.</summary>
        public void Drew(double ms, double now)
        {
            if (double.IsNaN(ms) || ms < 0) return;
            if (winStart < 0) winStart = now;
            winFrames++;
            winMs += ms;
            // The first frames on a new scene build cameras and warm shaders up; they say nothing about the steady cost.
            if (++seen <= 3) return;
            // One hitch (a cut to a new camera, a garbage collection) must not halve the rate: a frame counts for at most
            // three times the going cost, so only a cost that stays high moves the average far.
            ms = Math.Min(ms, cost > 0 ? cost * 3 : 250);
            cost = cost <= 0 ? ms : cost + (ms - cost) * 0.1;
        }

        /// <summary>When the frame after the one due at <paramref name="due"/> should be drawn. Frames are kept on an even
        /// beat instead of "now plus a gap", which loses up to a game frame every time and ran the old 3 a second nearer 2.7.</summary>
        public double Next(double due, double now)
        {
            double gap = 1.0 / Fps;
            double next = due + gap;
            return next <= now ? now + gap : next;
        }

        /// <summary>A line for the log about the frames since the last report, or null when it is not yet time.</summary>
        public string Report(double now, double every = 60)
        {
            if (winStart < 0 || now - winStart < every || winFrames == 0) return null;
            double secs = now - winStart;
            string s = string.Format(CultureInfo.InvariantCulture,
                "{0:0.0} frames a second, {1:0.0} ms a frame, {2:0.0}% of the game's time (aiming for {3:0.0} a second)",
                winFrames / secs, winMs / winFrames, winMs / (secs * 10), Fps);
            winFrames = 0; winMs = 0; winStart = now;
            return s;
        }

        /// <summary>The same numbers at any moment, for the self-test.</summary>
        public string Summary
        {
            get
            {
                return string.Format(CultureInfo.InvariantCulture, "aiming for {0:0.0} frames a second, {1:0.0} ms a frame over {2} frames", Fps, cost, seen);
            }
        }
    }
}
