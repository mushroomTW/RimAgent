using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using RimAgent.Agent;
using RimAgent.Game;
using RimAgent.Tools;

namespace RimAgent.Tests;

[TestFixture]
public partial class ObserveToolsTests
{
    [GeneratedRegex(@"TakeScreenshot\(RimAgent_\d{8}_\d{6}\)")]
    private static partial Regex TakeScreenshotRegex { get; }
    private FakeGameWorld _world;
    private ObserveTools _tools;

    [SetUp]
    public void SetUp()
    {
        _world = new FakeGameWorld();
        _world.Colonists.Add(FakeGameWorld.MakeColonist(101, "Alice", "Ali", "Smith", 12, 34));
        _world.Colonists.Add(FakeGameWorld.MakeColonist(102, "Bob", "", "Jones"));
        _world.Things.Add(FakeGameWorld.MakeThing(1, "MineableSteel", "compacted steel", ThingKind.Mineable, 5, 5));
        _world.Things.Add(FakeGameWorld.MakeThing(2, "MineableSteel", "compacted steel", ThingKind.Mineable, 40, 40));
        _world.Things.Add(FakeGameWorld.MakeThing(3, "Plant_TreeOak", "oak tree", ThingKind.Plant, 6, 5, FakeGameWorld.ThingOptions.Harvestable));
        _tools = new ObserveTools(_world);
    }

    [Test]
    public void OverviewHasKeyNumbersPowerAndAlerts()
    {
        _world.Power = new PowerInfo { NetworkCount = 2, NetWatts = -150f, StoredEnergy = 400f };
        _world.Alerts.Add(new AlertInfo { Label = "Need rescue", Priority = "Critical" });

        string text = _tools.GetColonyOverview();

        Assert.That(text, Does.Contain("New Arrivals").And.Contain("Colonists: 2").And.Contain("Spring day 3").And.Contain("21.4°C"));
        Assert.That(text, Does.Contain("Power: 2 network(s), net watts -150, stored battery energy 400"));
        Assert.That(text, Does.Contain("Alerts: [Critical] Need rescue"));
    }

    [Test]
    public void OverviewStaysOneLineForASingleHealthyPowerNet()
    {
        _world.Power = new PowerInfo { NetworkCount = 1, NetWatts = 700f, StoredEnergy = 400f, Networks = [HealthyNet()] };

        Assert.That(_tools.GetColonyOverview(), Does.Contain("Power: 1 network(s), net watts 700, stored battery energy 400\nAlerts:"));
    }

    /// <summary>回歸：孤立的太陽能板讓加總看起來正常，空接三天沒人發現。</summary>
    [Test]
    public void OverviewSeparatesPowerNetsAndNamesTheBrokenOnes()
    {
        _world.Power = new PowerInfo
        {
            NetworkCount = 3,
            NetWatts = 2400f,
            Networks =
            [
                HealthyNet(),
                new PowerNetInfo { ProducedWatts = 1700f, Generators = [new PlacedBuilding("solar generator", 50, 60)] },
                new PowerNetInfo { NeededWatts = 200f, ConsumerCount = 2, Unpowered = [new PlacedBuilding("cooler", 7, 8)] },
            ],
            Disconnected = [new PlacedBuilding("heater", 9, 9)],
        };

        string text = _tools.GetColonyOverview();

        Assert.That(text, Does.Contain("makes 1700 W, needs 0 W, stored 0; NOTHING TO POWER, not wired to any device: solar generator (50,60)"));
        Assert.That(text, Does.Contain("makes 0 W, needs 200 W, stored 0; 1 of 2 devices WITHOUT POWER: cooler (7,8)"));
        Assert.That(text, Does.Contain("makes 1000 W, needs 300 W, stored 400"));
        Assert.That(text, Does.Contain("Not connected to any network: heater (9,9)"));
    }

    [Test]
    public void OverviewExplainsASingleNetThatIsShortOfPower()
    {
        _world.Power = new PowerInfo
        {
            NetworkCount = 1,
            Networks = [new PowerNetInfo { NeededWatts = 200f, ConsumerCount = 1, Unpowered = [new PlacedBuilding("cooler", 7, 8)] }],
        };

        Assert.That(_tools.GetColonyOverview(), Does.Contain("1 of 1 devices WITHOUT POWER: cooler (7,8)"));
    }

    private static PowerNetInfo HealthyNet() => new()
    {
        ProducedWatts = 1000f,
        NeededWatts = 300f,
        StoredEnergy = 400f,
        ConsumerCount = 3,
        Generators = [new PlacedBuilding("wood-fired generator", 1, 1)],
    };

    [Test]
    public void ColonistsListIdsPositionsAndPassions()
    {
        string text = _tools.ListColonists();
        Assert.That(text, Does.Contain("[101] Ali").And.Contain("(12,34)").And.Contain("shooting 8**").And.Contain("medical 5*").And.Contain("plants (disabled)"));
        Assert.That(text, Does.Contain("[102] Bob"));
    }

    [Test]
    public void UnreadablePartsAreFlaggedInsteadOfLookingEmpty()
    {
        _world.Colonists[1].UnreadableParts = ["skills", "needs"];

        Assert.That(_tools.ListColonists(), Does.Contain("could not read skills, needs"));
        Assert.That(_tools.GetColonistWellbeing("Bob"), Does.Contain("could not read skills, needs"));
        Assert.That(_tools.GetColonistWellbeing("Ali"), Does.Not.Contain("could not read"));
    }

    [Test]
    public void ResourcesGroupedByCategoryWithNutrition()
    {
        _world.Resources = new ResourceSnapshot
        {
            TotalHumanEdibleNutrition = 42.5f,
            Items =
            [
                new ResourceInfo { DefName = "Steel", Label = "steel", Count = 300, Category = "Resources" },
                new ResourceInfo { DefName = "MealSimple", Label = "simple meal", Count = 12, Category = "Food" }
            ]
        };
        string text = _tools.GetResources();
        Assert.That(text, Does.Contain("42.5").And.Contain("Resources: steel (Steel) x300").And.Contain("Food: simple meal (MealSimple) x12"));
    }

    [Test]
    public void EmptyResourcesExplainThatOnlyStoredItemsAreCounted()
    {
        _world.Resources = new ResourceSnapshot { TotalHumanEdibleNutrition = 0f, Items = [] };

        string text = _tools.GetResources();

        Assert.That(text, Does.Contain("Nothing is in storage yet").And.Contain("no stockpile or shelf").And.Contain("find_things kind=item"));
        Assert.That(text, Does.Not.Contain("No counted resources"));
    }

    [Test]
    public void ThreatsEmptyAndListed()
    {
        Assert.That(_tools.ListThreats(), Is.EqualTo("No threats on the map."));
        _world.Threats.Add(new ThreatInfo { Id = 900, Label = "pirate", Kind = "HostilePawn", Faction = "Pirates", X = 3, Z = 4 });
        Assert.That(_tools.ListThreats(), Does.Contain("[900] pirate (HostilePawn, Pirates) at (3,4)"));
    }

    [Test]
    public void ResearchShowsCurrentAndAvailable()
    {
        _world.Research = new ResearchInfo
        {
            Current = new ResearchProjectInfo { DefName = "Electricity", Label = "electricity", ProgressPercent = 0.45f, Cost = 1600 },
            Available = [new ResearchProjectInfo { DefName = "Batteries", Label = "batteries", Cost = 400 }]
        };
        string text = _tools.GetResearchStatus();
        Assert.That(text, Does.Contain("electricity (Electricity) 45% of 1600").And.Contain("batteries (Batteries, cost 400)"));
    }

    [Test]
    public void SetResearchSwitchesAndReportsPreviousAndNew()
    {
        _world.Research = new ResearchInfo
        {
            Current = new ResearchProjectInfo { DefName = "Electricity", Label = "electricity", Cost = 1600 },
            Available = [new ResearchProjectInfo { DefName = "Batteries", Label = "batteries", Cost = 400 }]
        };

        string text = _tools.SetResearch("batteries");

        Assert.That(text, Does.Contain("electricity (Electricity) -> batteries (Batteries)"));
        Assert.That(_world.Research.Current.DefName, Is.EqualTo("Batteries"));
    }

    [Test]
    public void SetResearchUnknownNameIsAnError()
    {
        _world.Research = new ResearchInfo
        {
            Available = [new ResearchProjectInfo { DefName = "Batteries", Label = "batteries", Cost = 400 }]
        };
        Assert.That(_tools.SetResearch("warp drive"), Does.StartWith("Error:"));
        Assert.That(_world.Research.Current, Is.Null);
    }

    [Test]
    public void SetResearchOnFinishedProjectSaysItIsFinished()
    {
        _world.Research = new ResearchInfo
        {
            Available = [new ResearchProjectInfo { DefName = "Batteries", Label = "batteries", Cost = 400 }]
        };
        _world.FinishedResearch.Add("Electricity");

        string text = _tools.SetResearch("Electricity");

        Assert.That(text, Does.StartWith("Error:").And.Contain("already finished"));
        Assert.That(_world.Research.Current, Is.Null);
    }

    [Test]
    public void SetResearchNoneStopsTheCurrentProject()
    {
        _world.Research = new ResearchInfo
        {
            Current = new ResearchProjectInfo { DefName = "Electricity", Label = "electricity", Cost = 1600 },
            Available = []
        };

        string text = _tools.SetResearch("none");

        Assert.That(text, Does.Contain("electricity (Electricity) -> none"));
        Assert.That(_world.Research.Current, Is.Null);
    }

    [Test]
    public void MapsListCurrentMarkerAndSwitchingChangesCurrent()
    {
        _world.Maps.Add(new MapInfo { Id = 2, Label = "Mining outpost", Tile = 777, ColonistCount = 1 });

        string listed = _tools.GetMaps();
        Assert.That(listed, Does.Contain("[1] New Arrivals").And.Contain("(current)").And.Contain("[2] Mining outpost"));

        string switched = _tools.SetCurrentMap("2");
        Assert.That(switched, Does.Contain("Mining outpost"));
        Assert.That(_world.CurrentMapId, Is.EqualTo(2));
        Assert.That(_tools.GetMaps(), Does.Contain("[2] Mining outpost, tile 777, colonists 1 (current)"));
    }

    [Test]
    public void SetCurrentMapUnknownIdIsAnError()
    {
        Assert.That(_tools.SetCurrentMap("99"), Does.StartWith("Error:"));
        Assert.That(_world.CurrentMapId, Is.EqualTo(1));
    }

    [Test]
    public void FindThingsWholeMapWithNameFilter()
    {
        string text = _tools.FindThings("mineable", "steel", -1, -1, -1, -1, 20);
        Assert.That(text, Does.Contain("Found 2").And.Contain("[1] compacted steel (MineableSteel) at (5,5)").And.Contain("[2]"));
    }

    [Test]
    public void FindThingsPutsAllowedFirstThenNearestTheColonists()
    {
        // 殖民者平均位置在 (11,22)。禁用的近處鋼材排在放行的遠處鋼材之後；同組內近的在前。
        _world.Things.Clear();
        _world.Things.Add(FakeGameWorld.MakeThing(10, "Steel", "steel", ThingKind.Item, 11, 23));
        _world.Things[0].Forbidden = true;
        _world.Things.Add(FakeGameWorld.MakeThing(11, "Steel", "steel", ThingKind.Item, 80, 80));
        _world.Things.Add(FakeGameWorld.MakeThing(12, "Steel", "steel", ThingKind.Item, 14, 22));
        _world.Things.Add(FakeGameWorld.MakeThing(13, "Steel", "steel", ThingKind.Item, 50, 50));

        string text = _tools.FindThings("item", "steel", -1, -1, -1, -1, 3);

        Assert.That(text, Does.StartWith("Found 4, showing the 3 nearest the colonists (allowed first, then forbidden)"));
        Assert.That(text.IndexOf("[12]"), Is.GreaterThan(-1).And.LessThan(text.IndexOf("[13]")));
        Assert.That(text.IndexOf("[13]"), Is.LessThan(text.IndexOf("[11]")));
        Assert.That(text, Does.Not.Contain("[10]"), "放行的三筆已經填滿上限，禁用的被擠掉");
    }

    [Test]
    public void FindThingsWithinTheLimitJustCountsThem()
    {
        string text = _tools.FindThings("any", "", -1, -1, -1, -1, 20);

        Assert.That(text, Does.StartWith("Found 3:"));
        Assert.That(text, Does.Not.Contain("showing"));
    }

    [Test]
    public void FindThingsWithoutColonistsOrdersByDistanceToTheMapCenter()
    {
        _world.Colonists.Clear();
        _world.Things.Clear();
        _world.Things.Add(FakeGameWorld.MakeThing(20, "Steel", "steel", ThingKind.Item, 2, 2));
        _world.Things.Add(FakeGameWorld.MakeThing(21, "Steel", "steel", ThingKind.Item, 49, 52));

        string text = _tools.FindThings("item", "", -1, -1, -1, -1, 1);

        Assert.That(text, Does.StartWith("Found 2, showing the 1").And.Contain("[21]").And.Not.Contain("[20]"));
    }

    [Test]
    public void FindThingsRestrictedToRectangle()
    {
        string text = _tools.FindThings("any", "", 0, 0, 10, 10, 20);
        Assert.That(text, Does.Contain("[1]").And.Contain("[3]").And.Not.Contain("[2]"));
        Assert.That(text, Does.Contain("harvestable"));
    }

    [Test]
    public void FindThingsUnknownKindIsAnError()
    {
        Assert.That(_tools.FindThings("monster", "", -1, -1, -1, -1, 20), Does.StartWith("Error:").And.Contain("mineable"));
    }

    [Test]
    public void FindThingsNothingFoundSaysWhere()
    {
        Assert.That(_tools.FindThings("building", "", 0, 0, 10, 10, 20), Does.Contain("No building").And.Contain("(0,0)-(10,10)"));
    }

    [Test]
    public void FindThingsRectangleOutsideMapIsAnError()
    {
        Assert.That(_tools.FindThings("any", "", 0, 0, 500, 10, 20), Does.StartWith("Error:"));
    }

    [Test]
    public void TakeScreenshotSucceedsWithDefaultTimestampAndCustomName()
    {
        string defaultText = _tools.TakeScreenshot();
        Assert.That(defaultText, Does.StartWith("Screenshot saved:").And.Match(@"RimAgent_\d{8}_\d{6}\.png").And.Contain("1920x1080"));
        Assert.That(_world.Calls.Exists(c => TakeScreenshotRegex.IsMatch(c)), Is.True);

        string customText = _tools.TakeScreenshot("colony_base");
        Assert.That(customText, Does.StartWith("Screenshot saved:").And.Contain("colony_base.png").And.Contain("1920x1080"));
        Assert.That(_world.Calls, Does.Contain("TakeScreenshot(colony_base)"));
    }

    [Test]
    public void SetResearchEmptyProjectIsAnErrorNotStop()
    {
        Assert.That(_tools.SetResearch(""), Does.StartWith("Error:"));
        Assert.That(_tools.SetResearch(project: null), Does.StartWith("Error:"));
    }

    [TestCase("CON")]
    [TestCase("nul.png")]
    [TestCase("com1")]
    [TestCase("LPT9")]
    [TestCase("..")]
    [TestCase(".")]
    public void ResolveScreenshotNameRejectsReservedNames(string input)
    {
        Assert.That(ObserveTools.ResolveScreenshotName(input), Does.Match(@"^RimAgent_\d{8}_\d{6}$"));
    }

    [Test]
    public void ResolveScreenshotNameSanitizesAndFallsBackToTimestamp()
    {
        Assert.That(ObserveTools.ResolveScreenshotName(input: null), Does.Match(@"^RimAgent_\d{8}_\d{6}$"));
        Assert.That(ObserveTools.ResolveScreenshotName("   "), Does.Match(@"^RimAgent_\d{8}_\d{6}$"));
        Assert.That(ObserveTools.ResolveScreenshotName("my_base.png"), Is.EqualTo("my_base"));
        Assert.That(ObserveTools.ResolveScreenshotName("folder/sub/base"), Is.EqualTo("base"));
        Assert.That(ObserveTools.ResolveScreenshotName(@"C:\path\to\shot.png"), Is.EqualTo("shot"));
        Assert.That(ObserveTools.ResolveScreenshotName("test|shot?*"), Is.EqualTo("test_shot__"));
        Assert.That(ObserveTools.ResolveScreenshotName("???"), Does.Match(@"^RimAgent_\d{8}_\d{6}$"));
    }

    [Test]
    public void TakeScreenshotReturnsErrorOnFailure()
    {
        _world.ScreenshotResult = new ScreenshotInfo
        {
            Success = false,
            Error = "disk full"
        };

        string text = _tools.TakeScreenshot("test");
        Assert.That(text, Does.StartWith("Error:").And.Contain("disk full"));
    }

    [Test]
    public void BlockedGateReturnsPreviewForMapAndScreenshot()
    {
        _world.Maps.Add(new MapInfo { Id = 2, Label = "Outpost" });
        var gate = new ConfirmationGate(() => AgentMode.Confirm);
        var tools = new ObserveTools(_world, gate);

        string mapResult = tools.SetCurrentMap("2");
        Assert.That(mapResult, Does.StartWith(ToolText.ConfirmationPrefix + "would switch current map to"));
        Assert.That(_world.CurrentMapId, Is.EqualTo(1));

        string shotResult = tools.TakeScreenshot("test");
        Assert.That(shotResult, Does.StartWith(ToolText.ConfirmationPrefix + "would take screenshot"));
        Assert.That(_world.Calls, Does.Not.Contain("TakeScreenshot(test)"));
    }

    [Test]
    public void CellInfoShowsTerrainRoofZoneRoomAndObjects()
    {
        _world.Cells[(5, 5)] = new CellInfo
        {
            X = 5, Z = 5, TerrainDefName = "Gravel", Terrain = "gravel", Fertility = 0.7f, Roof = "overhead mountain", Walkable = false,
            Zone = new ZoneInfo { Id = 50, Label = "Stockpile 1", Kind = "Stockpile", CellCount = 9 },
            Room = new RoomInfo { Id = 12, Role = "bedroom", CellCount = 20, Outdoors = false, TemperatureC = 18.5f, Extents = new CellRectSpec(4, 4, 8, 7) },
            Things = [_world.Things[0]]
        };

        string text = _tools.InspectArea(5, 5, 5, 5);

        Assert.That(text, Does.Contain("Cell (5,5): gravel (Gravel), fertility 70%, roof: overhead mountain, NOT walkable"));
        Assert.That(text, Does.Contain("Zone: [50] Stockpile 1 (Stockpile, 9 cells)"));
        Assert.That(text, Does.Contain("Room: #12 bedroom, 20 cells, extents (4,4)-(8,7), 18.5°C, indoors"));
        Assert.That(text, Does.Contain("Objects on cell: [1] compacted steel (MineableSteel) at (5,5)"));
    }

    [Test]
    public void AreaReportsTheLargestBuildableRectangle()
    {
        for (int x = 20; x <= 26; x++)
        {
            _world.Cells[(x, 22)] = new CellInfo { X = x, Z = 22, Terrain = "mud", Walkable = true, Support = GroundSupport.None };
        }
        _world.Things.Add(new ThingInfo { Id = 900, Label = "wall", X = 20, Z = 24, Kind = ThingKind.Building });
        Assert.That(_tools.InspectArea(20, 20, 26, 26), Does.Contain("Largest buildable rectangle: (21,23)-(26,26), 6x4 (east-west x north-south), holds heavy buildings"));
        Assert.That(_tools.InspectArea(20, 22, 26, 22), Does.Contain("Largest buildable rectangle: none"));
    }

    [Test]
    public void LargestBuildableRectangleSkipsTheMapEdgeAndStatesItsSupport()
    {
        for (int z = 20; z <= 23; z++)
        {
            _world.Cells[(20, z)] = new CellInfo { X = 20, Z = z, Terrain = "soil", Walkable = true, Support = GroundSupport.Heavy, NoBuildEdge = true };
            _world.LightOnlyCells.Add((22, z));
            _world.LightOnlyCells.Add((23, z));
        }
        Assert.That(_tools.InspectArea(20, 20, 23, 23), Does.Contain(
            "Largest buildable rectangle: (21,20)-(23,23), 3x4 (east-west x north-south), holds light buildings only; for heavy buildings: (21,20)-(21,23), 1x4"));
    }

    [Test]
    public void CellInfoDefaultsAndOutOfBounds()
    {
        string text = _tools.InspectArea(20, 20, 20, 20);
        Assert.That(text, Does.Contain("soil (Soil), fertility 100%, roof: none, walkable"));
        Assert.That(text, Does.Contain("Zone: none").And.Contain("outdoors").And.Contain("Objects on cell: none"));

        Assert.That(_tools.InspectArea(100, 5, 100, 5), Does.StartWith("Error:"));
    }

    [Test]
    public async System.Threading.Tasks.Task FindThingsOnlyRequiresKind()
    {
        // 運行紀錄中模型省略 name 時，參數綁定直接拋 ArgumentException；選填參數要有預設值。
        Microsoft.Extensions.AI.AIFunction tool = Microsoft.Extensions.AI.AIFunctionFactory.Create(
            typeof(ObserveTools).GetMethod(nameof(ObserveTools.FindThings)), _tools);

        string required = tool.JsonSchema.GetProperty("required").ToString();
        object result = await tool.InvokeAsync(new Microsoft.Extensions.AI.AIFunctionArguments(
            new System.Collections.Generic.Dictionary<string, object> { ["kind"] = "item" }));

        Assert.That(required, Is.EqualTo("[\"kind\"]"));
        Assert.That(result?.ToString(), Does.Not.StartWith("Error:"));
    }

    [Test]
    public void InspectAreaSaysWhereACompactPatchLies()
    {
        var world = new FakeGameWorld();
        for (int x = 4; x <= 6; x++)
        {
            for (int z = 2; z <= 3; z++) world.Cells[(x, z)] = new CellInfo { X = x, Z = z, Terrain = "rich soil", Walkable = true, Support = GroundSupport.Heavy };
        }
        var tools = new ObserveTools(world);

        Assert.That(tools.InspectArea(0, 0, 9, 9), Does.Contain("rich soil 6 filling (4,2)-(6,3)"));
        world.Cells.Remove((4, 2));
        Assert.That(tools.InspectArea(0, 0, 9, 9), Does.Contain("rich soil 5 within (4,2)-(6,3)"));
        world.Cells[(0, 0)] = new CellInfo { X = 0, Z = 0, Terrain = "rich soil", Walkable = true };
        world.Cells[(9, 9)] = new CellInfo { X = 9, Z = 9, Terrain = "rich soil", Walkable = true };
        Assert.That(tools.InspectArea(0, 0, 9, 9), Does.Contain("rich soil 7 |"), "散布的不列外框");
    }

    [Test]
    public void FindThingsPointsTerrainSearchesToInspectArea()
    {
        var tools = new ObserveTools(new FakeGameWorld());
        Assert.That(tools.FindThings("terrain", "rich"), Does.Contain("inspect_area"));
        Assert.That(tools.FindThings("any", "no such thing"), Does.Contain("inspect_area"));
        Assert.That(tools.FindThings("plant", "rich soil"), Does.Contain("inspect_area"));
    }

    [Test]
    public void InspectAreaKeepsFoggedTerrainPositionsHidden()
    {
        var world = new FakeGameWorld();
        for (int x = 4; x <= 6; x++) world.Cells[(x, 2)] = new CellInfo { X = x, Z = 2, Terrain = "rich soil", Fogged = true };
        Assert.That(new ObserveTools(world).InspectArea(0, 0, 9, 9), Does.Contain("rich soil 3 |"));
    }

    [Test]
    public void InspectAreaSummarisesTerrainObstaclesZonesAndRooms()
    {
        _world.UnwalkableCells.Add((7, 7));
        _world.Cells[(7, 7)] = new CellInfo { X = 7, Z = 7, TerrainDefName = "Marsh", Terrain = "marsh", Fertility = 0.5f, Roof = "constructed", Walkable = false, Room = _world.Outdoors };
        _world.Cells[(8, 8)] = new CellInfo
        {
            X = 8, Z = 8, TerrainDefName = "Soil", Terrain = "soil", Fertility = 1f, Walkable = true,
            Zone = new ZoneInfo { Id = 50, Label = "Stockpile 1", Kind = "Stockpile", CellCount = 9 },
            Room = new RoomInfo { Id = 12, Role = "bedroom", CellCount = 20, Outdoors = false, TemperatureC = 18f, Extents = new CellRectSpec(8, 8, 12, 12) }
        };

        string text = _tools.InspectArea(9, 9, 5, 5);

        Assert.That(text, Does.Contain("Area (5,5)-(9,9): 25 cells | terrain: soil 24, marsh 1 filling (7,7)-(7,7) | fertile (>=70%): 24 | roofed: 1 | not walkable: 1"));
        // 兩顆礦石與一棵樹在範圍內；(40,40) 那顆不在。
        Assert.That(text, Does.Contain("Obstacles: 2 — [1] compacted steel (MineableSteel) at (5,5); [3] oak tree (Plant_TreeOak) at (6,5) harvestable"));
        Assert.That(text, Does.Contain("Zones: [50] Stockpile 1 (Stockpile, 1 cells inside)"));
        Assert.That(text, Does.Contain("Rooms: #0 none, 10000 cells").And.Contain("outdoors (24 cells inside)").And.Contain("#12 bedroom").And.Contain("indoors (1 cells inside)"));
    }

    [Test]
    public void InspectAreaMergesWallRunsSoTheGapIsVisible()
    {
        var world = new FakeGameWorld();
        int id = 100;
        for (int x = 2; x <= 8; x++)
        {
            for (int z = 2; z <= 8; z++)
            {
                if ((x is 2 or 8 || z is 2 or 8) && (x, z) != (8, 5))
                {
                    world.Things.Add(new ThingInfo { Id = id++, DefName = "Wall", Label = "wood wall", Kind = ThingKind.Building, X = x, Z = z, PlayerOwned = true });
                }
            }
        }
        world.Things.Add(new ThingInfo { Id = 9, DefName = "Wall", Label = "wood wall", Kind = ThingKind.Building, X = 5, Z = 5, PlayerOwned = true, Designations = ["Deconstruct"] });

        string line = new ObserveTools(world).InspectArea(0, 0, 9, 9).Split(Environment.NewLine).Single(l => l.StartsWith("Obstacles:", StringComparison.Ordinal));

        Assert.That(line, Does.StartWith("Obstacles: 24 — ").And.Not.Contain("more"));
        Assert.That(line, Does.Contain("x7 at (2,2)-(8,2)").And.Contain("x6 at (2,3)-(2,8)").And.Contain("x5 at (3,8)-(7,8)"));
        Assert.That(line, Does.Contain("at (8,3) player-owned").And.Contain("at (8,4) player-owned").And.Contain("x3 at (8,6)-(8,8)").And.Not.Contain("(8,5)"), "缺口兩側不能併成一段");
        foreach (ThingInfo t in world.Things) t.MultiCell = true;
        Assert.That(new ObserveTools(world).InspectArea(0, 0, 9, 9), Does.Not.Contain(" x7 "), "佔多格的不併，免得看錯佔地");
        Assert.That(line, Does.Contain("[9] wood wall (Wall) at (5,5) player-owned [marked: Deconstruct]"), "有標記的不併，才看得到標記與 id");
    }

    [Test]
    public void InspectAreaCropsOversizedAndRejectsOutOfMapRectangles()
    {
        // 角落含頭尾的 51x51 是模型最常犯的差一格；裁切後照常回報，不浪費一輪。
        string cropped = _tools.InspectArea(0, 0, 50, 50);
        Assert.That(cropped, Does.StartWith("Note:").And.Contain("2601 cells")
            .And.Contain("corners are inclusive").And.Contain("showing (0,0)-(49,49)"));
        Assert.That(cropped, Does.Contain("Area (0,0)-(49,49): 2500 cells"));
        Assert.That(_tools.InspectArea(0, 0, 49, 49), Does.StartWith("Area (0,0)-(49,49): 2500 cells"));
        Assert.That(_tools.InspectArea(0, 0, 100, 5), Does.StartWith("Error:"));
    }

    [Test]
    public void OverviewListsFactionsOnlyWhenThereAreAny()
    {
        Assert.That(_tools.GetColonyOverview(), Does.Not.Contain("Factions:"));

        _world.Overview.Factions = ["Empire +40 (Neutral)"];

        Assert.That(_tools.GetColonyOverview(), Does.Contain("Factions: Empire +40 (Neutral)\nAlerts:"));
    }

    [Test]
    public void ColonistsShowARoyalTitleOnlyWhenTheyHaveOne()
    {
        _world.Colonists[0].RoyalStatus = "Empire: Knight, honor 3";

        string text = _tools.ListColonists();

        Assert.That(text, Does.Contain(", Empire: Knight, honor 3"));
        Assert.That(text.IndexOf("Empire"), Is.EqualTo(text.LastIndexOf("Empire")), "只有第一位殖民者有頭銜");
    }

    [Test]
    public void FindThingsRejectsPartialNegativeCoordinates()
    {
        Assert.That(_tools.FindThings("items", x1: 10, z1: 10, x2: -1, z2: -1), Does.StartWith(ToolText.ErrorPrefix));
    }
}
