using System.Text.Json;
using Dependinator.UI.Modeling.Dtos;
using Dependinator.UI.Modeling.Models;
using Dependinator.UI.Modeling.Sharing;
using Dependinator.UI.Shared;
using Dependinator.UI.Shared.Types;

namespace Dependinator.UI.Tests.Models;

// The user's part of a model as the texts of its two files (rules, layout): what is written,
// that a model made from the code alone gets it back, and what a merge can do to the texts.
public class ModelFilesTests
{
    const string RulesHeader = """{"dependinator":"rules","version":1}""";
    const string LayoutHeader = """{"dependinator":"layout","version":1}""";

    [Fact]
    public void Of_ShouldWriteOnlyHeaders_WhenTheUserSetNothing()
    {
        var files = ModelFiles.Of(Parsed());

        Assert.Equal(RulesHeader + "\n", files.Rules);
        Assert.Equal(LayoutHeader + "\n", files.Layout);
    }

    [Fact]
    public void Of_ShouldWriteOneSortedLinePerSubject()
    {
        var files = ModelFiles.Of(Edited());

        Assert.Equal(
            """
            {"dependinator":"layout","version":1}
            {"option":"includeTestProjects"}
            {"source":"src/App.slnx","included":true,"shownIn":"Web"}
            {"in":"App","zoom":0.25,"offset":[10.5,-20],"nodes":{"App.Core":[120,40,200,100],"App.Note":[0,300,60,60],"App.UI":[400,40,200,100]}}
            {"node":"App.Core","alias":"The core","color":"teal","icon":"Azure/Storage","iconColor":"red"}
            {"node":"App.Note","drawn":"note","parent":"App","type":"None","text":"Start <here>","baseColor":"yellow"}
            {"node":"App.UI","visibility":"Hidden"}
            {"line":["App.UI","App.Core"],"bends":[[310,90],[310,140]],"label":"reads","about":"the model","at":0.3}
            {"link":["App.Note","App.Core"],"type":"None"}

            """,
            files.Layout,
            ignoreLineEndingDifferences: true
        );
        Assert.Equal(
            """
            {"dependinator":"rules","version":1}
            {"rule":"layers","nodes":["App.UI","App.Core","App.Shared"]}
            {"rule":"must_not_use","nodes":["App.Core","App.UI"],"why":"Core ships without the UI"}
            {"rule":"no_cycles","nodes":["App.Core"]}
            {"allow":"layers","nodes":["App.UI","App.Core","App.Shared"],"source":"App.Core.B","target":"App.UI.C","why":"Later"}
            {"allow":"must_not_use","nodes":["App.Core","App.UI"],"source":"App.Core.A","target":"App.UI.Log","why":"Move Log","fix":true}
            {"cycle":"App","members":["App.Core","App.UI"],"why":"By design"}
            {"dismissed":"only_may_use","nodes":["App.UI","App.Core"],"why":"No"}

            """,
            files.Rules,
            ignoreLineEndingDifferences: true
        );
    }

    [Fact]
    public void Of_ShouldGiveTheSameText_WhateverTheOrderInTheModel()
    {
        var model = Edited();
        var reversed = model with
        {
            Nodes = [.. model.Nodes.Reverse()],
            Lines = [.. model.Lines.Reverse()],
            Rules = [.. model.Rules.Reverse()],
            KindRules = [.. model.KindRules.Reverse()],
            AllowedViolations = [.. model.AllowedViolations.Reverse()],
        };

        Assert.Equal(ModelFiles.Of(model), ModelFiles.Of(reversed));
    }

    [Fact]
    public void ApplyTo_ShouldGiveAModelOfTheCodeAloneWhatTheUserSet()
    {
        var edited = Edited();

        var applied = ModelFiles.Of(edited).ApplyTo(Parsed() with { WorkspaceSources = [FoundSource()] });

        Assert.Equal(Json(edited), Json(applied));
        Assert.Equal(ModelFiles.Of(edited), ModelFiles.Of(applied));
    }

    [Fact]
    public void ApplyTo_ShouldTakeAwayWhatTheTextsDoNotHave()
    {
        var applied = new ModelFiles("", "").ApplyTo(Edited());

        var app = applied.Nodes.Single(n => n.Name == "App");
        var core = applied.Nodes.Single(n => n.Name == "App.Core");
        var ui = applied.Nodes.Single(n => n.Name == "App.UI");
        Assert.False(app.IsChildrenLayoutCustomized);
        Assert.True(app.IsChildrenLayoutRequired);
        Assert.Null(core.Alias);
        Assert.Null(core.CustomColor);
        Assert.Null(ui.Visibility);
        Assert.False(ui.IsUserSetHidden);
        Assert.Null(applied.Nodes.Single(n => n.Name == "App.UI.View").ParentVisibility);
        Assert.DoesNotContain(applied.Nodes, n => n.IsManual);
        Assert.DoesNotContain(applied.Links, l => l.IsManual);
        Assert.Empty(applied.Lines);
        Assert.Empty(applied.Rules);
        Assert.Empty(applied.KindRules);
        Assert.Empty(applied.AllowedViolations);
        Assert.Empty(applied.AcceptedCycles);
        Assert.False(applied.IncludeTestProjects);
        // The parsed part is the model's
        Assert.Contains(applied.Links, l => l is { SourceName: "App.UI", TargetName: "App.Core" });
        Assert.Equal("A parsed comment", core.Properties.Description);
    }

    [Fact]
    public void ApplyTo_ShouldKeepWhatTheLayoutAndTheParseMadeOfALine()
    {
        var id = LineId.From("App.UI", "App.Core").Value;
        var model = Parsed() with
        {
            Lines =
            [
                new LineDto
                {
                    LineId = id,
                    SegmentPoints = [new Pos(1, 2)],
                    IsSegmentsUserSet = false,
                    Description = "Parsed",
                },
            ],
        };

        var noText = new ModelFiles("", "").ApplyTo(model);
        var labelled = new ModelFiles("", """{"line":["App.UI","App.Core"],"label":"reads"}""").ApplyTo(model);

        Assert.Equal(Json(model), Json(noText));
        var line = Assert.Single(labelled.Lines);
        Assert.Equal([new Pos(1, 2)], line.SegmentPoints);
        Assert.False(line.IsSegmentsUserSet);
        Assert.Equal("Parsed", line.Description);
        Assert.Equal("reads", line.Label);
        Assert.Equal("App.UI", line.Source);
    }

    [Fact]
    public void ApplyTo_ShouldPlaceAnewAChildTheTextDoesNotPlace_WhenTheModelHadItsOwnLayout()
    {
        var layout = """{"in":"App","nodes":{"App.Core":[120,40,200,100]}}""";

        var applied = new ModelFiles("", layout).ApplyTo(Parsed());

        var app = applied.Nodes.Single(n => n.Name == "App");
        Assert.True(app.IsChildrenLayoutCustomized);
        Assert.True(app.IsChildrenLayoutRequired);
        Assert.Equal(new Rect(120, 40, 200, 100), applied.Nodes.Single(n => n.Name == "App.Core").Boundary);
        Assert.Null(applied.Nodes.Single(n => n.Name == "App.UI").Boundary);
    }

    [Fact]
    public void ApplyTo_ShouldKeepThePlaceOfAChildTheTextDoesNotPlace_WhenTheModelHadTheContainerArranged()
    {
        var model = Parsed();
        model = model with
        {
            Nodes = [.. model.Nodes.Select(n => n.Name == "App" ? n with { IsChildrenLayoutCustomized = true } : n)],
        };
        var ui = model.Nodes.Single(n => n.Name == "App.UI").Boundary;

        var applied = new ModelFiles("", """{"in":"App","nodes":{"App.Core":[120,40,200,100]}}""").ApplyTo(model);

        Assert.False(applied.Nodes.Single(n => n.Name == "App").IsChildrenLayoutRequired);
        Assert.Equal(ui, applied.Nodes.Single(n => n.Name == "App.UI").Boundary);
    }

    [Fact]
    public void ApplyTo_ShouldPassWhatAHiddenNodeIsToAllThatIsInIt()
    {
        var layout = """
            {"node":"App","visibility":"Dimmed"}
            {"node":"App.UI","visibility":"Hidden"}
            """;

        var applied = new ModelFiles("", layout).ApplyTo(Parsed());

        // The outermost one decides (Node.Visibility)
        Assert.Null(applied.Nodes.Single(n => n.Name == "App").ParentVisibility);
        Assert.Equal("Dimmed", applied.Nodes.Single(n => n.Name == "App.UI").ParentVisibility);
        Assert.Equal("Hidden", applied.Nodes.Single(n => n.Name == "App.UI").Visibility);
        Assert.Equal("Dimmed", applied.Nodes.Single(n => n.Name == "App.UI.View").ParentVisibility);
        Assert.True(applied.Nodes.Single(n => n.Name == "App.UI.View").IsParentSetHidden);
    }

    [Fact]
    public void ApplyTo_ShouldLeaveOutWhatIsAboutCodeTheModelDoesNotHave()
    {
        var layout = """
            {"in":"Gone","nodes":{"Gone.A":[0,0,100,100]}}
            {"in":"App","nodes":{"App.Core":[120,40,200,100],"App.Gone":[0,0,100,100]}}
            {"node":"Gone","alias":"Old"}
            {"node":"Gone.Note","drawn":"note","parent":"Gone","type":"None"}
            {"line":["App.UI","Gone"],"label":"old"}
            {"link":["App.UI","Gone"],"type":"None"}
            """;

        var applied = new ModelFiles("", layout).ApplyTo(Parsed());

        Assert.Equal(Parsed().Nodes.Select(n => n.Name), applied.Nodes.Select(n => n.Name));
        Assert.Empty(applied.Lines);
        Assert.DoesNotContain(applied.Links, l => l.IsManual);
    }

    [Fact]
    public void ApplyTo_ShouldAddADrawnNodeInsideADrawnNode()
    {
        var layout = """
            {"node":"App.Box.Note","drawn":"note","parent":"App.Box","type":"None","text":"Inner"}
            {"node":"App.Box","drawn":"node","parent":"App","type":"None"}
            """;

        var applied = new ModelFiles("", layout).ApplyTo(Parsed());

        var note = applied.Nodes.Single(n => n.Name == "App.Box.Note");
        Assert.True(note is { IsManual: true, IsNote: true, ParentName: "App.Box" });
        Assert.Equal("Inner", note.Properties.Description);
        Assert.True(applied.Nodes.Single(n => n.Name == "App.Box") is { IsManual: true, IsNote: false });
    }

    [Fact]
    public void Read_ShouldTakeBothSidesOfAMerge_AndTheLastLineForASubject()
    {
        // What `merge=union` leaves of two branches, and a merge without it (conflict markers)
        var layout = """
            {"dependinator":"layout","version":1}
            <<<<<<< HEAD
            {"node":"App.Core","alias":"Ours"}
            {"node":"App.UI","alias":"Only ours"}
            =======
            {"dependinator":"layout","version":1}
            {"node":"App.Core","alias":"Theirs"}
            {"node":"App","alias":"Only theirs"}
            >>>>>>> branch
            {"node":"App.UI.View","alias":"Half a li
            not json at all
            {"line":["one end"],"label":"x"}
            {"node":7}
            """;

        var applied = new ModelFiles("", layout).ApplyTo(Parsed());

        Assert.Equal("Theirs", applied.Nodes.Single(n => n.Name == "App.Core").Alias);
        Assert.Equal("Only ours", applied.Nodes.Single(n => n.Name == "App.UI").Alias);
        Assert.Equal("Only theirs", applied.Nodes.Single(n => n.Name == "App").Alias);
        Assert.Null(applied.Nodes.Single(n => n.Name == "App.UI.View").Alias);
        // Written again it is sorted, with one line per subject
        Assert.Equal(
            """
            {"dependinator":"layout","version":1}
            {"node":"App","alias":"Only theirs"}
            {"node":"App.Core","alias":"Theirs"}
            {"node":"App.UI","alias":"Only ours"}

            """,
            ModelFiles.Of(applied).Layout,
            ignoreLineEndingDifferences: true
        );
    }

    [Fact]
    public void Read_ShouldTakeTheLastRuleLineOfAMerge()
    {
        var rules = """
            {"rule":"must_not_use","nodes":["App.Core","App.UI"],"why":"Ours"}
            {"rule":"must_not_use","nodes":["App.Core","App.UI"],"why":"Theirs"}
            {"cycle":"App","members":["App.UI","App.Core"],"why":"Ours"}
            {"cycle":"App","members":["App.Core","App.UI"],"why":"Theirs","fix":true}
            """;

        var applied = new ModelFiles(rules, "").ApplyTo(Parsed());

        Assert.Equal("Theirs", Assert.Single(applied.Rules).Reason);
        Assert.True(Assert.Single(applied.AcceptedCycles) is { Reason: "Theirs", IsToFix: true });
    }

    [Fact]
    public void Of_ShouldKeepTheLinesOfAKindItDoesNotKnow()
    {
        var previous = new ModelFiles(
            """
            {"rule":"name_pattern","nodes":["*.Tests"],"why":"A newer version's rule"}
            {"budget":"App.Core","max":10}
            """,
            """
            {"pin":"App.Core","at":[1,2]}
            """
        );

        var files = ModelFiles.Of(Edited(), previous);
        var again = ModelFiles.Of(files.ApplyTo(Parsed()), files);

        Assert.Contains("""{"rule":"name_pattern","nodes":["*.Tests"],"why":"A newer version's rule"}""", files.Rules);
        Assert.Contains("""{"budget":"App.Core","max":10}""", files.Rules);
        Assert.Contains("""{"pin":"App.Core","at":[1,2]}""", files.Layout);
        Assert.Equal(files, again);
    }

    // A zoom of 0 would divide by zero where the nodes are placed.
    [Theory]
    [InlineData("0")]
    [InlineData("-0.5")]
    public void ApplyTo_ShouldLeaveOutAZoomNoContainerCanHave(string zoom)
    {
        var files = new ModelFiles(
            "",
            """{"in":"App","zoom":ZOOM,"nodes":{"App.Core":[5,6,70,80]}}""".Replace("ZOOM", zoom)
        );

        var applied = files.ApplyTo(Parsed());

        Assert.True(applied.Nodes.Single(n => n.Name == "App") is { IsChildrenLayoutCustomized: true, Zoom: null });
    }

    [Fact]
    public void Read_ShouldTakeAValueOfTheWrongTypeAsNotSet()
    {
        var files = new ModelFiles(
            """
            {"rule":"must_not_use","nodes":["App.Core",null]}
            {"rule":"must_not_use","nodes":["App.Core","App.UI"],"why":7,"fix":"yes"}
            {"cycle":"App","members":"App.Core"}
            {"cycle":null}
            """,
            """
            {"node":"App.Core","alias":5,"color":"teal","visibility":true}
            {"in":"App","zoom":"1","offset":[1,"2"],"nodes":{"App.Core":"here","App.UI":[1,2,3],"App.Shared":[5,6,70,80]}}
            {"in":"App.UI","nodes":[1,2]}
            {"line":[null,"App.Core"],"label":"x"}
            {"line":["App.UI","App.Core"],"bends":[[1],"x",[3,4]],"label":7,"at":"here"}
            {"source":"src/App.slnx","included":"yes"}
            """
        );

        var applied = files.ApplyTo(Parsed());
        var again = ModelFiles.Of(applied, files);

        var app = applied.Nodes.Single(n => n.Name == "App");
        Assert.True(app is { IsChildrenLayoutCustomized: true, Zoom: null, Offset: null });
        Assert.Equal(new Rect(5, 6, 70, 80), applied.Nodes.Single(n => n.Name == "App.Shared").Boundary);
        Assert.True(applied.Nodes.Single(n => n.Name == "App.Core") is { Alias: null, CustomColor: "teal" });
        Assert.Equal([new Pos(3, 4)], Assert.Single(applied.Lines).SegmentPoints);
        Assert.Equal("", Assert.Single(applied.Rules).Reason);
        Assert.Empty(Assert.Single(applied.AcceptedCycles).Members);
        Assert.DoesNotContain("\"x\"", again.Layout);
        Assert.Equal(again, ModelFiles.Of(again.ApplyTo(Parsed()), again));
    }

    [Fact]
    public void Of_ShouldKeepWhatANewerVersionWroteOnALineItKnows()
    {
        var previous = new ModelFiles(
            """{"rule":"must_not_use","nodes":["App.Core","App.UI"],"why":"Old","owner":"team-a"}""",
            """
            {"option":"showExternals"}
            {"node":"App.Core","alias":"Old","pinned":true}
            {"in":"App","nodes":{},"grid":40}
            """
        );

        var files = ModelFiles.Of(Edited(), previous);

        Assert.Contains("\"why\":\"Core ships without the UI\",\"owner\":\"team-a\"}", files.Rules);
        Assert.Contains("""{"option":"showExternals"}""", files.Layout);
        Assert.Contains("\"alias\":\"The core\"", files.Layout);
        Assert.Contains("\"pinned\":true}", files.Layout);
        Assert.Contains("\"grid\":40}", files.Layout);
        Assert.Equal(files, ModelFiles.Of(Edited(), files));
    }

    [Fact]
    public void Of_ShouldKeepWhatANewerVersionWrote_WhenThisVersionHasNothingToSayOnTheLine()
    {
        var previous = new ModelFiles(
            "",
            """
            {"in":"App.UI","nodes":{"App.UI.View":[1,2,3,4]},"grid":40}
            {"node":"App.Shared","alias":"Cleared since","pinned":true}
            {"node":"App.OldNote","drawn":"note","parent":"App","type":"None","pinned":true}
            {"line":["App.Core","App.UI"],"inherits":true,"label":"Cleared since","weight":2}
            """
        );

        var layout = ModelFiles.Of(Edited(), previous, keepMissing: false).Layout;

        Assert.Contains("""{"in":"App.UI","grid":40}""", layout);
        Assert.Contains("""{"node":"App.Shared","pinned":true}""", layout);
        Assert.Contains("""{"line":["App.Core","App.UI"],"inherits":true,"weight":2}""", layout);
        Assert.DoesNotContain("App.OldNote", layout); // A drawn node the user removed
        // The line of App.UI has no places: the container stays the layout's
        var ui = new ModelFiles("", layout).ApplyTo(Parsed()).Nodes.Single(n => n.Name == "App.UI");
        Assert.True(ui is { IsChildrenLayoutCustomized: false, IsChildrenLayoutRequired: false });
        Assert.Equal(layout, ModelFiles.Of(Edited(), new ModelFiles("", layout), keepMissing: false).Layout);
    }

    [Fact]
    public void ApplyTo_ShouldKeepAutomaticBends_WhenTheTextIsOfTheModelItself()
    {
        var edited = Edited();
        var model = edited with
        {
            // A place the layout made to a fraction, written as a whole number
            Nodes =
            [
                .. edited.Nodes.Select(n =>
                    n.Name == "App.Core" ? n with { Boundary = new Rect(120.4, 40, 200, 99.6) } : n
                ),
            ],
            Lines =
            [
                new LineDto
                {
                    LineId = LineId.From("App.Core", "App.Shared").Value,
                    SegmentPoints = [new Pos(1, 2)],
                    IsSegmentsUserSet = false,
                },
            ],
        };

        var applied = ModelFiles.Of(model).ApplyTo(model);

        Assert.Equal([new Pos(1, 2)], Assert.Single(applied.Lines).SegmentPoints);
    }

    [Fact]
    public void Of_ShouldNameALineOfASavedModelAsTheOldTextDoes()
    {
        // A saved model has only the id of a routed line without a label, and no link runs
        // between these two to find it by
        var saved = Parsed() with
        {
            Lines =
            [
                new LineDto
                {
                    LineId = LineId.FromInheritance("App.Shared", "App.Core").Value,
                    SegmentPoints = [new Pos(7, 8)],
                    IsSegmentsUserSet = true,
                },
            ],
        };
        var previous = new ModelFiles("", """{"line":["App.Shared","App.Core"],"inherits":true,"bends":[[1,2]]}""");

        Assert.DoesNotContain("line", ModelFiles.Of(saved).Layout);
        Assert.Contains(
            """{"line":["App.Shared","App.Core"],"inherits":true,"bends":[[7,8]]}""",
            ModelFiles.Of(saved, previous).Layout
        );
    }

    // The bends are around the nodes where they are: a teammate needs the places too
    [Fact]
    public void Of_ShouldWriteThePlacesOfAContainer_WhenALineInItIsBent()
    {
        var model = Parsed() with
        {
            Lines =
            [
                new LineDto
                {
                    LineId = LineId.From("App.UI", "App.Core").Value,
                    SegmentPoints = [new Pos(7, 8)],
                    IsSegmentsUserSet = true,
                    Ends = new("App.UI", "App.Core", false),
                },
            ],
        };

        var files = ModelFiles.Of(model);

        Assert.Contains(
            """{"in":"App","nodes":{"App.Core":[60,60,100,100],"App.Shared":[380,60,100,100],"App.UI":[220,60,100,100]}}""",
            files.Layout
        );
        Assert.DoesNotContain("\"in\":\"App.UI\"", files.Layout);

        // The container is then arranged for who reads the file, and the text stays the same
        var applied = files.ApplyTo(Parsed());
        Assert.True(applied.Nodes.Single(n => n.Name == "App").IsChildrenLayoutCustomized);
    }

    // Two people changed different things since the same text: both changes are kept
    [Fact]
    public void MergedWith_ShouldKeepWhatEachSideChanged()
    {
        var origin = ModelFiles.Of(Edited());
        var ours = new ModelFiles(
            origin.Rules,
            origin.Layout.Replace("\"alias\":\"The core\"", "\"alias\":\"Our core\"")
                + """{"node":"App.Shared","alias":"Ours"}"""
                + "\n"
        );
        var theirLines = origin.Layout.Split('\n').Where(l => !l.Contains("\"line\"")).ToList();
        var theirs = new ModelFiles(
            origin.Rules + """{"rule":"must_not_use","nodes":["App.Core","App.Shared"]}""" + "\n",
            string.Join('\n', theirLines) + """{"node":"App.UI","alias":"Theirs"}""" + "\n"
        );
        Assert.Contains("\"alias\":\"The core\"", origin.Layout);
        Assert.Contains("\"line\"", origin.Layout);

        var merged = ours.MergedWith(origin, theirs);

        Assert.Contains("\"alias\":\"Our core\"", merged.Layout); // Changed here
        Assert.Contains("""{"node":"App.Shared","alias":"Ours"}""", merged.Layout); // Added here
        Assert.Contains("""{"node":"App.UI","alias":"Theirs"}""", merged.Layout); // Added there
        Assert.DoesNotContain("\"line\"", merged.Layout); // Removed there
        Assert.Contains("must_not_use", merged.Rules);
        // In the order the files are written in
        Assert.Equal(merged, ModelFiles.Of(merged.ApplyTo(Edited()), merged));
    }

    // Changed on both sides: this side's is kept. Removed here and changed there: it stays removed
    [Fact]
    public void MergedWith_ShouldTakeThisSide_WhenBothChangedTheSameThing()
    {
        var header = LayoutHeader + "\n";
        var origin = new ModelFiles(
            RulesHeader + "\n",
            header + """{"node":"A","alias":"1"}""" + "\n" + """{"node":"B","alias":"1"}""" + "\n"
        );
        var ours = origin with { Layout = header + """{"node":"A","alias":"ours"}""" + "\n" };
        var theirs = origin with
        {
            Layout = header + """{"node":"A","alias":"theirs"}""" + "\n" + """{"node":"B","alias":"theirs"}""" + "\n",
        };

        var merged = ours.MergedWith(origin, theirs);

        Assert.Equal(header + """{"node":"A","alias":"ours"}""" + "\n", merged.Layout);
    }

    [Fact]
    public void Of_ShouldLeaveThePlacesOfMemberRowsToTheirCard()
    {
        var model = Parsed();
        model = model with
        {
            Nodes =
            [
                .. model.Nodes.Select(n => n.Name == "App.UI.View" ? n with { IsChildrenLayoutCustomized = true } : n),
                Node("App.UI.View.Run()", "App.UI.View", new Rect(0, 16, 200, 16), "MethodMember"),
                Node("App.UI.View.Inner", "App.UI.View", new Rect(20, 200, 100, 100), "Type"),
            ],
        };

        var layout = ModelFiles.Of(model).Layout;

        Assert.Contains("""{"in":"App.UI.View","nodes":{"App.UI.View.Inner":[20,200,100,100]}}""", layout);
    }

    [Fact]
    public void ApplyTo_ShouldDropTheAutomaticBendsOfAContainerTheTextArranges()
    {
        var model = Parsed() with
        {
            Lines =
            [
                new LineDto
                {
                    LineId = LineId.From("App.UI", "App.Core").Value,
                    SegmentPoints = [new Pos(1, 2)],
                    IsSegmentsUserSet = false,
                    Description = "Parsed",
                    Ends = new("App.UI", "App.Core", false),
                },
                new LineDto
                {
                    LineId = LineId.From("App.UI.View", "App.UI").Value,
                    SegmentPoints = [new Pos(3, 4)],
                    IsSegmentsUserSet = false,
                    Ends = new("App.UI.View", "App.UI", false),
                },
            ],
        };

        var applied = new ModelFiles("", """{"in":"App","nodes":{"App.Core":[120,40,200,100]}}""").ApplyTo(model);

        // The line between App's children loses its bend and keeps what the parse said; the
        // line inside App.UI, which the text leaves alone, keeps its bend
        Assert.Equal(2, applied.Lines.Count);
        Assert.True(applied.Lines[0] is { SegmentPoints.Count: 0, Description: "Parsed" });
        Assert.Equal([new Pos(3, 4)], applied.Lines[1].SegmentPoints);
    }

    // What the user can look at and remove by hand: the nodes the text says something about
    // and the model does not have
    [Fact]
    public void MissingIn_ShouldNameTheNodesTheModelDoesNotHave_AndWithoutMissingRemoveTheirLines()
    {
        var model = Edited();
        var text =
            ModelFiles.Of(model).Layout
            + """
                {"in":"App","nodes":{"App.Core":[1,1,1,1],"App.Gone":[500,40,200,100]}}
                {"in":"Gone","nodes":{"Gone.A":[0,0,100,100]}}
                {"node":"Gone","alias":"Old"}
                {"node":"Gone.Note","drawn":"note","parent":"Gone","type":"None"}
                {"line":["App.UI","Other"],"label":"old"}
                {"link":["App.UI","Gone"],"type":"None"}
                {"node":"App.Core","alias":"Kept","newer":"a newer version's"}
                {"newerKind":"kept as it is"}

                """;

        var missing = LayoutFile.MissingIn(text, model);
        var cleaned = LayoutFile.WithoutMissing(text, model);

        Assert.Equal(["App.Gone", "Gone", "Gone.A", "Gone.Note", "Other"], missing);
        Assert.Empty(LayoutFile.MissingIn(cleaned, model));
        Assert.DoesNotContain("Gone", cleaned);
        Assert.DoesNotContain("Other", cleaned);
        // What is about code that is there stays as the text has it, a newer version's too
        Assert.Contains("\"App.Core\":[1,1,1,1]", cleaned);
        Assert.Contains("\"newer\":\"a newer version's\"", cleaned);
        Assert.Contains("""{"newerKind":"kept as it is"}""", cleaned);
        Assert.Equal(cleaned, LayoutFile.WithoutMissing(cleaned, model));

        // Only the named ones: what went missing after the user saw the list stays
        var some = LayoutFile.WithoutMissing(text, model, ["App.Gone", "Other"]);
        Assert.Equal(["Gone", "Gone.A", "Gone.Note"], LayoutFile.MissingIn(some, model));
        Assert.DoesNotContain("App.Gone", some);
        Assert.Contains("\"App.Core\":[1,1,1,1]", some);
        Assert.Contains("""{"node":"Gone","alias":"Old"}""", some);
    }

    [Fact]
    public void Of_ShouldKeepWhatIsAboutMissingCode_UntilToldToDropIt()
    {
        var previous = new ModelFiles(
            "",
            """
            {"in":"App","nodes":{"App.Core":[1,1,1,1],"App.Gone":[500,40,200,100]}}
            {"in":"Gone","nodes":{"Gone.A":[0,0,100,100]}}
            {"node":"App.UI","alias":"Removed by the user"}
            {"node":"Gone","alias":"Old"}
            {"node":"Gone.Note","drawn":"note","parent":"Gone","type":"None"}
            {"node":"App.OldNote","drawn":"note","parent":"App","type":"None"}
            {"line":["App.UI","Gone"],"label":"old"}
            {"line":["App.Core","App.UI"],"label":"Removed by the user"}
            {"link":["App.UI","Gone"],"type":"None"}
            """
        );

        var kept = ModelFiles.Of(Edited(), previous).Layout;
        var dropped = ModelFiles.Of(Edited(), previous, keepMissing: false).Layout;

        Assert.Contains("\"App.Gone\":[500,40,200,100]", kept);
        Assert.Contains("\"App.Core\":[120,40,200,100]", kept); // The model's place, not the old text's
        Assert.Contains("""{"in":"Gone","nodes":{"Gone.A":[0,0,100,100]}}""", kept);
        Assert.Contains("""{"node":"Gone","alias":"Old"}""", kept);
        Assert.Contains("""{"node":"Gone.Note","drawn":"note","parent":"Gone","type":"None"}""", kept);
        Assert.Contains("""{"line":["App.UI","Gone"],"label":"old"}""", kept);
        Assert.Contains("""{"link":["App.UI","Gone"],"type":"None"}""", kept);
        // The code is there, so the model says what the user wants
        Assert.DoesNotContain("Removed by the user", kept);
        Assert.DoesNotContain("App.OldNote", kept);

        Assert.Equal(ModelFiles.Of(Edited()).Layout, dropped);
    }

    [Fact]
    public void Of_ShouldNameARoutedLineByItsEnds_WhenTheModelMadeTheDto()
    {
        using var model = new ModelMgr(new StateMgr()).UseModel();
        var source = new Node("Source", model.Root);
        var target = new Node("Target", model.Root);
        model.Root.AddChild(source);
        model.Root.AddChild(target);
        model.TryAddNode(source);
        model.TryAddNode(target);
        var line = new Line(source, target, isInheritance: true);
        line.SetSegmentPoints([new Pos(10, 20)]);
        line.IsSegmentsUserSet = true;
        model.TryAddLine(line);

        var dto = model.SerializeToDto();

        Assert.Contains(
            """{"line":["Source","Target"],"inherits":true,"bends":[[10,20]]}""",
            ModelFiles.Of(dto).Layout
        );
        // The ends are not saved: a saved model is the text it was
        Assert.DoesNotContain("Ends", JsonSerializer.Serialize(dto));
        var applied = ModelFiles.Of(dto).ApplyTo(dto with { Lines = [] });
        Assert.Equal(line.Id.Value, Assert.Single(applied.Lines).LineId);
    }

    static string Json(ModelDto model) => JsonSerializer.Serialize(model);

    static NodeDto Node(string name, string parent, Rect? boundary = null, string type = "Namespace") =>
        new()
        {
            Name = name,
            ParentName = parent,
            Type = type,
            Boundary = boundary,
            Color = "blue",
        };

    // A model as a parse and the layout make it of the code: nothing set by the user.
    // A model that was read (a saved one, a cloud copy) has its lines by id alone, a hash of
    // their ends: the lines the user bent are found among the pairs the links run between
    [Fact]
    public void Of_ShouldNameTheBentLinesOfAModelThatWasRead()
    {
        var model = Parsed() with
        {
            Links = [new LinkDto("App.UI.View", "App.Core", "Type")],
            Lines =
            [
                new LineDto
                {
                    LineId = LineId.From("App.UI", "App.Core").Value,
                    SegmentPoints = [new Pos(1, 2)],
                    IsSegmentsUserSet = true,
                },
                new LineDto
                {
                    LineId = LineId.From("App.UI.View", "App.UI").Value,
                    SegmentPoints = [new Pos(3, 4)],
                    IsSegmentsUserSet = true,
                },
            ],
        };

        var layout = ModelFiles.Of(model).Layout;

        Assert.Contains("""{"line":["App.UI","App.Core"],"bends":[[1,2]]}""", layout);
        Assert.Contains("""{"line":["App.UI.View","App.UI"],"bends":[[3,4]]}""", layout);
        // With the places of the nodes the lines are bent around
        Assert.Contains("""{"in":"App",""", layout);
    }

    // A line drawn between nodes of two containers, as a selected stub's lines are
    [Fact]
    public void Of_ShouldNameABentLineBetweenContainersOfAModelThatWasRead()
    {
        var model = Parsed() with
        {
            Links = [new LinkDto("App.UI.View", "App.Core", "Type")],
            Lines =
            [
                new LineDto
                {
                    LineId = LineId.From("App.UI.View", "App.Core").Value,
                    SegmentPoints = [new Pos(5, 6)],
                    IsSegmentsUserSet = true,
                },
            ],
        };

        var layout = ModelFiles.Of(model).Layout;

        Assert.Contains("""{"line":["App.UI.View","App.Core"],"bends":[[5,6]]}""", layout);
        // Drawn in the container of both, whose places the bends go around
        Assert.Contains("""{"in":"App",""", layout);
        Assert.DoesNotContain("""{"in":"App.UI",""", layout);
    }

    static ModelDto Parsed() =>
        new()
        {
            Name = "/work/App.slnx",
            LayoutVersion = 4,
            Nodes =
            [
                Node("", "", type: "Root"),
                Node("App", "", new Rect(0, 0, 1000, 800), "Solution"),
                Node("App.Core", "App", new Rect(60, 60, 100, 100)) with
                {
                    Properties = new() { Description = "A parsed comment" },
                },
                Node("App.UI", "App", new Rect(220, 60, 100, 100)),
                Node("App.UI.View", "App.UI", new Rect(60, 60, 100, 100), "Type"),
                Node("App.Shared", "App", new Rect(380, 60, 100, 100)),
            ],
            Links = [new LinkDto("App.UI", "App.Core", "Namespace")],
        };

    // What a workspace model knows of a source without the user: found, and parsed as its root.
    static WorkspaceSourceDto FoundSource() =>
        new()
        {
            Path = "src/App.slnx",
            RootName = "App",
            IsInModel = true,
        };

    // The parsed model after the user worked on it.
    static ModelDto Edited()
    {
        var parsed = Parsed();
        NodeDto Edit(NodeDto node) =>
            node.Name switch
            {
                "App" => node with
                {
                    IsChildrenLayoutCustomized = true,
                    IsChildrenLayoutRequired = true, // App.Shared is new and has no place yet
                    Zoom = 0.25,
                    Offset = new Pos(10.5, -20),
                },
                "App.Core" => node with
                {
                    Boundary = new Rect(120, 40, 200, 100),
                    Alias = "The core",
                    CustomColor = "teal",
                    IconName = "Azure/Storage",
                    IconColor = "red",
                },
                "App.UI" => node with
                {
                    Boundary = new Rect(400, 40, 200, 100),
                    Visibility = "Hidden",
                    IsUserSetHidden = true,
                },
                "App.UI.View" => node with { ParentVisibility = "Hidden", IsParentSetHidden = true },
                "App.Shared" => node with { Boundary = null },
                _ => node,
            };

        return parsed with
        {
            IncludeTestProjects = true,
            WorkspaceSources = [FoundSource() with { IsIncluded = true, ShownIn = "Web" }],
            Nodes =
            [
                .. parsed.Nodes.Select(Edit),
                new NodeDto
                {
                    Name = "App.Note",
                    ParentName = "App",
                    Type = "None",
                    Boundary = new Rect(0, 300, 60, 60),
                    Color = "yellow",
                    Properties = new() { Description = "Start <here>" },
                    IsManual = true,
                    IsNote = true,
                },
            ],
            Links = [.. parsed.Links, new LinkDto("App.Note", "App.Core", "None") { IsManual = true }],
            Lines =
            [
                new LineDto
                {
                    LineId = LineId.From("App.UI", "App.Core").Value,
                    SegmentPoints = [new Pos(310, 90), new Pos(310, 140)],
                    IsSegmentsUserSet = true,
                    Label = "reads",
                    LabelDescription = "the model",
                    LabelPosition = 0.3,
                    Source = "App.UI",
                    Target = "App.Core",
                },
            ],
            Rules =
            [
                new RuleDto
                {
                    From = "App.Core",
                    To = "App.UI",
                    Reason = "Core ships without the UI",
                },
            ],
            KindRules =
            [
                new RuleDto
                {
                    From = "App.UI",
                    To = "App.Shared",
                    Kind = (int)RuleKind.Layers,
                    Layers = ["App.UI", "App.Core", "App.Shared"],
                },
                new RuleDto
                {
                    From = "App.Core",
                    To = "App.Core",
                    Kind = (int)RuleKind.NoCycles,
                },
            ],
            KindDismissedRules =
            [
                new RuleDto
                {
                    From = "App.UI",
                    To = "App.Core",
                    Reason = "No",
                    Kind = (int)RuleKind.OnlyMayUse,
                },
            ],
            AllowedViolations =
            [
                new AllowedViolationDto
                {
                    From = "App.Core",
                    To = "App.UI",
                    Source = "App.Core.A",
                    Target = "App.UI.Log",
                    Reason = "Move Log",
                    IsToFix = true,
                },
            ],
            KindAllowedViolations =
            [
                new AllowedViolationDto
                {
                    From = "App.UI",
                    To = "App.Shared",
                    Source = "App.Core.B",
                    Target = "App.UI.C",
                    Reason = "Later",
                    RuleKind = (int)RuleKind.Layers,
                    Layers = ["App.UI", "App.Core", "App.Shared"],
                },
            ],
            AcceptedCycles =
            [
                new AcceptedCycleDto
                {
                    Container = "App",
                    Members = ["App.Core", "App.UI"],
                    Reason = "By design",
                },
            ],
        };
    }
}
