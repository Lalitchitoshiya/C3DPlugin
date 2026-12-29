using C3DPlugin;
using Xunit;

public class PipeMatcherTests
{
    static PipeKey K(string us, string ds, string id, double x1 = double.NaN, double y1 = double.NaN, double x2 = double.NaN, double y2 = double.NaN) =>
        new() { UsId = us, DsId = ds, PipeId = id, UsX = x1, UsY = y1, DsX = x2, DsY = y2 };

    [Fact]
    public void Reimporting_the_sample_matches_every_pipe_once()
    {
        var csv = WsproCsvReader.ReadPipes("Pipe_Export_2.csv").Select(p => K(p.FromNodeId, p.ToNodeId, p.Id)).ToList();
        var m = PipeMatcher.Match(csv, csv);
        Assert.All(Enumerable.Range(0, csv.Count), i => Assert.Equal(new PipeMatch(i, false), m[i]));
    }

    [Fact]
    public void Pipe_drawn_in_Civil3D_matches_by_position_in_either_direction()
    {
        var drawn = new[] { K("", "", "1", 0, 0, 10, 0), K("", "", "1", 10, 0, 10, 20) };
        var csv = new[] { K("7", "8", "1", 10, 20, 10, 0), K("9", "7", "1", 0, 0.01, 10, 0) };
        Assert.Equal(new[] { new PipeMatch(1, true), new PipeMatch(0, false) }, PipeMatcher.Match(csv, drawn));
    }

    [Fact]
    public void Drawing_from_an_older_version_matches_by_pipe_id() =>
        Assert.Equal(new PipeMatch(0, false),
            PipeMatcher.Match(new[] { K("1", "40", "1_40", 0, 0, 5, 0) }, new[] { K("", "", "1_40", 0, 1, 5, 1) })[0]);

    [Fact]
    public void New_pipe_is_not_matched_by_suffix_alone() =>
        Assert.False(PipeMatcher.Match(new[] { K("1", "2", "1", 0, 0, 5, 0) }, new[] { K("", "", "1", 90, 90, 95, 90) })[0].Found);

    [Fact]
    public void Parallel_pipes_keep_their_own_match()
    {
        var drawn = new[] { K("1", "2", "2"), K("1", "2", "1") };
        var m = PipeMatcher.Match(new[] { K("1", "2", "1"), K("1", "2", "2") }, drawn);
        Assert.Equal(new[] { 1, 0 }, m.Select(x => x.DrawnIndex));
    }

    [Fact]
    public void Exact_match_wins_over_an_earlier_weaker_one()
    {
        var m = PipeMatcher.Match(new[] { K("5", "6", "1", 0, 0, 5, 0), K("1", "2", "1", 0, 0, 5, 0) }, new[] { K("1", "2", "1", 0, 0, 5, 0) });
        Assert.False(m[0].Found);
        Assert.Equal(0, m[1].DrawnIndex);
    }
}

public class NodeIdTests
{
    static NodeClaim N(double x, params string[] ids) => new() { X = x, Y = 0, StoredIds = ids.ToList() };

    [Fact]
    public void Original_ids_are_kept_and_new_nodes_get_unused_numbers() =>
        Assert.Equal(new[] { "101", "1", "3", "2" }, NodeIdAssigner.Assign(new[] { N(0, "101"), N(50, "1"), N(100), N(200, "2") }));

    [Fact]
    public void Trimmed_pipe_end_is_the_same_node_as_its_fitting() =>
        Assert.Equal(new[] { "40", "40" }, NodeIdAssigner.Assign(new[] { N(0, "40", "40"), N(0.5, "40") }));

    [Fact]
    public void Copied_pipe_far_away_does_not_join_the_original_node() =>
        Assert.Equal(new[] { "40", "1" }, NodeIdAssigner.Assign(new[] { N(0, "40", "40"), N(500, "40") }));

    [Fact]
    public void Majority_wins_when_pipes_disagree() =>
        Assert.Equal("B", NodeIdAssigner.Assign(new[] { N(0, "A", "B", "B") })[0]);
}

public class LengthTests
{
    [Fact] public void Wspro_length_is_kept_while_the_pipe_is_unchanged() => Assert.Equal("30.18", PipeLengthRule.Choose("30.18", "0.13", 0.13));
    [Fact] public void Redrawn_pipe_uses_its_drawn_length() => Assert.Equal("75.00", PipeLengthRule.Choose("50", "50", 75));
    [Fact] public void Pipe_without_wspro_data_uses_its_drawn_length() => Assert.Equal("75.00", PipeLengthRule.Choose("", "", 75));

    [Fact]
    public void Old_csv_does_not_hide_a_redrawn_pipe()
    {
        Assert.Equal("50", PipeLengthRule.Remember("50", "50", "50", 75)); // CSV predates the change
        Assert.Equal("75", PipeLengthRule.Remember("75", "50", "50", 75)); // CSV includes it
    }
}

public class FileTests : IDisposable
{
    readonly string _file = Path.GetTempFileName();
    public void Dispose() => File.Delete(_file);

    [Fact]
    public void Text_with_commas_quotes_and_line_breaks_survives()
    {
        var r = new WsproCsvRecord { UsId = "1", DsId = "2", Notes = "Too fast, use 6\" pipe\nsee \"A\"", SurgeFlag = "OK" };
        CsvWriter.Write(_file, new List<WsproCsvRecord> { r, new() { UsId = "2", DsId = "3" } });
        var back = WsproCsvReader.ReadFullRecords(_file);
        Assert.Equal(2, back.Count);
        Assert.Equal(r.ToRow(), back[0].ToRow());
    }

    [Fact]
    public void Unquoted_inch_mark_is_plain_text()
    {
        File.WriteAllText(_file, "US_ID,DS_ID,DIAMETER,NOTES,SURGE_FLAG\n1,2,150,6\" pipe,OK\n");
        var r = WsproCsvReader.ReadFullRecords(_file)[0];
        Assert.Equal(("6\" pipe", "OK"), (r.Notes, r.SurgeFlag));
    }

    [Fact]
    public void Unclosed_quote_is_reported()
    {
        File.WriteAllText(_file, "US_ID,DS_ID,DIAMETER\n\"1,2,150\n3,4,150\n");
        Assert.Throws<InvalidDataException>(() => WsproCsvReader.ReadPipes(_file));
    }

    [Fact]
    public void Epanet_file_has_unique_pipes_reservoirs_and_closed_status()
    {
        var pipes = new List<WsproCsvRecord>
        {
            new() { UsId = "R", DsId = "2", PipeId = "1", UsNodeType = "Fixed Head", ElevationUs = "50" },
            new() { UsId = "2", DsId = "3", PipeId = "1", PipeStatus = "closed" },
            new() { UsId = "2", DsId = "3", PipeId = "2" },
        };
        Assert.Equal(1, EpanetWriter.Write(_file, pipes));
        Assert.Equal((byte)'[', File.ReadAllBytes(_file)[0]);

        var rows = Section("[PIPES]");
        Assert.Equal(new[] { "R_2", "2_3", "2_3_2" }, rows.Select(r => r[0]));
        Assert.Equal(new[] { "Open", "Closed", "Open" }, rows.Select(r => r[^1]));
        Assert.Equal(new[] { "R", "50.00" }, Assert.Single(Section("[RESERVOIRS]")));
        Assert.DoesNotContain(Section("[JUNCTIONS]"), r => r[0] == "R");
    }

    List<string[]> Section(string name) => File.ReadAllLines(_file).SkipWhile(l => l != name).Skip(1)
        .TakeWhile(l => l != "").Where(l => !l.StartsWith(';'))
        .Select(l => l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToList();
}
