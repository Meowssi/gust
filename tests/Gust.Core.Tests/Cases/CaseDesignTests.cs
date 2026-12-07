using System.Text;
using Gust.Core.Cases;
using Gust.Core.Ipc;
using Gust.Core.Logging;
using Gust.Core.Settings;
using Gust.Core.Tests.Fakes;
using Gust.Core.Tray;

namespace Gust.Core.Tests.Cases;

/// <summary>The AI case spec: a described case is data, clamped or refused, and becomes the case's slots.</summary>
public class CaseDesignTests
{
    private static string Fixture => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "o11-vision-360.json"));

    private static CaseDesign O11()
    {
        var d = CaseDesignRules.Parse(Fixture, out var notes, out var error);
        Assert.Null(error);
        Assert.Empty(notes);
        return d!;
    }

    private static CaseDesign Clean(CaseDesign raw, out IReadOnlyList<string> notes)
    {
        var d = CaseDesignRules.Normalize(raw, out notes, out var error);
        Assert.Null(error);
        Assert.Null(CaseDesignRules.Validate(d));
        return d!;
    }

    [Fact]
    public void Parse_TheO11Fixture_IsUsedAsItIs()
    {
        var d = O11();
        Assert.Equal("Lian Li O11 Vision", d.CaseName);
        Assert.Equal(7, d.Mounts.Count);
        Assert.Equal(CaseTemplates.Dual, CaseDesignRules.TemplateOf(d));
        Assert.Null(CaseDesignRules.Validate(d));
    }

    // A model with the radiator on the wrong wall: three "rear" positions carry it, the side fans do not.
    private static CaseDesign RadiatorOnTheRear() => Clean(O11() with
    {
        Radiator = new DesignRadiator("rear", 360, 120),
        Mounts = [.. O11().Mounts.Where(m => m.Face != "rear"), .. new[] { 350, 230, 110 }.Select(y => new DesignMount("rear", 120, 105, y, 18))],
    }, out _);

    [Fact]
    public void MoveRadiator_ToAFaceWithRoom_MovesItsFansToTheNewInsets()
    {
        var wrong = RadiatorOnTheRear();
        Assert.Equal(["bottom", "side", "rear"], CaseDesignRules.RadiatorFaces(wrong));
        var moved = CaseDesignRules.MoveRadiator(wrong, "side")!;
        Assert.Null(CaseDesignRules.Validate(moved));
        Assert.Equal("side", moved.Radiator!.Face);
        Assert.Equal(["side-1", "side-2", "side-3"], CaseDesignRules.Slots(moved).Where(s => s.OnRadiator).Select(s => s.Id));
        Assert.All(moved.Mounts.Where(m => m.Face == "rear"), m => Assert.Equal(CaseDesignRules.FanInset, m.Z));
        var main = moved.WidthMm - moved.RearChamberWidthMm;
        Assert.All(moved.Mounts.Where(m => m.Face == "side"), m => Assert.Equal(main - CaseDesignRules.RadiatorFanInset, m.X));
        Assert.Null(CaseDesignRules.MoveRadiator(wrong, "top")); // no positions there
        Assert.Null(CaseDesignRules.MoveRadiator(wrong with { Radiator = null }, "side"));
        Assert.Empty(CaseDesignRules.RadiatorFaces(wrong with { Radiator = null }));
    }

    [Fact]
    public void RadiatorFace_SavesTheMovedModel_AndPutsBackFansOnTheNewRadiator()
    {
        var setup = CaseSetupRules.WithDesign(null, RadiatorOnTheRear(), out _)! with { BothSides = true };
        setup = CaseSetupRules.WithSlot(setup, "tt|quad-1|1", "side-1", out _)!;
        setup = CaseSetupRules.WithSlot(setup, "tt|quad-1|2", "rear-b1", out _)!;
        var state = TestStates.Basic() with
        {
            Controllers = [TestStates.Controller("quad-1", [TestStates.Port(1, 1500), TestStates.Port(2, 1500)])],
            Case = setup,
        };
        var commands = TrayCommands.RadiatorFace(state, "side");
        Assert.Equal("side", Assert.IsType<SetCaseDesign>(commands[0]).Design.Radiator!.Face);
        var placed = Assert.IsType<SetFanSlot>(Assert.Single(commands.Skip(1)));
        Assert.Equal(("tt|quad-1|2", "side-b1"), (placed.FanKey, placed.Slot));
        Assert.Empty(TrayCommands.RadiatorFace(state, "rear"));
        Assert.Throws<ArgumentException>(() => TrayCommands.RadiatorFace(state, "top"));
        Assert.Throws<ArgumentException>(() => TrayCommands.RadiatorFace(state with { Case = null }, "side"));
    }

    [Fact]
    public void Slots_NamedByGust_RadiatorOnesMarked_AtTheirWalls()
    {
        var d = O11();
        var slots = CaseDesignRules.Slots(d);
        Assert.Equal(["bottom-1", "bottom-2", "bottom-3", "side-1", "side-2", "side-3", "rear-1"], slots.Select(s => s.Id));
        Assert.Equal(["side-1", "side-2", "side-3"], slots.Where(s => s.OnRadiator).Select(s => s.Id));
        Assert.Equal("Rear", slots[^1].Label);
        // bottom-1 is the front one, side-1 the lowest.
        Assert.True(slots[0].Z > slots[2].Z);
        Assert.True(slots[3].Y < slots[5].Y);
        var main = d.WidthMm - d.RearChamberWidthMm;
        Assert.All(d.Mounts.Where(m => m.Face == "side"), m => Assert.Equal(main - CaseDesignRules.RadiatorFanInset, m.X));
        Assert.All(d.Mounts.Where(m => m.Face == "bottom"), m => Assert.Equal(CaseDesignRules.FanInset, m.Y));
        Assert.Equal(['y', 'y', 'y', 'x', 'x', 'x', 'z'], slots.Select(s => s.Axis));
        Assert.All(slots, s => Assert.True(s.Id.Length <= 16));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{}")]
    public void Parse_NotTheShape_Refused(string json)
    {
        Assert.Null(CaseDesignRules.Parse(json, out _, out var error));
        Assert.NotNull(error);
    }

    [Theory]
    [InlineData("\"caseName\":\"Lian Li O11 Vision\",", "")]                                   // a missing field
    [InlineData("\"ramSticks\":4,", "\"ramSticks\":4,\"run\":\"calc.exe\",")]                  // an extra field
    [InlineData("\"ramSticks\":4,", "\"ramSticks\":4,\"ramSticks\":4,")]                       // a duplicated field
    [InlineData("\"ramSticks\":4", "\"ramSticks\":\"4\"")]                                     // a wrong type
    [InlineData("\"ramSticks\":4", "\"ramSticks\":99999999999")]                               // a number that does not fit
    [InlineData("\"face\":\"rear\"", "\"face\":\"inside\"")]                                   // an unknown face
    [InlineData("\"face\":\"side\",\"lengthMm\"", "\"face\":null,\"lengthMm\"")]
    [InlineData("\"cooler\":\"aio\"", "\"cooler\":\"magic\"")]
    [InlineData("\"motherboard\":\"atx\"", "\"motherboard\":\"huge\"")]
    [InlineData("\"glass\":[\"left\"", "\"glass\":[\"mirror\"")]
    [InlineData("\"glass\":[\"left\"", "\"glass\":[null")]
    public void Parse_WrongShapeOrUnknownWord_Refused(string find, string put)
    {
        var json = Fixture.ReplaceLineEndings("");
        Assert.Contains(find, json);
        Assert.Null(CaseDesignRules.Parse(json.Replace(find, put), out _, out var error));
        Assert.NotNull(error);
    }

    [Fact]
    public void Parse_TooLarge_Refused()
    {
        var big = Fixture.Replace("Lian Li O11 Vision", new string('a', CaseDesignRules.MaxJsonBytes));
        Assert.Null(CaseDesignRules.Parse(big, out _, out var error));
        Assert.Equal("the reply was too large", error);
    }

    [Fact]
    public void Normalize_NoOrTooManyFans_Refused()
    {
        Assert.Null(CaseDesignRules.Normalize(O11() with { Mounts = [] }, out _, out var none));
        Assert.Contains("no fan positions", none);
        var many = Enumerable.Repeat(new DesignMount("bottom", 120, 90, 18, 90), CaseDesignRules.MaxMounts + 1).ToList();
        Assert.Null(CaseDesignRules.Normalize(O11() with { Mounts = many }, out _, out var tooMany));
        Assert.Contains("at most", tooMany);
    }

    [Fact]
    public void Normalize_OutOfRange_IsClampedAndSaid()
    {
        var d = Clean(O11() with
        {
            WidthMm = 5000, HeightMm = -1, DepthMm = int.MaxValue, RearChamberWidthMm = 4000, RamSticks = 64,
            Gpu = new DesignGpu(9000, 1, 1000, 12),
            Mounts = [new DesignMount("bottom", 130, -500, 900, int.MinValue)],
            Radiator = null,
        }, out var notes);
        Assert.Equal((CaseDesignRules.MaxWidth, CaseDesignRules.MinHeight, CaseDesignRules.MaxDepth), (d.WidthMm, d.HeightMm, d.DepthMm));
        Assert.Equal(CaseDesignRules.MaxChamber, d.RearChamberWidthMm);
        Assert.Equal(8, d.RamSticks);
        Assert.Equal(new DesignGpu(400, 60, 90, 3), d.Gpu);
        var m = Assert.Single(d.Mounts);
        Assert.Equal(new DesignMount("bottom", 120, 60, CaseDesignRules.FanInset, 60), m);
        Assert.Contains(notes, n => n.Contains("limited"));
        Assert.Contains(notes, n => n.Contains("standard size"));
        Assert.Contains(notes, n => n.Contains("moved inside"));
    }

    [Fact]
    public void Normalize_OverlapsAndHomelessRadiator_LeftOut()
    {
        var d = Clean(O11() with
        {
            Mounts = [new DesignMount("bottom", 120, 90, 18, 200), new DesignMount("bottom", 120, 90, 18, 230), new DesignMount("rear", 120, 90, 380, 18)],
            Radiator = new DesignRadiator("top", 360, 120),
        }, out var notes);
        Assert.Equal(2, d.Mounts.Count);
        Assert.Null(d.Radiator);
        Assert.Contains(notes, n => n.Contains("overlapped"));
        Assert.Contains(notes, n => n.Contains("Radiator left out"));
    }

    [Fact]
    public void Normalize_RadiatorLengthSetsItsFanSize()
    {
        var d = Clean(O11() with { Radiator = new DesignRadiator("side", 275, 120) }, out var notes);
        Assert.Equal(new DesignRadiator("side", 280, 140), d.Radiator);
        Assert.Contains(notes, n => n.Contains("280"));
        // 280 mm takes two fans, so only two side slots carry it.
        Assert.Equal(2, CaseDesignRules.Slots(d).Count(s => s.OnRadiator));
    }

    [Fact]
    public void Normalize_NameIsPlainText()
    {
        var d = Clean(O11() with { CaseName = "Nice\r\nFAKE LOG LINE‮ " + new string('x', 200) }, out _);
        Assert.DoesNotContain('\n', d.CaseName);
        Assert.DoesNotContain('‮', d.CaseName);
        Assert.True(d.CaseName.Length <= CaseDesignRules.MaxName);
        Assert.Equal("Your case", Clean(O11() with { CaseName = " \u0001 " }, out _).CaseName);
    }

    /// <summary>Validate accepts only what Normalize leaves alone, so Normalize must settle in one pass.</summary>
    [Fact]
    public void Normalize_Settles_ForAnyNumbers()
    {
        var r = new Random(7);
        string Pick(IReadOnlyList<string> from) => from[r.Next(from.Count)];
        int N() => r.Next(-200, 900);
        for (var i = 0; i < 2000; i++)
        {
            var raw = new CaseDesign("c" + i, N(), N(), N(), r.Next(2) == 0, N(), [Pick(CaseDesignRules.GlassPanels)], r.Next(2) == 0,
                Pick(CaseDesignRules.Boards), Pick(CaseDesignRules.Coolers),
                r.Next(3) == 0 ? null : new DesignRadiator(Pick(CaseDesignRules.Faces), N(), N()),
                r.Next(3) == 0 ? null : new DesignGpu(N(), N(), N(), r.Next(-1, 5)), r.Next(-2, 12),
                [.. Enumerable.Range(0, r.Next(1, CaseDesignRules.MaxMounts + 1)).Select(_ => new DesignMount(Pick(CaseDesignRules.Faces), N(), N(), N(), N()))]);
            var once = Clean(raw, out _);
            var twice = CaseDesignRules.Normalize(once, out _, out var error)!;
            Assert.Null(error);
            Assert.Equal(CaseDesignRules.Serialize(once), CaseDesignRules.Serialize(twice));
            // Every slot is inside the case.
            Assert.All(CaseDesignRules.Slots(once), s => { Assert.InRange(s.X, -0.5, 0.5); Assert.InRange(s.Y, 0.0, 1.0); Assert.InRange(s.Z, -0.5, 0.5); });
        }
    }

    // ---- As the case setup ----

    private const string A = "tt|quad-1|1", B = "tt|quad-1|2";

    private static CaseSetup Setup(CaseSetup? old = null)
    {
        var s = CaseSetupRules.WithDesign(old, O11(), out var error);
        Assert.Null(error);
        Assert.Null(CaseSetupRules.Validate(s!));
        return s!;
    }

    [Fact]
    public void WithDesign_KeepsPlacementsThatStillHaveASlot()
    {
        var old = new CaseSetup("custom", "tower", "", new() { [A] = "rear-1", [B] = "front-1" });
        var s = Setup(old);
        Assert.Equal(CaseTemplates.DesignCaseId, s.CaseId);
        Assert.Equal("side", s.Radiator);
        Assert.Equal(new Dictionary<string, string> { [A] = "rear-1" }, s.Slots);
        Assert.Equal("Lian Li O11 Vision", CaseSetupRules.Model(s).Name);
        Assert.Equal(7, CaseSetupRules.SlotsOf(s).Count);
        var placed = CaseSetupRules.WithSlot(s, B, "side-1", out var e)!;
        Assert.Null(e);
        Assert.NotNull(placed.Design);
    }

    [Fact]
    public void PickingATableCase_DropsTheModel()
    {
        var next = CaseSetupRules.WithCase(Setup(), "lian-li-o11-vision", "dual", "", out var e)!;
        Assert.Null(e);
        Assert.Null(next.Design);
        Assert.Null(CaseSetupRules.WithCase(null, CaseTemplates.DesignCaseId, "dual", "", out e));
    }

    [Fact]
    public void Validate_RefusesAModelThatDoesNotMatch()
    {
        var s = Setup();
        Assert.NotNull(CaseSetupRules.Validate(s with { Design = null }));
        Assert.NotNull(CaseSetupRules.Validate(s with { CaseId = "custom" }));
        Assert.NotNull(CaseSetupRules.Validate(s with { Radiator = "" }));
        Assert.NotNull(CaseSetupRules.Validate(s with { Template = "tower" }));
        Assert.NotNull(CaseSetupRules.Validate(s with { Design = s.Design! with { WidthMm = 9999 } }));
    }

    [Fact]
    public void Sanitize_RepairsOrDropsABadModel()
    {
        var s = Setup(new CaseSetup("custom", "dual", "", new() { [A] = "side-1" }));
        var repaired = CaseSetupRules.Sanitize(s with { Design = s.Design! with { RamSticks = 40 } }, out var notes)!;
        Assert.Equal(8, repaired.Design!.RamSticks);
        Assert.Equal("side-1", repaired.Slots[A]);
        Assert.Contains("repaired", notes);
        var dropped = CaseSetupRules.Sanitize(s with { Design = s.Design! with { Mounts = null! } }, out notes)!;
        Assert.Null(dropped.Design);
        Assert.Equal(CaseTemplates.CustomCaseId, dropped.CaseId);
        Assert.Null(CaseSetupRules.Validate(dropped));
        Assert.Contains("dropped the AI case model", notes);
        var orphan = CaseSetupRules.Sanitize(s with { Design = null }, out _)!;
        Assert.Equal(CaseTemplates.CustomCaseId, orphan.CaseId);
        Assert.Null(CaseSetupRules.Validate(orphan));
    }

    // ---- Settings and the pipe ----

    [Fact]
    public void Settings_RoundTrip()
    {
        var dir = Path.Combine(Path.GetTempPath(), "gust-design-" + Guid.NewGuid().ToString("N"));
        try
        {
            var log = new FileLog(Path.Combine(dir, "logs"), "gust", "[test]", new FakeClock());
            var store = new SettingsStore(Path.Combine(dir, "settings.json"), log);
            var s = Setup(new CaseSetup("custom", "dual", "", new() { [A] = "side-2" }));
            store.Save(GustSettings.Default with { Case = s });
            var back = store.Load().Case!;
            Assert.Equal(CaseDesignRules.Serialize(s.Design!), CaseDesignRules.Serialize(back.Design!));
            Assert.Equal("side-2", back.Slots[A]);
            // A table case writes no design field, so the file looks as before.
            store.Save(GustSettings.Default with { Case = new CaseSetup("custom", "tower", "", []) });
            Assert.DoesNotContain("design", File.ReadAllText(Path.Combine(dir, "settings.json")), StringComparison.OrdinalIgnoreCase);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void Pipe_SetCaseDesign_RoundTripsAndRefusesBadValues()
    {
        var line = MessageCodec.Encode(new SetCaseDesign(MessageCodec.ProtocolVersion, O11()));
        var back = Assert.IsType<SetCaseDesign>(MessageCodec.Decode(line, out var error));
        Assert.Null(error);
        Assert.Equal(CaseDesignRules.Serialize(O11()), CaseDesignRules.Serialize(back.Design));
        Assert.Null(MessageCodec.Decode(line.Replace("\"widthMm\":305", "\"widthMm\":9999"), out error));
        Assert.Contains("out of range", error);
        Assert.Null(MessageCodec.Decode(line.Replace("\"widthMm\":305,", ""), out _));
        Assert.Null(MessageCodec.Decode($$"""{"type":"setCaseDesign","v":{{MessageCodec.ProtocolVersion}},"design":null}""", out _));
    }

    [Fact]
    public void Pipe_StateCarriesTheModel_AndTheLargestOneIsSmall()
    {
        var mounts = new List<DesignMount>();
        foreach (var face in new[] { "front", "top", "bottom", "side", "rear" })
            for (var i = 0; i < 12 && mounts.Count < CaseDesignRules.MaxMounts; i++)
                mounts.Add(new DesignMount(face, 80, 100 + 100 * (i % 2), 100 + 100 * (i / 2), 100 + 100 * (i % 6)));
        var big = Clean(O11() with { CaseName = new string('€', CaseDesignRules.MaxName), HeightMm = 750, DepthMm = 750, WidthMm = 400, Mounts = mounts }, out _);
        var state = TestStates.Basic() with { Case = CaseSetupRules.WithDesign(null, big, out _)! };
        var line = MessageCodec.Encode(state);
        Assert.True(Encoding.UTF8.GetByteCount(line) < MessageCodec.MaxLineBytes / 4, $"{Encoding.UTF8.GetByteCount(line)} bytes");
        var back = Assert.IsType<State>(MessageCodec.Decode(line, out var error));
        Assert.Null(error);
        Assert.Equal(big.Mounts.Count, back.Case!.Design!.Mounts.Count);
    }

    // ---- Placing fans ----

    private static State Fans(int quads, CaseSetup setup)
    {
        var controllers = Enumerable.Range(1, quads)
            .Select(q => TestStates.Controller($"quad-{q}", [.. Enumerable.Range(1, 5).Select(i => TestStates.Port(i, 1500))]))
            .ToList();
        return TestStates.Basic() with { Controllers = controllers, Case = setup };
    }

    [Fact]
    public void PlaceAll_FillsRadiatorSlotsFirst()
    {
        var cmds = TrayCommands.PlaceAll(Fans(1, Setup())).Cast<SetFanSlot>().ToList();
        Assert.Equal(["side-1", "side-2", "side-3", "bottom-1", "bottom-2"], cmds.Select(c => c.Slot));
        Assert.Equal(["tt|quad-1|1", "tt|quad-1|2", "tt|quad-1|3", "tt|quad-1|4", "tt|quad-1|5"], cmds.Select(c => c.FanKey));
    }

    [Fact]
    public void PlaceAll_StopsAtTheModelsSlots_AndKeepsPlacedFans()
    {
        var setup = CaseSetupRules.WithSlot(Setup(), "tt|quad-2|5", "side-1", out _)!;
        var cmds = TrayCommands.PlaceAll(Fans(2, setup)).Cast<SetFanSlot>().ToList();
        Assert.Equal(6, cmds.Count); // 7 slots, one taken
        Assert.DoesNotContain(cmds, c => c.FanKey == "tt|quad-2|5" || c.Slot == "side-1");
        Assert.Equal(["side-2", "side-3"], cmds.Take(2).Select(c => c.Slot));
    }

    [Fact]
    public void UseDesign_SavesTheModelThenPlaces_AndSaysNothingTwice()
    {
        var state = Fans(1, new CaseSetup("custom", "tower", "", []));
        var cmds = TrayCommands.UseDesign(state, O11());
        Assert.IsType<SetCaseDesign>(cmds[0]);
        Assert.Equal(["side-1", "side-2", "side-3", "bottom-1", "bottom-2"], cmds.Skip(1).Cast<SetFanSlot>().Select(c => c.Slot));
        // Applied in order, as the service does it, the commands give a valid setup with every fan placed.
        var setup = state.Case;
        foreach (var c in cmds)
        {
            string? error = null;
            setup = c switch
            {
                SetCaseDesign d => CaseSetupRules.WithDesign(setup, d.Design, out error),
                SetFanSlot f => CaseSetupRules.WithSlot(setup, f.FanKey, f.Slot, out error),
                _ => setup,
            };
            Assert.Null(error);
        }
        Assert.Equal(5, setup!.Slots.Count);
        Assert.Empty(TrayCommands.UseDesign(state with { Case = setup }, O11()));
        Assert.Throws<ArgumentException>(() => TrayCommands.UseDesign(state, O11() with { WidthMm = 1 }));
    }
}
