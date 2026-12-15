using System.Runtime.Serialization;
using FlowMatters.Source.Veneer.ExchangeObjects;

namespace FlowMatters.Source.WebServer.ExchangeObjects
{
    [DataContract]
    public class TimeSeriesEvent
    {
        [DataMember] public string Date;
        public double Value;

        // On the wire a non-finite value is null (see JsonNumbers).
        [DataMember(Name = "Value")]
        private double? ValueJson { get => JsonNumbers.ToJson(Value); set => Value = JsonNumbers.FromJson(value); }
    }
}