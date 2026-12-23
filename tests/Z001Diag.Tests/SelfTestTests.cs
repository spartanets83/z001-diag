using System.Text.Json;
using System.Text.RegularExpressions;
using Z001Diag.Core;
using Z001Diag.Storage;

namespace Z001Diag.Tests;

// rc.11, BAT-12…14: the checks the battery module makes itself, the nameplate and the comparison of states.
public sealed partial class SelfTestTests
{
    private static readonly SummaryText Text = new(k => k, (v, f) => v?.ToString(f, System.Globalization.CultureInfo.InvariantCulture) ?? "-", u => u);

    /// <summary>What the real battery modules answered to 0x19 0x0A and 0x19 0x02 FF on 19.12.2026.</summary>
    internal static FaultCheck CarCheck(params string[] addresses)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Traces", "car-2024-replay.json")));
        var physical = json.RootElement.GetProperty("physical");
        byte[] Answer(string key) => Convert.FromHexString(physical.GetProperty(key)[0].GetProperty("outcome").GetString()!);
        static IEnumerable<(string Code, byte Status)> Rows(byte[] answer) =>
            answer[3..].Chunk(4).Select(r => (Convert.ToHexString(r[..3]), r[3]));
        var check = new FaultCheck(1, "L6T79ZCE2RP000001", "zeekr001-2024", DateTime.UtcNow);
        foreach (var address in addresses)
        {
            var supported = Answer(address + " 190A");
            var found = Answer(address + " 1902FF");
            string name = address == "0x1695" ? "BMU" : "VDDM";
            check.Modules.Add(new(address, name, "battery", "ok", found[2], supported[2], null, Rows(supported).Select(r => r.Code).ToArray(), null));
            foreach (var (code, status) in Rows(found))
                check.Codes.Add(new(address, name, code, status, found[2], null, null, []));
        }
        return check;
    }

    [Fact]
    public void RealCarHasNoProblems()
    {
        var data = new Catalog();
        var tests = SelfTests.Evaluate(data, CarCheck("0x1695", "0x1601"))!;
        Assert.Equal(data.Rows("selftests").Select(r => r["id"]!.ToString()), tests.Select(t => t.Id));
        Assert.All(tests, t => Assert.Equal((Grade.Normal, 0), (t.Level, t.Problems.Count())));
        var isolation = tests[0];
        Assert.Equal("isolation", isolation.Id);
        // P0AA8-01 has not finished since the memory was cleared; that is not a fault.
        var waiting = Assert.Single(isolation.Checks, c => c.State == SelfTestState.Pending);
        Assert.Equal(("0x1695", "P0AA8-01"), (waiting.Address, waiting.Sae));
        Assert.Contains(isolation.Checks, c => c.Sae.StartsWith("P0AA6", StringComparison.Ordinal) && c.State == SelfTestState.Passed);
        var lines = SelfTests.Rows(tests, Text).ToArray();
        Assert.Equal(["selftest_isolation", "selfTestTitle"], lines.Select(l => l.Label));
        Assert.Equal($"selfTestClean   ·   selfTestCount {isolation.Checks.Count}   ·   selfTestPending 1", lines[0].Value);
        var book = new DtcBook(data);
        Assert.False(string.IsNullOrWhiteSpace(SelfTests.Describe(book, waiting, true, "zeekr001-2024").Meaning));
    }

    [Theory]
    [InlineData(0x09, "active", SelfTestState.Active, Grade.Poor)]
    [InlineData(0x08, "confirmed", SelfTestState.Stored, Grade.Attention)]
    [InlineData(0x20, "history", SelfTestState.History, Grade.Attention)]
    [InlineData(0x50, "incomplete", SelfTestState.Pending, Grade.Normal)]
    [InlineData(0x40, "", SelfTestState.Passed, Grade.Normal)]
    public void StatesOfOneCheck(byte status, string category, SelfTestState expected, Grade level)
    {
        var data = new Catalog();
        var check = CarCheck("0x1695");
        string code = SelfTests.Evaluate(data, check)![0].Checks.First(c => c.State == SelfTestState.Passed).Code;
        check.Codes.RemoveAll(c => c.Code == code);
        check.Codes.Add(new("0x1695", "BMU", code, status, 0xff, null, null, category == "" ? [] : [category]));
        var isolation = SelfTests.Evaluate(data, check)![0];
        Assert.Equal(expected, isolation.Checks.Single(c => c.Code == code).State);
        Assert.Equal(level, isolation.Level);
        if (expected >= SelfTestState.History)
        {
            Assert.Equal(code, isolation.Problems.First().Code);
            Assert.StartsWith($"selfTest{expected}: BMU {DtcBook.Sae(code)}", SelfTests.Text(isolation, Text), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void NoAnswerIsNotAPass()
    {
        var data = new Catalog();
        Assert.Null(SelfTests.Evaluate(data, null));
        // The interlock lines of VDDM alone say nothing about the battery.
        Assert.Null(SelfTests.Evaluate(data, CarCheck("0x1601")));
        var refused = new FaultCheck(1, "L6T79ZCE2RP000001", "zeekr001-2024", DateTime.UtcNow);
        refused.Modules.Add(new("0x1695", "BMU", "battery", "unsupported", 0));
        Assert.Null(SelfTests.Evaluate(data, refused));
        Assert.Empty(SelfTests.Rows(null, Text));
        // Every supported check still waiting: no verdict.
        var check = CarCheck("0x1695");
        check.Codes.Clear();
        check.Codes.AddRange(check.Modules[0].Supported!.Select(c => new Fault("0x1695", "BMU", c, 0x50, 0xff, null, null, ["incomplete"])));
        Assert.All(SelfTests.Evaluate(data, check)!, t => Assert.Equal(Grade.Unknown, t.Level));
        Assert.StartsWith("selfTestNoResult", SelfTests.Text(SelfTests.Evaluate(data, check)![0], Text), StringComparison.Ordinal);
    }

    [Fact]
    public void TablesAreConsistent()
    {
        var data = new Catalog();
        var codes = data.Rows("selftests").SelectMany(r => r["codes"]!.AsArray().Select(c => c!.ToString())).ToArray();
        Assert.Equal(codes.Length, codes.Distinct().Count());
        Assert.All(codes, c => Assert.Matches(Code(), c));
        var states = data.Rows("states").ToArray();
        Assert.Equal(122, states.Length);
        Assert.All(states, r => Assert.DoesNotContain(data.Hazards, h => h.Target == 0x1695 && h.Did == Connection.Hex(r["id"]!.ToString())));
        // A guess stays a guess: nothing in this table is confirmed.
        Assert.All(states, r => Assert.Equal("experimental", r["status"]!.ToString()));
        Assert.Contains("не подтвержд", StateReader.Name(data, "4980", true));
        Assert.Null(StateReader.Name(data, "0000", true));
    }

    [GeneratedRegex("^[PCBU][0-3][0-9A-F]{3}$")]
    private static partial Regex Code();

    internal static StateShot Shot(string label, int minute, params (string Did, string[] Raw, string? Issue)[] values) =>
        new(new DateTime(2026, 12, 23, 10, minute, 0, DateTimeKind.Utc), label, "0x1695", values.Select(v => new StateValue(v.Did, v.Raw, v.Issue)).ToArray());

    [Fact]
    public void ComparesByteByByte()
    {
        var data = new Catalog();
        StateShot[] shots =
        [
            Shot("ready", 5, ("4946", ["12", "12"], null), ("4887", ["0010", "0011"], null), ("DA04", ["3A02", "3A02"], null), ("4980", ["4E204E20", "4E204E20"], null), ("4977", ["0001", "0001"], null)),
            Shot("parked", 1, ("4946", ["00", "00"], null), ("4887", ["0001", "0001"], null), ("DA04", ["3A02", "3A02"], null), ("4980", [], "NRC 22"), ("4977", ["0001", "0001"], null)),
            Shot("parked", 0, ("4946", ["12", "12"], null)),
            Shot("charging", 9, ("4946", ["12", "12"], null), ("4887", ["0020", "0020"], null), ("DA04", ["3A02", "3A02"], null), ("4980", ["4E204E10", "4E204E10"], null), ("4977", ["0101", "0101"], null))
        ];
        var rows = StateReader.Compare(shots).ToDictionary(r => r.Did);
        // The latest shot of a state counts; the older parked one is ignored.
        Assert.Equal("00", rows["4946"].Values["parked"].Raw[0]);
        Assert.Equal((StateKind.Changed, "0"), (rows["4946"].Kind, string.Join(",", rows["4946"].Bytes)));
        Assert.Equal((StateKind.Moving, "1"), (rows["4887"].Kind, string.Join(",", rows["4887"].Bytes)));
        Assert.Equal(StateKind.Same, rows["DA04"].Kind);
        Assert.Empty(rows["DA04"].Bytes);
        Assert.Equal((StateKind.Changed, "3"), (rows["4980"].Kind, string.Join(",", rows["4980"].Bytes)));
        Assert.Equal((StateKind.Changed, "0"), (rows["4977"].Kind, string.Join(",", rows["4977"].Bytes)));
        var csv = StateReader.Csv(data, StateReader.Compare(shots), true).Split('\n');
        Assert.Equal("did;kind;bytes;parked;ready;charging;name", csv[0]);
        Assert.Contains(csv, l => l.StartsWith("4946;changed;0;00 | 00;12 | 12;12 | 12;", StringComparison.Ordinal));
        Assert.Contains(csv, l => l.StartsWith("4980;changed;3;NRC 22;", StringComparison.Ordinal));
        Assert.Equal(StateKind.Same, StateReader.Compare([shots[1]]).Single(r => r.Did == "4946").Kind);
    }

    [Fact]
    public void StatesAreStoredWithTheSession()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var library = new Library(root.FullName);
            Guid id;
            using (var db = library.Create("zeekr001-2024", false))
            {
                id = db.Id;
                Assert.Empty(db.States<StateShot>());
                db.SaveState(Shot("parked", 1, ("4946", ["12", "12"], null), ("4980", [], "NRC 22")));
                db.Finish("complete");
            }
            using var again = library.Open(id);
            var shot = Assert.Single(again.States<StateShot>());
            Assert.Equal(("parked", "0x1695", DateTimeKind.Utc), (shot.Label, shot.Address, shot.At.Kind));
            Assert.Equal(["12", "12"], shot.Values[0].Raw);
            Assert.Equal("NRC 22", shot.Values[1].Issue);
        }
        finally { root.Delete(true); }
    }
}
