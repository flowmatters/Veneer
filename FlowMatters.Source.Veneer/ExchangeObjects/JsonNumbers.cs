namespace FlowMatters.Source.Veneer.ExchangeObjects
{
    /// <summary>
    /// How a time series number is written to, and read from, JSON. DataContractJsonSerializer
    /// writes a non-finite double as the bare token <c>INF</c>, <c>-INF</c> or <c>NaN</c>, which
    /// is not JSON, so strict parsers reject the whole response. From protocol 20261214 a
    /// non-finite number is written as <c>null</c>, and a <c>null</c> sent in is read as NaN.
    /// Finite numbers, including a series' NoDataValue, are unchanged.
    /// </summary>
    internal static class JsonNumbers
    {
        internal static double? ToJson(double value)
        {
            return double.IsNaN(value) || double.IsInfinity(value) ? (double?)null : value;
        }

        internal static double FromJson(double? value)
        {
            return value ?? double.NaN;
        }

        internal static double?[] ToJson(double[] values)
        {
            if (values == null) return null;
            var result = new double?[values.Length];
            for (var i = 0; i < values.Length; i++) result[i] = ToJson(values[i]);
            return result;
        }

        internal static double[] FromJson(double?[] values)
        {
            if (values == null) return null;
            var result = new double[values.Length];
            for (var i = 0; i < values.Length; i++) result[i] = FromJson(values[i]);
            return result;
        }
    }
}
