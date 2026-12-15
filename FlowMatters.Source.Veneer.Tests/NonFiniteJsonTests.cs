using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using FlowMatters.Source.Veneer.ExchangeObjects;
using FlowMatters.Source.WebServer.ExchangeObjects;
using NUnit.Framework;
using TIME.DataTypes;

namespace FlowMatters.Source.Veneer.Tests
{
    /// <summary>
    /// Time series replies are written by the default DataContractJsonSerializer, which writes a
    /// non-finite double as a bare INF, -INF or NaN token. These tests pin that such numbers go out
    /// as null, that finite numbers (NoDataValue included) are unchanged, and that request bodies
    /// still read plain numbers.
    /// </summary>
    [TestFixture]
    public class NonFiniteJsonTests
    {
        private static readonly DateTime Start = new DateTime(2000, 1, 1);
        private static readonly Regex NonJsonToken = new Regex(@"-?\bINF\b|\bNaN\b|Infinity");

        private static string Serialize<T>(T value)
        {
            var serializer = new DataContractJsonSerializer(typeof(T));
            using (var stream = new MemoryStream())
            {
                serializer.WriteObject(stream, value);
                return Encoding.UTF8.GetString(stream.ToArray());
            }
        }

        private static T Deserialize<T>(string json)
        {
            var serializer = new DataContractJsonSerializer(typeof(T));
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                return (T)serializer.ReadObject(stream);
        }

        private static TimeSeries Daily(params double[] values)
        {
            var ts = new TimeSeries(Start, TimeStep.Daily, values);
            ts.name = "Synthetic";
            ts.NullValue = -9999;
            return ts;
        }

        private static TimeSeriesLink Link(string variable)
        {
            return new TimeSeriesLink
            {
                RunNumber = 1,
                TimeSeriesName = variable,
                TimeSeriesUrl = "/runs/1/location/NodeA/element/Flow/variable/" + variable,
                NetworkElement = "NodeA",
                RecordingElement = "Flow",
                RecordingVariable = variable
            };
        }

        private static void AssertIsJson(string json)
        {
            Assert.That(NonJsonToken.IsMatch(json), Is.False, json);
        }

        /// <summary>The member is written with exactly this value (not just a prefix of it).</summary>
        private static void AssertMember(string json, string member, string value)
        {
            Assert.That(Regex.IsMatch(json, "\"" + member + "\":" + Regex.Escape(value) + "[,}]"), Is.True,
                member + " should be " + value + " in " + json);
        }

        [Test] public void AllPositiveInfinity_SlimSeries_WritesNullValuesAndStats()
        {
            var inf = double.PositiveInfinity;
            var json = Serialize(new SlimTimeSeries(Link("V"), Daily(inf, inf, inf)));

            AssertIsJson(json);
            AddonAssert.Contains(json, "\"Values\":[null,null,null]");
            AssertMember(json, "Max", "null");
            AssertMember(json, "Mean", "null");
            AssertMember(json, "Sum", "null");
            AssertMember(json, "NoDataValue", "-9999");
        }

        [Test] public void AllPositiveInfinity_MinIsSourcesFiniteStartingValue_AndIsWrittenAsANumber()
        {
            var inf = double.PositiveInfinity;
            var slim = new SlimTimeSeries(Link("V"), Daily(inf, inf, inf));

            // TIME's Min starts from double.MaxValue and finds nothing smaller, so it is finite and
            // goes out as a number, not null. Pinned so a change in either is noticed.
            Assert.That(slim.Min, Is.EqualTo(double.MaxValue));
            Assert.That(Serialize(slim).Contains("\"Min\":null"), Is.False);
        }

        [Test] public void AllNaN_SimpleSeries_WritesNullEventValuesAndStats()
        {
            var json = Serialize(new SimpleTimeSeries(Daily(double.NaN, double.NaN)));

            AssertIsJson(json);
            Assert.That(Regex.Matches(json, "\"Value\":null").Count, Is.EqualTo(2), json);
            AssertMember(json, "Min", "null");
            AssertMember(json, "Max", "null");
            AssertMember(json, "Mean", "null");
            AssertMember(json, "Sum", "null");
        }

        [Test] public void MixedSeries_KeepsFiniteValuesAndNoDataValue_AndNullsTheRest()
        {
            var ts = Daily(1.5, double.PositiveInfinity, -9999, double.NegativeInfinity, double.NaN, 2);

            var slim = Serialize(new SlimTimeSeries(Link("V"), ts));
            var simple = Serialize(new SimpleTimeSeries(ts));

            AssertIsJson(slim);
            AssertIsJson(simple);
            AddonAssert.Contains(slim, "\"Values\":[1.5,null,-9999,null,null,2]");
            Assert.That(Regex.Matches(simple, "\"Value\":(null|[-0-9.]+)").Cast<Match>().Select(m => m.Groups[1].Value),
                Is.EqualTo(new[] { "1.5", "null", "-9999", "null", "null", "2" }), simple);
        }

        [Test] public void HeadersListing_WritesNullStats_AndNoValues()
        {
            var inf = double.PositiveInfinity;
            var listing = new MultipleTimeSeries(new[]
            {
                Tuple.Create(Link("Infinite"), Daily(inf, inf)),
                Tuple.Create(Link("Finite"), Daily(1, 3))
            }, includeValues: false);

            var json = Serialize(listing);

            AssertIsJson(json);
            Assert.That(json.Contains("\"Values\""), Is.False, json);
            // Each entry is a flat object, so [^{}]* stays inside one series.
            Assert.That(Regex.IsMatch(json, "\"Max\":null,[^{}]*\"RecordingVariable\":\"Infinite\""), Is.True, json);
            Assert.That(Regex.IsMatch(json,
                "\"Max\":3,\"Mean\":2,\"Min\":1,[^{}]*\"Sum\":4,[^{}]*\"RecordingVariable\":\"Finite\""), Is.True, json);
        }

        [Test] public void FiniteSeries_WireShapeIsUnchanged()
        {
            var json = Serialize(new TimeSeriesEvent { Date = "2000-01-01", Value = 1.5 });

            Assert.That(json, Is.EqualTo("{\"Date\":\"2000-01-01\",\"Value\":1.5}"));
        }

        [Test] public void SlimSeries_KeepsItsMemberNamesAndOrder()
        {
            var json = Serialize(new SlimTimeSeries(Link("V"), Daily(1, 2)));

            var names = Regex.Matches(json, "\"(\\w+)\":").Cast<Match>().Select(m => m.Groups[1].Value);

            Assert.That(names, Is.EqualTo(new[]
            {
                "EndDate", "Max", "Mean", "Min", "Name", "NoDataValue", "StartDate", "Sum", "TimeStep", "Units",
                "FunctionalUnit", "NetworkElement", "RecordingElement", "RecordingVariable", "RunNumber", "SingleURL",
                "Values"
            }), json);
        }

        [Test] public void RequestBody_ReadsPlainNumbers_AndReadsNullAsNaN()
        {
            var body = Deserialize<SimpleTimeSeries>(
                "{\"Name\":\"Synthetic\",\"NoDataValue\":-9999,\"Min\":1.5,\"Max\":2,\"Mean\":1.75,\"Sum\":3.5," +
                "\"StartDate\":\"01/01/2000 00:00:00\",\"EndDate\":\"01/03/2000 00:00:00\",\"TimeStep\":\"Daily\"," +
                "\"Events\":[{\"Date\":\"01/01/2000 00:00:00\",\"Value\":1.5}," +
                "{\"Date\":\"01/02/2000 00:00:00\",\"Value\":2}," +
                "{\"Date\":\"01/03/2000 00:00:00\",\"Value\":null}]}");

            Assert.That(body.Events.Select(e => e.Value).Take(2), Is.EqualTo(new[] { 1.5, 2 }));
            Assert.That(double.IsNaN(body.Events[2].Value), Is.True);
            Assert.That(body.NoDataValue, Is.EqualTo(-9999));
            Assert.That(new[] { body.Min, body.Max, body.Mean, body.Sum }, Is.EqualTo(new[] { 1.5, 2, 1.75, 3.5 }));
        }

        // Only ever filled by the deserializer.
#pragma warning disable 0649
        [DataContract]
        private class PlainDoubleEvent
        {
            [DataMember] public string Date;
            [DataMember] public double Value;
        }
#pragma warning restore 0649

        private static string Outcome(Func<double> read)
        {
            try { return read().ToString("R", CultureInfo.InvariantCulture); }
            catch (Exception) { return "rejected"; }
        }

        // Clients may send the serializer's own tokens back (Python's json.dumps writes NaN and
        // Infinity), so a value is read exactly as the double field it replaces read it.
        [TestCase("NaN")]
        [TestCase("INF")]
        [TestCase("-INF")]
        [TestCase("Infinity")]
        [TestCase("-Infinity")]
        [TestCase("1e400")]
        [TestCase("\"1.5\"")]
        public void RequestBody_ReadsNonJsonTokensAsThePlainDoubleDid(string token)
        {
            var json = "{\"Date\":\"2000-01-01\",\"Value\":" + token + "}";

            Assert.That(Outcome(() => Deserialize<TimeSeriesEvent>(json).Value),
                Is.EqualTo(Outcome(() => Deserialize<PlainDoubleEvent>(json).Value)));
        }

        [Test] public void RequestBody_WithoutStats_LeavesThemAtZero()
        {
            var body = Deserialize<SimpleTimeSeries>("{\"Events\":[{\"Date\":\"01/01/2000 00:00:00\",\"Value\":4}]}");

            Assert.That(body.Events.Single().Value, Is.EqualTo(4));
            Assert.That(new[] { body.Min, body.Max, body.Mean, body.Sum, body.NoDataValue }, Is.All.EqualTo(0));
        }

        [Test] public void SlimValues_RoundTripFiniteNumbers_AndNullAsNaN()
        {
            var slim = new SlimTimeSeries(Link("V"), Daily(1.5, double.NegativeInfinity, 2));

            var back = Deserialize<SlimTimeSeries>(Serialize(slim));

            Assert.That(back.Values[0], Is.EqualTo(1.5));
            Assert.That(double.IsNaN(back.Values[1]), Is.True);
            Assert.That(back.Values[2], Is.EqualTo(2));
        }

        [TestCase(double.PositiveInfinity)]
        [TestCase(double.NegativeInfinity)]
        [TestCase(double.NaN)]
        public void JsonNumbers_MapsNonFiniteToNull(double value)
        {
            Assert.That(JsonNumbers.ToJson(value), Is.Null);
        }

        [TestCase(0.0)]
        [TestCase(-9999.0)]
        [TestCase(double.MaxValue)]
        [TestCase(double.Epsilon)]
        public void JsonNumbers_KeepsFiniteNumbers(double value)
        {
            Assert.That(JsonNumbers.ToJson(value), Is.EqualTo(value));
        }
    }
}
