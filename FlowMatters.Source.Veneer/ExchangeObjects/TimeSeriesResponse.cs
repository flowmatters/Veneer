using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.Serialization;
using System.Text;
using System.Threading.Tasks;
using FlowMatters.Source.WebServer.ExchangeObjects;
using IronPython.Modules;
using RiverSystem.Reporting;
using TIME.DataTypes;

namespace FlowMatters.Source.Veneer.ExchangeObjects
{
    [DataContract]
    [KnownType(typeof(TimeSeriesReponseMeta))]
    [KnownType(typeof(SlimTimeSeries))]
    [KnownType(typeof(SimpleTimeSeries))]
    [KnownType(typeof(MultipleTimeSeries))]
    public class TimeSeriesResponse : VeneerResponse
    {
        public DateTime AsDate(string text)
        {
            return DateTime.Parse(text, CultureInfo.InvariantCulture.DateTimeFormat);
        }
    }

    [DataContract]
    [KnownType(typeof(TimeSeriesFullSummary))]
    [KnownType(typeof(SlimTimeSeries))]
    [KnownType(typeof(SimpleTimeSeries))]
    public class TimeSeriesReponseMeta : TimeSeriesResponse
    {
        public TimeSeriesReponseMeta()
        {
            
        }

        /// <param name="includeStats">false leaves Min/Max/Mean/Sum uncomputed, written as null</param>
        public TimeSeriesReponseMeta(TimeSeries source, bool includeStats = true)
        {
            if (source == null)
            {
                Name = "No Data";
                return;
            }

            Name = source.name;
            Units = source.units.ShortName;
            NoDataValue = source.NullValue;
            if (includeStats)
            {
                Min = source.Min;
                Max = source.Max;
                Mean = source.average();
                Sum = source.total();
            }
            else
            {
                // Not computed (?stats=false). NaN goes out as null; see JsonNumbers.
                Min = Max = Mean = Sum = double.NaN;
            }
            StartDate = source.Start.ToString(CultureInfo.InvariantCulture);
            EndDate = source.End.ToString(CultureInfo.InvariantCulture);
            TimeStep = source.timeStep.Name;
            refTimeSeries = source;
        }

        public TimeSeriesReponseMeta(TimeSeriesReponseMeta source)
        {
            Name = source.Name;
            Units = source.Units;
            NoDataValue = source.NoDataValue;
            Min = source.Min;
            Max = source.Max;
            Mean = source.Mean;
            Sum = source.Sum;
            StartDate = source.StartDate;
            EndDate = source.EndDate;
            TimeStep = source.TimeStep;
            refTimeSeries = source.refTimeSeries;
        }

        [DataMember]
        public string Name;

        [DataMember]
        public string Units;

        [DataMember]
        public string StartDate, EndDate;

        public double NoDataValue;

        public double Min, Max, Mean, Sum;

        // On the wire a non-finite number is null (see JsonNumbers). The fields stay double.
        [DataMember(Name = "NoDataValue")]
        private double? NoDataValueJson { get => JsonNumbers.ToJson(NoDataValue); set => NoDataValue = JsonNumbers.FromJson(value); }

        [DataMember(Name = "Min")]
        private double? MinJson { get => JsonNumbers.ToJson(Min); set => Min = JsonNumbers.FromJson(value); }

        [DataMember(Name = "Max")]
        private double? MaxJson { get => JsonNumbers.ToJson(Max); set => Max = JsonNumbers.FromJson(value); }

        [DataMember(Name = "Mean")]
        private double? MeanJson { get => JsonNumbers.ToJson(Mean); set => Mean = JsonNumbers.FromJson(value); }

        [DataMember(Name = "Sum")]
        private double? SumJson { get => JsonNumbers.ToJson(Sum); set => Sum = JsonNumbers.FromJson(value); }

        [DataMember]
        public string TimeStep;

        private TimeSeries refTimeSeries;

        public string DateForTimeStep(int i)
        {
            return refTimeSeries.timeForItem(i).ToString(CultureInfo.InvariantCulture);
        }
    }

    [DataContract]
    [KnownType(typeof (SlimTimeSeries))]
    public class TimeSeriesFullSummary : TimeSeriesReponseMeta
    {
        [DataMember]
        public int RunNumber;

        [DataMember]
        public string SingleURL;

        [DataMember]
        public string NetworkElement;

        [DataMember]
        public string RecordingElement;

        [DataMember]
        public string RecordingVariable;

        [DataMember]
        public string FunctionalUnit;

        public TimeSeriesFullSummary(TimeSeriesLink link, TimeSeries source, bool includeStats = true)
            : base(source, includeStats)
        {
            RunNumber = link.RunNumber;
            SingleURL = link.TimeSeriesUrl;
            NetworkElement = link.NetworkElement;
            RecordingElement = link.RecordingElement;
            RecordingVariable = link.RecordingVariable;
            FunctionalUnit = link.FunctionalUnit;
        }

        public TimeSeriesFullSummary(TimeSeriesReponseMeta source) : base(source)
        {
            if (source is TimeSeriesFullSummary)
            {
                var full = source as TimeSeriesFullSummary;
                RunNumber = full.RunNumber;
                SingleURL = full.SingleURL;
                NetworkElement = full.NetworkElement;
                RecordingElement = full.RecordingElement;
                RecordingVariable = full.RecordingVariable;
                FunctionalUnit = full.FunctionalUnit;
            }
        }
    }

}
