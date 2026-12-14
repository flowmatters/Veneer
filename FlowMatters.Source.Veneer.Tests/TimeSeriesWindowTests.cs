using System;
using FlowMatters.Source.Veneer.DomainActions;
using FlowMatters.Source.WebServer;
using NUnit.Framework;
using TIME.DataTypes;

namespace FlowMatters.Source.Veneer.Tests
{
    [TestFixture]
    public class TimeSeriesWindowTests
    {
        private static readonly DateTime Start = new DateTime(2000, 1, 1);

        private static TimeSeries Daily(params double[] values)
        {
            var ts = new TimeSeries(Start, TimeStep.Daily, values);
            ts.name = "Synthetic";
            ts.NullValue = -9999;
            return ts;
        }

        private static double[] ValuesOf(TimeSeries ts)
        {
            var values = new double[ts.Count];
            for (var i = 0; i < ts.Count; i++) values[i] = ts[i];
            return values;
        }

        [Test] public void ByIndex_CopiesTheWindow_WithItsStartAndTheSourcesIdentity()
        {
            var source = Daily(1, 2, 3, 4, 5);

            var window = TimeSeriesWindow.ByIndex(source, Start.AddDays(1), Start.AddDays(3));

            Assert.That(ValuesOf(window), Is.EqualTo(new double[] { 2, 3, 4 }));
            Assert.That(window.Start, Is.EqualTo(Start.AddDays(1)));
            Assert.That(window.End, Is.EqualTo(Start.AddDays(3)));
            Assert.That(window.name, Is.EqualTo("Synthetic"));
            Assert.That(window.NullValue, Is.EqualTo(-9999));
            Assert.That(window.units, Is.SameAs(source.units));
        }

        [Test] public void ByIndex_ClampsToTheSeries()
        {
            var source = Daily(1, 2, 3);

            var window = TimeSeriesWindow.ByIndex(source, Start.AddDays(-10), Start.AddDays(10));

            Assert.That(ValuesOf(window), Is.EqualTo(new double[] { 1, 2, 3 }));
            Assert.That(window.Start, Is.EqualTo(Start));
        }

        [Test] public void ByIndex_IsEmpty_ForAWindowOutsideTheSeries()
        {
            var source = Daily(1, 2, 3);

            var window = TimeSeriesWindow.ByIndex(source, Start.AddDays(20), Start.AddDays(30));

            Assert.That(window.Count, Is.EqualTo(0));
        }

        private static TimeSeries Of(DateTime start, TimeStep step, params double[] values) =>
            new TimeSeries(start, step, values);

        [Test] public void ByIndex_OnAMonthlySeries_TakesThePeriodsAPartialDateWindowNames()
        {
            var source = Of(new DateTime(2000, 1, 1), TimeStep.Monthly, 1, 2, 3, 4, 5, 6);

            var window = TimeSeriesWindow.ByIndex(source,
                SourceService.ParsePartialDate("2000-02", false).Value, SourceService.ParsePartialDate("2000-04", true).Value);

            Assert.That(ValuesOf(window), Is.EqualTo(new double[] { 2, 3, 4 }));
            Assert.That(window.Start, Is.EqualTo(new DateTime(2000, 2, 1)));
        }

        [Test] public void ByIndex_OnAnAnnualSeries_TakesTheYearsAPartialDateWindowNames()
        {
            var source = Of(new DateTime(2000, 1, 1), TimeStep.Annual, 1, 2, 3, 4, 5);

            var window = TimeSeriesWindow.ByIndex(source,
                SourceService.ParsePartialDate("2001", false).Value, SourceService.ParsePartialDate("2002", true).Value);

            Assert.That(ValuesOf(window), Is.EqualTo(new double[] { 2, 3 }));
            Assert.That(window.Start, Is.EqualTo(new DateTime(2001, 1, 1)));
        }

        [Test] public void ByIndex_StartsAtTheFirstStepAtOrAfterFrom_WhenFromFallsBetweenSteps()
        {
            var midnight = new DateTime(2000, 1, 1);
            var source = Of(midnight, TimeStep.Hourly, 1, 2, 3, 4, 5, 6);

            var window = TimeSeriesWindow.ByIndex(source, midnight.AddMinutes(30), midnight.AddHours(3));

            Assert.That(ValuesOf(window), Is.EqualTo(new double[] { 2, 3, 4 }));
            Assert.That(window.Start, Is.EqualTo(midnight.AddHours(1)));
        }

        [Test] public void AggregateTimeSeries_ReturnsAnEmptySeriesAsItIs()
        {
            var empty = TimeSeriesWindow.ByIndex(Daily(1, 2, 3), Start.AddDays(20), Start.AddDays(30));

            var aggregated = new SourceService().AggregateTimeSeries(empty, "annual", "sum");

            Assert.That(aggregated.Count, Is.EqualTo(0));
        }

        [Test] public void Extract_UsesSourcesExtract_WhenItWorks()
        {
            var source = Daily(1, 2, 3, 4);
            var marker = Daily(42);
            Exception reported = null;

            var window = TimeSeriesWindow.Extract(source, Start, Start.AddDays(1), e => reported = e,
                (ts, from, to) => marker);

            Assert.That(window, Is.SameAs(marker));
            Assert.That(reported, Is.Null);
        }

        [Test] public void Extract_FallsBackToIndexWindowing_AndReportsWhy_WhenExtractThrows()
        {
            var source = Daily(1, 2, 3, 4);
            Exception reported = null;

            var window = TimeSeriesWindow.Extract(source, Start.AddDays(1), Start.AddDays(2), e => reported = e,
                (ts, from, to) => throw new InvalidOperationException("stored results cannot be extracted"));

            Assert.That(ValuesOf(window), Is.EqualTo(new double[] { 2, 3 }));
            Assert.That(reported, Is.InstanceOf<InvalidOperationException>());
        }

        [Test] public void Extract_WithSourcesOwnExtract_MatchesIndexWindowing()
        {
            var source = Daily(1, 2, 3, 4, 5);

            var window = TimeSeriesWindow.Extract(source, Start.AddDays(1), Start.AddDays(3));
            var byIndex = TimeSeriesWindow.ByIndex(source, Start.AddDays(1), Start.AddDays(3));

            Assert.That(ValuesOf(window), Is.EqualTo(ValuesOf(byIndex)));
            Assert.That(window.Start, Is.EqualTo(byIndex.Start));
        }

        [TestCase("2000")]
        [TestCase("2000-02")]
        [TestCase("2000-02-29")]
        public void ParsePartialDate_AcceptsTheDocumentedForms(string text)
        {
            Assert.That(SourceService.ParsePartialDate(text, false), Is.Not.Null);
        }

        [TestCase("")]
        [TestCase("2000--01")]
        [TestCase("01/02/2000")]
        [TestCase("2000-13-01")]
        [TestCase("2001-02-29")]
        public void ParsePartialDate_RefusesAnythingElse_WithAnExceptionTheEndpointMapsTo400(string text)
        {
            var e = Assert.Catch((Action)(() => SourceService.ParsePartialDate(text, false)));
            Assert.That(SourceService.IsBadWindowDate(e), Is.True, e.GetType().Name);
        }
    }
}
