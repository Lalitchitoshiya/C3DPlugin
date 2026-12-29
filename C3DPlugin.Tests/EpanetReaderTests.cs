using C3DPlugin;
using Xunit;

public class EpanetReaderTests : IDisposable
{
    private readonly string _file = Path.GetTempFileName();
    public void Dispose() => File.Delete(_file);

    private const string Us = """
        [TITLE]
        A test
        [JUNCTIONS]
        ;ID  Elev  Demand
        A    100   0
        B    110   5 ; comment
        C    120
        [RESERVOIRS]
        R    250
        [TANKS]
        T    200  10  0 20 50 0
        [PIPES]
        p1   A B 1000 12 130 0 Open
        p2   A B 1000 6  120 CV
        p3   B C 1000 8  100 0 Closed
        p4   R A 1000 12 100
        p5   C T 1000 12 100 0
        [PUMPS]
        PU1  A C HEAD 1
        [STATUS]
        p5 Closed
        [OPTIONS]
        Units GPM
        Headloss H-W
        [COORDINATES]
        A 0 0
        B 1000 0
        C 1000 1000
        R -1000 0
        T 2000 1000
        [VERTICES]
        p2 0 1
        p2 1000 1
        [END]
        """;

    private NetworkFile Read(string text, bool feet = false)
    {
        File.WriteAllText(_file, text);
        return EpanetReader.Read(_file, feet);
    }

    [Fact]
    public void Us_file_is_converted_for_a_metric_drawing()
    {
        var f = Read(Us);
        Assert.Equal(5, f.Pipes.Count);
        Assert.Equal(304.8, f.Pipes[0].DiameterMm, 6);
        Assert.Equal("304.8", f.Records[0].Length);
        var b = f.Nodes.Single(n => n.Id == "B");
        Assert.Equal((304.8, 0.0), (Math.Round(b.X, 6), b.Y));
        Assert.Equal(33.528, b.Z, 6);
    }

    [Fact]
    public void Us_file_is_not_converted_for_a_drawing_in_feet()
    {
        var f = Read(Us, feet: true);
        Assert.Equal(304.8, f.Pipes[0].DiameterMm, 6);
        Assert.Equal("1000", f.Records[0].Length);
        Assert.Equal(110, f.Nodes.Single(n => n.Id == "B").Z, 6);
        Assert.DoesNotContain(f.Notes, n => n.Contains("converted"));
    }

    [Fact]
    public void Status_comes_from_the_pipe_or_the_status_section() =>
        Assert.Equal(new[] { "open", "CV", "closed", "open", "closed" }, Read(Us).Records.Select(r => r.PipeStatus));

    [Fact]
    public void Parallel_pipes_get_their_own_suffix_and_keep_their_epanet_id()
    {
        var f = Read(Us);
        Assert.Equal(new[] { "1", "2" }, f.Pipes.Take(2).Select(p => p.Id));
        Assert.Equal(new[] { "p1", "p2" }, f.Records.Take(2).Select(r => r.EpanetId));
        Assert.Contains("0.3048", f.Records[1].Vertices);
    }

    [Fact]
    public void Reservoir_is_drawn_at_the_next_node_but_keeps_its_head()
    {
        var f = Read(Us);
        var r = f.Nodes.Single(n => n.Id == "R");
        Assert.Equal(30.48, r.Z, 6);
        Assert.True(NodeHead.TryRead(r.Type, out double head));
        Assert.Equal(76.2, head, 6);
        Assert.True(NodeHead.TryRead(f.Nodes.Single(n => n.Id == "T").Type, out double tank));
        Assert.Equal(64.01, tank, 6);
    }

    [Fact]
    public void Sketch_is_enlarged_to_the_pipe_lengths()
    {
        var f = Read(Us.Replace("\r", "").Replace("1000 0\n", "10 0\n").Replace("1000 1000", "10 10").Replace("2000 1000", "20 10").Replace("p2 0 1\n", "").Replace("p2 1000 1\n", ""));
        Assert.Contains(f.Notes, n => n.Contains("sketch"));
        Assert.Equal(304.8, f.Nodes.Single(n => n.Id == "B").X, 1);
    }

    [Fact]
    public void Coordinates_in_metres_with_lengths_in_feet_are_recognised()
    {
        var f = Read(Us.Replace(" 1000 12 ", " 3280.84 12 ").Replace(" 1000 6 ", " 3280.84 6 ").Replace(" 1000 8 ", " 3280.84 8 "));
        Assert.Equal(1000, f.Nodes.Single(n => n.Id == "B").X, 6);
    }

    [Fact]
    public void Metric_file_and_depth()
    {
        var f = Read(Us.Replace("GPM", "LPS"));
        Assert.Equal(12, f.Pipes[0].DiameterMm);
        f.Apply("PVC", 1.5, true);
        Assert.Equal(108.5, f.Nodes.Single(n => n.Id == "B").Z, 6);
        Assert.All(f.Pipes, p => Assert.Equal("PVC", p.Material));
    }

    [Fact]
    public void Pumps_are_reported_and_other_files_are_refused()
    {
        Assert.Contains(Read(Us).Notes, n => n.StartsWith("Pumps not drawn: 1 (PU1)"));
        Assert.Throws<InvalidDataException>(() => Read("ASSET_ID,X,Y\n1,2,3"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Export_reads_back_the_same(bool feet)
    {
        var f = Read(Us, feet);
        var at = f.Nodes.ToDictionary(n => n.Id);
        foreach (var r in f.Records)
        {
            var (us, ds) = (at[r.UsId], at[r.DsId]);
            (r.UsX, r.UsY, r.ElevationUs, r.UsNodeType) = (WsproCsvRecord.FmtCoord(us.X), WsproCsvRecord.FmtCoord(us.Y), WsproCsvRecord.Fmt(us.Z), us.Type);
            (r.DsX, r.DsY, r.ElevationDs, r.DsNodeType) = (WsproCsvRecord.FmtCoord(ds.X), WsproCsvRecord.FmtCoord(ds.Y), WsproCsvRecord.Fmt(ds.Z), ds.Type);
        }
        Assert.Equal(2, EpanetWriter.Write(_file, f.Records, feet));
        var again = EpanetReader.Read(_file, feet);
        Assert.Equal(f.Records.Select(r => (r.EpanetId, r.PipeStatus)), again.Records.Select(r => (r.EpanetId, r.PipeStatus)));
        for (int i = 0; i < f.Pipes.Count; i++)
        {
            Assert.Equal(f.Pipes[i].DiameterMm, again.Pipes[i].DiameterMm, 1);
            Assert.Equal(double.Parse(f.Records[i].Length), double.Parse(again.Records[i].Length), 1);
        }
        Assert.True(NodeHead.TryRead(again.Nodes.Single(n => n.Id == "R").Type, out double head));
        Assert.Equal(feet ? 250 : 76.2, head, 2);
    }

    [Fact]
    public void Two_nodes_in_one_place_are_marked_as_separate()
    {
        var f = Read(Us.Replace("T 2000 1000", "T 1000 1000"));
        f.MarkSharedPositions();
        Assert.Equal(new[] { "C", "T" }, f.Nodes.Where(n => NetworkFile.IsSeparate(n.Type)).Select(n => n.Id));
        Assert.True(NodeHead.TryRead(f.Nodes.Single(n => n.Id == "T").Type, out double head));
        Assert.Equal(64.01, head, 6);
    }

    [Fact]
    public void Parts_without_a_reservoir_are_counted()
    {
        WsproCsvRecord Pipe(string us, string ds, string type = "") => new() { UsId = us, DsId = ds, UsNodeType = type };
        var pipes = new List<WsproCsvRecord> { Pipe("1", "2", "Tank (head 5)"), Pipe("2", "3"), Pipe("4", "5"), Pipe("6", "5"), Pipe("7", "8") };
        Assert.Equal(2, EpanetWriter.CountPartsWithoutSource(pipes));
    }
}
