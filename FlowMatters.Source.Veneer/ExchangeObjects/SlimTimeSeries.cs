using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using System.Text;
using System.Threading.Tasks;
using FlowMatters.Source.WebServer.ExchangeObjects;
using RiverSystem.Controls.Converters;
using TIME.DataTypes;

namespace FlowMatters.Source.Veneer.ExchangeObjects
{
    [DataContract]
    public class SlimTimeSeries : TimeSeriesFullSummary
    {
        public SlimTimeSeries(TimeSeriesLink link, TimeSeries source, bool includeStats = true)
            : base(link, source, includeStats)
        {
            Values = source.ToArray();
        }

        public SlimTimeSeries(TimeSeriesReponseMeta source) : base(source)
        {
            if (source is SlimTimeSeries)
            {
                var slim = source as SlimTimeSeries;
                Values = (double[]) slim.Values.Clone();
            } else if (source is SimpleTimeSeries)
            {
                var simple = source as SimpleTimeSeries;
                Values = simple.Events.Select(evt => evt.Value).ToArray();
            }
        }

        public double[] Values;

        // On the wire a non-finite value is null (see JsonNumbers). The copy is made per series,
        // as the serializer reaches it.
        [DataMember(Name = "Values")]
        private double?[] ValuesJson { get => JsonNumbers.ToJson(Values); set => Values = JsonNumbers.FromJson(value); }
    }
}
