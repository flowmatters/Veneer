using System;
using System.IO;
using System.Net;
using System.Linq;
using System.ServiceModel.Web;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using FlowMatters.Source.Veneer.ExchangeObjects;
using FlowMatters.Source.WebServer;
using FlowMatters.Source.WebServer.ExchangeObjects;
using NUnit.Framework;
using TIME.DataTypes;

namespace FlowMatters.Source.Veneer.Tests
{
    /// <summary>
    /// ?stats=false leaves Min/Max/Mean/Sum out of a time series reply: they are written as null and
    /// not computed. Every other member, NoDataValue and the locator and date-axis fields included,
    /// is unchanged.
    /// </summary>
    [TestFixture]
    public class HeadersStatsTests
    {
        private static readonly DateTime Start = new DateTime(2000, 1, 1);

        private static string Serialize<T>(T value)
        {
            var serializer = new DataContractJsonSerializer(typeof(T));
            using (var stream = new MemoryStream())
            {
                serializer.WriteObject(stream, value);
                return Encoding.UTF8.GetString(stream.ToArray());
            }
        }

        private static TimeSeries Daily(params double[] values)
        {
            var ts = new TimeSeries(Start, TimeStep.Daily, values);
            ts.name = "Synthetic";
            ts.NullValue = -9999;
            return ts;
        }

        private static Tuple<TimeSeriesLink, TimeSeries> Entry(string variable, TimeSeries ts)
        {
            return Tuple.Create(new TimeSeriesLink
            {
                RunNumber = 1,
                TimeSeriesName = variable,
                TimeSeriesUrl = "/runs/1/location/NodeA/element/Flow/variable/" + variable,
                NetworkElement = "NodeA",
                RecordingElement = "Flow",
                RecordingVariable = variable
            }, ts);
        }

        private static string[] MemberNames(string json)
        {
            return Regex.Matches(json, "\"(\\w+)\":").Cast<Match>().Select(m => m.Groups[1].Value).ToArray();
        }

        private static void AssertMember(string json, string member, string value)
        {
            Assert.That(Regex.IsMatch(json, "\"" + member + "\":" + Regex.Escape(value) + "[,}]"), Is.True,
                member + " should be " + value + " in " + json);
        }

        [TestCase(null, true)]
        [TestCase("true", true)]
        [TestCase("TRUE", true)]
        [TestCase("false", false)]
        [TestCase("False", false)]
        [TestCase("FALSE", false)]
        public void TryParseStats_AcceptsAbsentTrueAndFalse_InAnyCase(string stats, bool expected)
        {
            bool includeStats;

            Assert.That(SourceService.TryParseStats(stats, out includeStats), Is.True);
            Assert.That(includeStats, Is.EqualTo(expected));
        }

        [TestCase("")]
        [TestCase("0")]
        [TestCase("no")]
        [TestCase("off")]
        [TestCase("falsey")]
        [TestCase(" false")]
        public void TryParseStats_RefusesAnythingElse(string stats)
        {
            bool includeStats;

            Assert.That(SourceService.TryParseStats(stats, out includeStats), Is.False);
        }

        private static HttpStatusCode? FaultStatus(Action request)
        {
            try
            {
                request();
                return null;
            }
            catch (WebFaultException<SimulationFault> e)
            {
                return e.StatusCode;
            }
        }

        // The stats value is checked before anything touches the model (no scenario is loaded here),
        // so a bad value is a 400 however expensive the request would have been.
        [Test] public void BadStatsValue_IsA400_BeforeAnyMatching()
        {
            var service = new SourceService();

            Assert.That(FaultStatus(() => service.GetTimeSeries(
                "1", "NodeA", "Flow", "A", null, null, null, "headers", null, null, "bogus")),
                Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(FaultStatus(() => service.GetAggregatedTimeSeries(
                "1", "NodeA", "Flow", "A", "annual", null, null, null, null, "bogus")),
                Is.EqualTo(HttpStatusCode.BadRequest));
        }

        [Test] public void HeadersWithoutStats_WritesNullStats_AndKeepsEveryOtherMember()
        {
            var src = new[] { Entry("A", Daily(1, 3)), Entry("B", Daily(2, 4, 6)) };

            var without = Serialize(new MultipleTimeSeries(src, includeValues: false, includeStats: false));
            var with = Serialize(new MultipleTimeSeries(src, includeValues: false));

            Assert.That(MemberNames(without), Is.EqualTo(MemberNames(with)));
            Assert.That(Regex.Matches(without, "\"(Min|Max|Mean|Sum)\":null[,}]").Count, Is.EqualTo(8), without);
            AssertMember(without, "NoDataValue", "-9999");
            AssertMember(without, "TimeStep", "\"Daily\"");
            AssertMember(without, "RecordingVariable", "\"B\"");
            Assert.That(Regex.Matches(without, "\"StartDate\":\"[^\"]+\"").Count, Is.EqualTo(2), without);
            Assert.That(Regex.Matches(without, "\"EndDate\":\"[^\"]+\"").Count, Is.EqualTo(2), without);
            Assert.That(without.Contains("\"Values\""), Is.False, without);
            // Without the switch, the same series carry their stats.
            AssertMember(with, "Max", "6");
        }

        [Test] public void FullAndSingleSeries_WithoutStats_KeepTheirValues()
        {
            var ts = Daily(1.5, 2.5);

            var slim = Serialize(new SlimTimeSeries(Entry("A", ts).Item1, ts, includeStats: false));
            var simple = Serialize(new SimpleTimeSeries(ts, includeStats: false));

            AddonAssert.Contains(slim, "\"Values\":[1.5,2.5]");
            AssertMember(slim, "Sum", "null");
            Assert.That(Regex.Matches(simple, "\"Value\":(1\\.5|2\\.5)[,}]").Count, Is.EqualTo(2), simple);
            AssertMember(simple, "Mean", "null");
        }

        [Test] public void StatsAreOnByDefault()
        {
            var json = Serialize(new SimpleTimeSeries(Daily(1, 3)));

            AssertMember(json, "Min", "1");
            AssertMember(json, "Max", "3");
            AssertMember(json, "Mean", "2");
            AssertMember(json, "Sum", "4");
        }
    }
}
