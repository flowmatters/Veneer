using System;
using TIME.DataTypes;

namespace FlowMatters.Source.Veneer.DomainActions
{
    /// <summary>
    /// The part of a recorded series that a time-series request names with <c>from</c>/<c>to</c>.
    /// Source's own <c>TimeSeries.extract</c> is tried first. It is not virtual, and on some stored
    /// run results it has been seen to throw for a valid window, which reached the client as WCF's
    /// generic HTML 400; when it throws, the window is copied by index instead.
    /// </summary>
    internal static class TimeSeriesWindow
    {
        /// <param name="onFallback">told why <c>extract</c> failed, before the index copy is made</param>
        /// <param name="extract">replaces Source's <c>extract</c>; for tests</param>
        internal static TimeSeries Extract(TimeSeries source, DateTime from, DateTime to,
            Action<Exception> onFallback = null,
            Func<TimeSeries, DateTime, DateTime, TimeSeries> extract = null)
        {
            try
            {
                return extract != null ? extract(source, from, to) : source.extract(from, to);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                onFallback?.Invoke(e);
                return ByIndex(source, from, to);
            }
        }

        /// <summary>
        /// A copy of <paramref name="source"/>'s values from <paramref name="from"/> to
        /// <paramref name="to"/> inclusive, clamped to the series, keeping its name, units and null
        /// value. Empty when the window does not overlap the series.
        /// </summary>
        internal static TimeSeries ByIndex(TimeSeries source, DateTime from, DateTime to)
        {
            var start = from < source.Start ? source.Start : from;
            var end = to > source.End ? source.End : to;

            DateTime first = start;
            var values = new double[0];
            if (source.Count > 0 && start <= end)
            {
                // itemForTime floors to the step at or before a time: the window's first step is the
                // first one at or after `from`, its last the last one at or before `to`.
                var i0 = source.itemForTime(start);
                if (source.timeForItem(i0) < start) i0++;
                var i1 = source.itemForTime(end);
                values = new double[Math.Max(0, i1 - i0 + 1)];
                for (var k = 0; k < values.Length; k++)
                    values[k] = source[i0 + k];
                if (values.Length > 0) first = source.timeForItem(i0);
            }

            var window = new TimeSeries(first, source.timeStep, values);
            window.name = source.name;
            window.units = source.units;
            window.NullValue = source.NullValue;
            return window;
        }
    }
}
