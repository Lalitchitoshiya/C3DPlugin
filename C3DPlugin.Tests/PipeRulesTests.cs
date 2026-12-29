using C3DPlugin;
using Xunit;

public class RouteTests
{
    static readonly XY A = new(0, 0), B = new(100, 0);

    [Theory]
    [InlineData("0 0|50 30|100 0")]      // with end points, as WS Pro exports them
    [InlineData("50 30")]                // bends only
    [InlineData("100 0|50 30|0 0")]      // listed from the other end
    [InlineData("0 0|25 15|50 30|100 0")] // one point on a straight stretch
    public void Bends_are_read_without_end_or_straight_points(string vertices) =>
        Assert.Equal(new[] { new XY(50, 30) }, PipeRoute.ReadBends(vertices, A, B));

    [Theory]
    [InlineData("")]
    [InlineData("0 0|100 0")]
    [InlineData("0 0|bad|100 0")]
    public void Straight_or_unreadable_routes_have_no_bends(string vertices) =>
        Assert.Empty(PipeRoute.ReadBends(vertices, A, B));

    [Fact]
    public void Sample_file_has_no_bends() =>
        Assert.All(WsproCsvReader.ReadFullRecords("Pipe_Export_2.csv"), r => Assert.Empty(PipeRoute.ReadBends(
            r.Vertices, new XY(double.Parse(r.UsX), double.Parse(r.UsY)), new XY(double.Parse(r.DsX), double.Parse(r.DsY)))));

    [Fact]
    public void Written_bends_read_back_the_same()
    {
        var bends = new[] { new XY(20, 10), new XY(60, -15.5) };
        Assert.Equal(bends, PipeRoute.ReadBends(PipeRoute.Write(bends.Prepend(A).Append(B)), A, B));
    }

    [Theory]
    [InlineData(1, -50)]  // anticlockwise half circle from (0,0) to (100,0) passes below
    [InlineData(-1, 50)]
    public void Curve_points_lie_on_the_arc(double bulge, double midY)
    {
        var p = PipeRoute.CurvePoints(A, B, bulge);
        Assert.Equal(17, p.Count);
        Assert.All(p, q => Assert.Equal(50, q.DistanceTo(new XY(50, 0)), 6));
        Assert.Equal(midY, p[8].Y, 6);
    }

    [Fact]
    public void Quarter_curve_has_the_right_radius()
    {
        var p = PipeRoute.CurvePoints(new XY(10, 0), new XY(0, 10), Math.Tan(Math.PI / 8));
        Assert.All(p, q => Assert.Equal(10, q.DistanceTo(new XY(0, 0)), 6));
    }
}

public class SegmentTests
{
    [Fact]
    public void Complete_set_is_joined_in_order() =>
        Assert.Equal(new[] { new[] { 1, 2, 0 }, new[] { 3 } },
            PipeSegments.Group(new[] { ("p", "3/3"), ("p", "1/3"), ("p", "2/3"), ("q", "") }));

    [Fact]
    public void Broken_or_copied_sets_stay_separate()
    {
        Assert.Equal(2, PipeSegments.Group(new[] { ("p", "1/3"), ("p", "3/3") }).Count);
        Assert.Equal(3, PipeSegments.Group(new[] { ("p", "1/2"), ("p", "2/2"), ("p", "2/2") }).Count);
    }
}

public class PartTests
{
    [Fact]
    public void Nominal_size_text_is_read()
    {
        Assert.Equal(new[] { 250.0, 250, 150 }, NominalSizes.ReadMm("250 mm x 250 mm x 150 mm"));
        Assert.Equal(new[] { 152.4, 152.4 }, NominalSizes.ReadMm("6 inch x 6 in").Select(d => Math.Round(d, 1)));
        Assert.Empty(NominalSizes.ReadMm("22"));
    }

    [Fact]
    public void Tee_must_fit_every_pipe()
    {
        var tee = new[] { 250.0, 250, 150 };
        Assert.Equal(0, NominalSizes.Difference(tee, new[] { 150.0, 250, 250 }));
        Assert.True(NominalSizes.Difference(tee, new[] { 250.0, 250, 250 }) > 0.1);
        Assert.Equal(double.MaxValue, NominalSizes.Difference(tee, new[] { 250.0, 250 }));
    }

    [Theory]
    [InlineData(150, 0.1575, 150)] // nominal in mm, measured in m
    [InlineData(6, 0.154, 152.4)]  // nominal in inches
    [InlineData(0.15, 0.1575, 150)]
    [InlineData(0, 0.1575, 157.5)] // no nominal size
    [InlineData(999, 0.1575, 157.5)] // nominal makes no sense
    public void Nominal_size_is_used(double nominal, double inner, double mm) => Assert.Equal(mm, DiameterRule.ToMm(nominal, inner), 3);

    [Theory]
    [InlineData("pipe-150 mm-push on-ductile iron-350", "DI")]
    [InlineData("DI", "DI")]
    [InlineData("HDPE_SDR11", "PE")]
    [InlineData("PE100", "PE")]
    [InlineData("PVC", "PVC")]
    [InlineData("Cast Iron", "CI")]
    [InlineData("ByLayer", null)]
    [InlineData("special calcium pipe", null)]
    [InlineData("", null)]
    public void Material_names_map_to_wspro_codes(string text, string? code) => Assert.Equal(code, MaterialCodes.Find(text));
}

public class NodeFileTests : IDisposable
{
    readonly string _file = Path.GetTempFileName();
    public void Dispose() => File.Delete(_file);

    [Fact]
    public void Missing_or_invalid_coordinates_are_flagged()
    {
        File.WriteAllText(_file, "ASSET_ID,X,Y,Z_ELEV\nA,1,2,3\nB,,2,3\nC,1,abc,3\nD,1,NaN,3\nE,1,2,\nF,0,0,0\n");
        var n = WsproCsvReader.ReadNodes(_file).ToDictionary(x => x.Id);
        Assert.Equal("B,C,D", string.Join(",", n.Values.Where(x => !x.HasPosition).Select(x => x.Id)));
        Assert.Equal("E", string.Join(",", n.Values.Where(x => !x.HasElevation).Select(x => x.Id)));
    }

    [Fact]
    public void Epanet_file_lists_bends()
    {
        var r = new WsproCsvRecord { UsId = "1", DsId = "2", PipeId = "1" };
        r.Bends.Add(new XY(5, 6));
        EpanetWriter.Write(_file, new List<WsproCsvRecord> { r });
        Assert.Contains(File.ReadAllLines(_file), l => l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).SequenceEqual(new[] { "1_2", "5.0000", "6.0000" }));
    }

    [Fact]
    public void Tee_run_goes_on_the_first_two_ports()
    {
        var order = FittingPorts.Orders(new[] { (-1.0, 0.0, 0.0), (0.0, 1.0, 0.0), (1.0, 0.05, 0.0) });
        Assert.Equal(new[] { 0, 2, 1 }, Assert.Single(order));
    }

    [Fact]
    public void Cross_tries_opposite_pairs_then_round_the_fitting()
    {
        var orders = FittingPorts.Orders(new[] { (1.0, 0.0, 0.0), (0.0, 1.0, 0.0), (-1.0, 0.0, 0.0), (0.0, -1.0, 0.0) });
        Assert.Equal(new[] { 0, 2, 1, 3 }, orders[0]);
        Assert.Equal(new[] { 0, 1, 2, 3 }, orders[1]);
    }

    [Fact]
    public void Elbow_keeps_the_pipe_order() =>
        Assert.Equal(new[] { 0, 1 }, Assert.Single(FittingPorts.Orders(new[] { (1.0, 0.0, 0.0), (0.0, 1.0, 0.0) })));
}
