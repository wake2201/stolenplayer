// 0.1.10: fixed-rate schedule for state streams. "Next send = this frame + interval" adds the rest of a frame to every interval (20 Hz became
// 18.3 Hz at 60 and 110 fps, 15 Hz at 30 fps). The next slot is counted from the planned time instead. Late by a whole interval or more (stall,
// or nothing to send for a while): the plan starts again at this frame, missed slots are dropped, never sent late. Two sends are never closer
// than a quarter of the interval, so a late send is not followed by an almost equal one. Pure (tests/V0110Tests.Rate.cs).
using System;

namespace TS2MP.Shared
{
    public static class SendSchedule
    {
        // The slot after a send at `now` that was planned for `planned`.
        public static double Next(double planned, double now, double interval)
        {
            double next = planned + interval;
            return next <= now ? now + interval : Math.Max(next, now + interval * 0.25);
        }
    }
}
