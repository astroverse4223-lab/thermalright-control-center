using System.Globalization;
using TCC.Core.Sensors;

namespace TCC.Core.Tests;

public class MetricCatalogTests
{
    public MetricCatalogTests() => CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

    [Fact]
    public void EveryMetricId_HasMetadata()
    {
        foreach (var id in Enum.GetValues<MetricId>())
        {
            var info = MetricCatalog.Get(id);
            Assert.Equal(id, info.Id);
            Assert.False(string.IsNullOrWhiteSpace(info.Name));
            Assert.False(string.IsNullOrWhiteSpace(info.ShortName));
            Assert.True(info.Max > info.Min, $"{id} has an empty range");
        }
        Assert.Equal(Enum.GetValues<MetricId>().Length, MetricCatalog.All.Count);
    }

    [Theory]
    [InlineData(MetricId.CpuTemperature, true, false, "--°C")]
    [InlineData(MetricId.CpuTemperature, true, true, "--°F")]
    [InlineData(MetricId.CpuTemperature, false, false, "--")]
    [InlineData(MetricId.CpuLoad, true, false, "--%")]
    [InlineData(MetricId.CpuClock, true, false, "-- MHz")]
    [InlineData(MetricId.CpuFan, true, false, "-- RPM")]
    [InlineData(MetricId.Uptime, true, false, "--")]
    public void Format_Null_RendersDashes(MetricId id, bool unit, bool fahrenheit, string expected)
    {
        Assert.Equal(expected, MetricCatalog.Format(id, null, unit, fahrenheit));
        Assert.Equal(expected, MetricCatalog.Format(id, double.NaN, unit, fahrenheit));
    }

    [Theory]
    [InlineData(MetricId.CpuTemperature, 42.2, "42°C")]
    [InlineData(MetricId.GpuTemperature, 71.8, "72°C")]
    [InlineData(MetricId.CpuLoad, 45, "45%")]
    [InlineData(MetricId.CpuClock, 3600, "3600 MHz")]
    [InlineData(MetricId.GpuPower, 220.4, "220 W")]
    [InlineData(MetricId.RamUsed, 16000, "16000 MB")]
    [InlineData(MetricId.PumpFan, 2700, "2700 RPM")]
    public void Format_AppendsUnits(MetricId id, double value, string expected) =>
        Assert.Equal(expected, MetricCatalog.Format(id, value));

    [Fact]
    public void Format_Fahrenheit_ConvertsOnlyTemperatures()
    {
        Assert.Equal("212°F", MetricCatalog.Format(MetricId.CpuTemperature, 100, fahrenheit: true));
        Assert.Equal("32°F", MetricCatalog.Format(MetricId.GpuTemperature, 0, fahrenheit: true));
        Assert.Equal("-40°F", MetricCatalog.Format(MetricId.StorageTemperature, -40, fahrenheit: true));
        Assert.Equal("50%", MetricCatalog.Format(MetricId.CpuLoad, 50, fahrenheit: true));
        Assert.Equal(98.6, MetricCatalog.Convert(MetricId.CpuTemperature, 37, true), 6);
        Assert.Equal(37, MetricCatalog.Convert(MetricId.CpuTemperature, 37, false));
        Assert.Equal(1500, MetricCatalog.Convert(MetricId.CpuFan, 1500, true));
    }

    [Fact]
    public void Format_DecimalsAndUnitSwitch()
    {
        Assert.Equal("42.6°C", MetricCatalog.Format(MetricId.CpuTemperature, 42.56, decimals: 1));
        Assert.Equal("42.56", MetricCatalog.Format(MetricId.CpuTemperature, 42.56, includeUnit: false, decimals: 2));
        Assert.Equal("3600", MetricCatalog.Format(MetricId.CpuClock, 3600, includeUnit: false));
    }

    [Theory]
    [InlineData(0, "00:00")]
    [InlineData(59, "00:00")]
    [InlineData(3900, "01:05")]
    [InlineData(86399, "23:59")]
    [InlineData(93780, "1d 02:03")]
    public void Format_Duration_TreatsValueAsSeconds(double seconds, string expected) =>
        Assert.Equal(expected, MetricCatalog.Format(MetricId.Uptime, seconds));

    [Theory]
    [InlineData(MetricUnit.Celsius, false, "°C")]
    [InlineData(MetricUnit.Celsius, true, "°F")]
    [InlineData(MetricUnit.Percent, true, "%")]
    [InlineData(MetricUnit.Megahertz, false, "MHz")]
    [InlineData(MetricUnit.Watts, false, "W")]
    [InlineData(MetricUnit.Megabytes, false, "MB")]
    [InlineData(MetricUnit.Rpm, false, "RPM")]
    [InlineData(MetricUnit.Duration, false, "")]
    public void UnitSuffix(MetricUnit unit, bool fahrenheit, string expected) =>
        Assert.Equal(expected, MetricCatalog.UnitSuffix(unit, fahrenheit));
}

public class MetricHistoryTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private static HardwareSnapshot Snap(int second, params (MetricId Id, double Value)[] values) => new()
    {
        Timestamp = T0.AddSeconds(second),
        Metrics = values.ToDictionary(v => v.Id, v => v.Value),
    };

    [Fact]
    public void KeepsOnlyTheNewestCapacityValues()
    {
        var h = new MetricHistory(3);
        for (var i = 1; i <= 5; i++) h.Add(Snap(i, (MetricId.CpuLoad, i * 10)));
        Assert.Equal(3, h.Capacity);
        Assert.Equal([30d, 40d, 50d], h.Get(MetricId.CpuLoad));
    }

    [Fact]
    public void Clear_AlsoForgetsTheLastTimestamp()
    {
        var h = new MetricHistory(10);
        h.Add(Snap(1, (MetricId.CpuLoad, 1)));
        h.Clear();
        h.Add(Snap(1, (MetricId.CpuLoad, 2)));   // same timestamp as before the clear: must be recorded
        Assert.Equal([2d], h.Get(MetricId.CpuLoad));
    }

    [Fact]
    public void IgnoresASnapshotWithTheSameTimestamp()
    {
        var h = new MetricHistory(10);
        h.Add(Snap(1, (MetricId.CpuLoad, 1)));
        h.Add(Snap(1, (MetricId.CpuLoad, 2)));   // same timestamp: already added
        h.Add(Snap(2, (MetricId.CpuLoad, 3)));
        Assert.Equal([1d, 3d], h.Get(MetricId.CpuLoad));
    }

    [Fact]
    public void Get_LimitsToNewestPoints_AndUnknownIsEmpty()
    {
        var h = new MetricHistory(10);
        for (var i = 0; i < 6; i++) h.Add(Snap(i, (MetricId.GpuLoad, i)));
        Assert.Equal([3d, 4d, 5d], h.Get(MetricId.GpuLoad, 3));
        Assert.Equal(6, h.Get(MetricId.GpuLoad, 100).Length);
        Assert.Empty(h.Get(MetricId.CpuTemperature));
    }

    [Fact]
    public void MissingMetrics_AreNotPaddedWithZeros()
    {
        var h = new MetricHistory(10);
        h.Add(Snap(1, (MetricId.CpuLoad, 10), (MetricId.CpuTemperature, 40)));
        h.Add(Snap(2, (MetricId.CpuLoad, 20)));   // temperature unavailable this time
        Assert.Equal([10d, 20d], h.Get(MetricId.CpuLoad));
        Assert.Equal([40d], h.Get(MetricId.CpuTemperature));
    }

    [Fact]
    public void Clear_RemovesSeries()
    {
        var h = new MetricHistory(10);
        h.Add(Snap(1, (MetricId.CpuLoad, 10)));
        h.Clear();
        Assert.Empty(h.Get(MetricId.CpuLoad));
        h.Add(Snap(2, (MetricId.CpuLoad, 20)));
        Assert.Equal([20d], h.Get(MetricId.CpuLoad));
    }
}

public class SnapshotTests
{
    [Fact]
    public void Builder_FirstWriterWins_AndRejectsNonFinite()
    {
        var b = new SnapshotBuilder();
        Assert.True(b.TrySet(MetricId.CpuLoad, 10, "A"));
        Assert.False(b.TrySet(MetricId.CpuLoad, 99, "B"));
        Assert.False(b.TrySet(MetricId.CpuTemperature, double.NaN, "A"));
        Assert.False(b.TrySet(MetricId.CpuTemperature, double.PositiveInfinity, "A"));
        Assert.False(b.TrySet(MetricId.GpuLoad, null, "A"));
        b.AddFan(new FanReading("f1", "Fan", "Board", 1000, null, false));
        b.AddFan(new FanReading("f1", "Fan again", "Board", 2000, null, false));

        var s = b.Build(TimeSpan.FromMinutes(5));
        Assert.Equal(10, s.Get(MetricId.CpuLoad));
        Assert.Equal("A", s.MetricSources[MetricId.CpuLoad]);
        Assert.Null(s.Get(MetricId.CpuTemperature));
        Assert.False(s.Has(MetricId.GpuLoad));
        Assert.Single(s.Fans);
        Assert.Equal(TimeSpan.FromMinutes(5), s.Uptime);
    }

    [Fact]
    public void Empty_HasNoMetrics() => Assert.All(Enum.GetValues<MetricId>(), id => Assert.Null(HardwareSnapshot.Empty.Get(id)));
}
