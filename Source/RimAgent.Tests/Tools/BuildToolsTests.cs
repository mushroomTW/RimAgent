using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.Extensions.AI;
using NUnit.Framework;
using RimAgent.Agent;
using RimAgent.Game;
using RimAgent.Tools;

namespace RimAgent.Tests;

[TestFixture]
public class BuildToolsTests
{
    private FakeGameWorld _world;
    private BuildTools _tools;
    private DefLookupTools _lookup;
    private static readonly string[] _madeByComponent = ["Made by \"make component\" (at fabrication bench) -> 1."];

    [SetUp]
    public void SetUp()
    {
        _world = new FakeGameWorld();
        _world.Things.Add(FakeGameWorld.MakeThing(1, "MineableSteel", "compacted steel", ThingKind.Mineable, 5, 5));
        _world.Things.Add(FakeGameWorld.MakeThing(2, "MineableSteel", "compacted steel", ThingKind.Mineable, 6, 5));
        _world.Things.Add(FakeGameWorld.MakeThing(3, "Granite", "granite", ThingKind.Mineable, 7, 5));
        _world.Things.Add(FakeGameWorld.MakeThing(4, "MineableSteel", "compacted steel", ThingKind.Mineable, 50, 50));
        _world.Things.Add(FakeGameWorld.MakeThing(5, "Plant_TreeOak", "oak tree", ThingKind.Plant, 8, 5, FakeGameWorld.ThingOptions.Harvestable));
        _world.Things.Add(FakeGameWorld.MakeThing(6, "Plant_Grass", "grass", ThingKind.Plant, 9, 5));
        _world.Things.Add(FakeGameWorld.MakeThing(7, "Wall", "wall", ThingKind.Building, 5, 6, FakeGameWorld.ThingOptions.PlayerOwned));
        _world.Things.Add(FakeGameWorld.MakeThing(8, "AncientWall", "ancient wall", ThingKind.Building, 6, 6));
        _tools = new BuildTools(_world);
        _lookup = new DefLookupTools(_world);
    }

    [Test]
    public void AllowForbiddenItemsOnWholeMap()
    {
        _world.Things.Add(FakeGameWorld.MakeThing(20, "Gun_Revolver", "revolver", ThingKind.Item, 30, 30));
        _world.Things.Add(FakeGameWorld.MakeThing(21, "Steel", "steel", ThingKind.Item, 31, 30));
        _world.Things[_world.Things.Count - 2].Forbidden = true;
        _world.Things[_world.Things.Count - 1].Forbidden = true;

        string text = _tools.SetForbidden(forbidden: false, -1, -1, -1, -1, "");

        Assert.That(text, Is.EqualTo("Allowed 2 item(s): revolver, steel."));
        Assert.That(_world.Calls, Is.EqualTo(["SetForbidden(map,,False)"]));
    }

    [TestCase(-1, 0, 10, 10)]
    [TestCase(0, 0, 10, -1)]
    [TestCase(-2, -2, -2, -2)]
    public void SetForbiddenRejectsInvalidWholeMapCoordinates(int x1, int z1, int x2, int z2)
    {
        Assert.That(_tools.SetForbidden(forbidden: true, x1, z1, x2, z2, ""),
            Does.StartWith("Error:").And.Contain("-1 for all four corners"));
        Assert.That(_world.Calls, Is.Empty);
    }

    [Test]
    public void ForbidPassesNormalizedRectangleAndFilter()
    {
        _world.Things.Add(FakeGameWorld.MakeThing(20, "Steel", "steel", ThingKind.Item, 5, 5));

        string text = _tools.SetForbidden(forbidden: true, 10, 10, 0, 0, " steel ");

        Assert.That(text, Is.EqualTo("Forbade 1 item(s): steel."));
        Assert.That(_world.Calls, Is.EqualTo(["SetForbidden((0,0)-(10,10),steel,True)"]));
    }

    [Test]
    public void SetForbiddenReportsNothingToChange()
    {
        Assert.That(_tools.SetForbidden(forbidden: false, -1, -1, -1, -1, ""), Does.StartWith("Error:"));
    }

    [Test]
    public void MineFilteredByNameSkipsAlreadyMarked()
    {
        _world.Things[0].Designations = ["Mine"];
        string text = _tools.DesignateArea("mine", useSelection: false, 0, 0, 10, 10, "steel");
        Assert.That(text, Is.EqualTo("Marked 1 for mining, 1 already marked."));
        Assert.That(_world.Calls, Is.EqualTo(["AddDesignationOnCell(6,5,Mine)"]));
        Assert.That(_world.Things[1].Designations, Does.Contain("Mine"));
        Assert.That(_world.Things[2].Designations, Is.Empty, "granite 不符合 steel 過濾");
    }

    [Test]
    public void HarvestOnlyMarksRipePlants()
    {
        string text = _tools.DesignateArea("harvest", useSelection: false, 0, 0, 10, 10, "");
        Assert.That(text, Does.Contain("Marked 1 for harvesting").And.Contain("1 not applicable"));
        Assert.That(_world.Calls, Is.EqualTo(["AddDesignationOnThing(5,HarvestPlant)"]));
    }

    [Test]
    public void DeconstructOnlyPlayerBuildings()
    {
        string text = _tools.DesignateArea("deconstruct", useSelection: false, 0, 0, 10, 10, "");
        Assert.That(text, Does.Contain("Marked 1 for deconstruction"));
        Assert.That(_world.Calls, Is.EqualTo(["AddDesignationOnThing(7,Deconstruct)"]));
    }

    [Test]
    public void SelectionIsUsedWhenRequested()
    {
        _world.Selection.Add(_world.Things[3]);
        _world.Selection.Add(_world.Things[4]);
        string text = _tools.DesignateArea("mine", useSelection: true, 0, 0, 0, 0, "");
        Assert.That(text, Is.EqualTo("Marked 1 for mining."));
        Assert.That(_world.Calls, Is.EqualTo(["AddDesignationOnCell(50,50,Mine)"]));
    }

    [Test]
    public void EmptySelectionIsAnError()
    {
        Assert.That(_tools.DesignateArea("mine", useSelection: true, 0, 0, 0, 0, ""), Does.StartWith("Error:").And.Contain("selection"));
    }

    [Test]
    public void DesignateAndCancelRoofAndHomeAreas()
    {
        string addRoof = _tools.DesignateArea("build_roof", useSelection: false, 2, 2, 4, 4);
        string removeRoof = _tools.DesignateArea("remove_roof", useSelection: false, 5, 5, 6, 6);
        string clearHome = _tools.CancelDesignation("home", useSelection: false, 1, 1, 2, 2);

        Assert.That(addRoof, Does.Contain("Marked 9 cell(s) for build_roof"));
        Assert.That(removeRoof, Does.Contain("Marked 4 cell(s) for remove_roof"));
        Assert.That(clearHome, Does.Contain("Cleared 4 cell(s) for home"));
        Assert.That(_tools.DesignateArea("build_roof", useSelection: true, 0, 0, 1, 1), Does.StartWith("Error:"));
        Assert.That(_world.MapAreaCalls, Has.Count.EqualTo(3));
    }

    [Test]
    public void UnknownKindAndOutOfBoundsAreErrors()
    {
        Assert.That(_tools.DesignateArea("paint", useSelection: false, 0, 0, 10, 10, ""), Does.StartWith("Error:").And.Contain("cut_plants"));
        Assert.That(_tools.DesignateArea("mine", useSelection: false, 0, 0, 999, 10, ""), Does.StartWith("Error:").And.Contain("outside"));
    }

    [Test]
    public void NothingMatchingIsAnErrorThatSuggestsFindThings()
    {
        Assert.That(_tools.DesignateArea("mine", useSelection: false, 20, 20, 30, 30, "gold"), Does.StartWith("Error:").And.Contain("find_things"));
    }

    [Test]
    public void CancelRemovesOnlyExistingMarks()
    {
        _world.Things[0].Designations = ["Mine"];
        _world.Things[4].Designations = ["HarvestPlant"];
        string text = _tools.CancelDesignation("mine", useSelection: false, 0, 0, 10, 10);
        Assert.That(text, Is.EqualTo("Removed 1 mining mark(s)."));
        Assert.That(_world.Things[0].Designations, Is.Empty);
        Assert.That(_world.Things[4].Designations, Does.Contain("HarvestPlant"));
        Assert.That(_tools.CancelDesignation("mine", useSelection: false, 0, 0, 10, 10), Does.Contain("No mining marks"));
    }

    [TestCase("墙")]
    [TestCase("wall")]
    public void MaterialInTheBuildingNameIsSplitOff(string label)
    {
        _world.Buildables = [new DefInfo("Wall", label), new DefInfo("Campfire", "篝火")];
        _world.BuildingInfos["Wall"] = new BuildingInfo { DefName = "Wall", StuffCount = 5, Width = 1, Height = 1 };
        _world.BuildingInfos["Campfire"] = new BuildingInfo { DefName = "Campfire", Width = 1, Height = 1 };
        Assert.That(_tools.PlaceBlueprint("wood wall", "single", 10, 20, -1, -1, 0, "wood"), Does.StartWith($"Placed 1 {label} (WoodLog)"));
        Assert.That(_tools.PlaceBlueprint("wood wall", "single", 11, 20), Does.StartWith($"Placed 1 {label} (WoodLog)"));
        Assert.That(_tools.PlaceBlueprint("wood wall", "single", 12, 20, -1, -1, 0, "steel"), Does.StartWith("Error:"), "材料互相矛盾時不猜");
        Assert.That(_tools.PlaceBlueprint("wood campfire", "single", 12, 20), Does.Not.Contain("WoodLog"), "不吃材料的建築不報材料");
    }

    [Test]
    public void BlueprintLinePlacesNothingWhenAnyCellIsBlocked()
    {
        _world.BlockedCells[(12, 20)] = "space already occupied";
        string text = _tools.PlaceBlueprint("wall", "line", 10, 20, 14, 20, 0, "wood");
        Assert.That(text, Does.StartWith("Error: placed nothing: 1 of 5 wall (WoodLog) blueprint(s)").And.Contain("(12,20): space already occupied"));
        Assert.That(_world.Blueprints, Is.Empty, "放不完整就一個都不放，不留半道牆");
    }

    [Test]
    public void BlueprintLinePlacesEveryCellWhenAllFit()
    {
        string text = _tools.PlaceBlueprint("wall", "line", 10, 20, 14, 20, 0, "wood");
        Assert.That(text, Does.StartWith("Placed 5 wall (WoodLog) blueprint(s) from (10,20) to (14,20) (line)."));
        Assert.That(_world.Blueprints.Select(b => b.X), Is.EqualTo([10, 11, 12, 13, 14]));
        Assert.That(_world.Blueprints.TrueForAll(b => b.Def == "Wall" && b.Stuff == "WoodLog"), Is.True);
    }

    [Test]
    public void BlueprintLineWalksFromTheStartTowardTheEnd()
    {
        _tools.PlaceBlueprint("wall", "line", 5, 9, 5, 7, 0, "");
        Assert.That(_world.Blueprints.Select(b => b.Z), Is.EqualTo([9, 8, 7]));
    }

    [Test]
    public void SingleBlueprintWithDefaultStuffIgnoresTheSecondCorner()
    {
        string text = _tools.PlaceBlueprint("Bed", "single", 3, 3, 90, 90, 1, "");
        Assert.That(text, Is.EqualTo("Placed 1 bed blueprint(s) at (3,3)."));
        Assert.That(_world.Blueprints.Single().Rotation, Is.EqualTo(1));
        Assert.That(_world.Blueprints.Single().Stuff, Is.Empty);
    }

    [Test]
    public void BlueprintFillCoversTheWholeRectangle()
    {
        string text = _tools.PlaceBlueprint("wall", "fill", 4, 3, 2, 2, 0, "");
        Assert.That(text, Does.StartWith("Placed 6 wall blueprint(s) from (4,3) to (2,2) (fill)."));
        Assert.That(_world.Blueprints.Select(b => (b.X, b.Z)), Is.EquivalentTo([(2, 2), (3, 2), (4, 2), (2, 3), (3, 3), (4, 3)]));
    }

    [Test]
    public void BlueprintOutlinePlacesOnlyTheBorder()
    {
        string text = _tools.PlaceBlueprint("wall", "outline", 10, 10, 13, 12, 0, "");
        Assert.That(text, Does.StartWith("Placed 10 wall blueprint(s) from (10,10) to (13,12) (outline)."));
        Assert.That(text, Does.EndWith(" Outer size 4x3 (east-west x north-south), interior 2x1. Sides: north z=12, south z=10, west x=10, east x=13."));
        Assert.That(_world.Blueprints.Exists(b => b.X == 11 && b.Z == 11), Is.False, "內部不放");
        Assert.That(_world.Blueprints.Exists(b => b.X == 12 && b.Z == 11), Is.False);
    }

    /// <summary>一個 3x3 小房型：四角是牆、北牆中間是門、中央鋪地板。</summary>
    private void AddTinyLayout()
    {
        _world.LayoutList.Add(new LayoutInfo { DefName = "RimAgent_Tiny", Label = "tiny room", Description = "test room", Width = 3, Height = 3 });
        _world.LayoutPieces["RimAgent_Tiny"] =
        [
            new LayoutPiece { DefName = "Wall", Part = LayoutPart.Wall, X = 0, Z = 0 },
            new LayoutPiece { DefName = "Wall", Part = LayoutPart.Wall, X = 2, Z = 0 },
            new LayoutPiece { DefName = "Door", Part = LayoutPart.Wall, X = 1, Z = 2, Rotation = 0 },
            new LayoutPiece { DefName = "Bed", StuffDefName = "WoodLog", X = 1, Z = 1 },
            new LayoutPiece { DefName = "WoodPlankFloor", Part = LayoutPart.Floor, X = 1, Z = 1 }
        ];
    }

    [Test]
    public void LayoutListHasOneShortLineEachAndSearchShowsFullDescriptions()
    {
        AddTinyLayout();
        string tail = new string('x', 300) + " cold store";
        _world.LayoutList.Add(new LayoutInfo { DefName = "RimAgent_A", Label = "alpha", Description = tail, Width = 13, Height = 13 });
        _world.LayoutList.Add(new LayoutInfo { DefName = "RimAgent_B", Label = "beta", Description = "b", Width = 13, Height = 13 });

        string list = _tools.PlaceBlueprint("", "layout", 10, 10);
        Assert.That(list.Split('\n'), Has.Length.EqualTo(4));
        Assert.That(list, Does.Not.Contain("cold store"));
        Assert.That(_tools.PlaceBlueprint("cold store", "layout", 10, 10), Does.StartWith("Error:").And.Contain(tail).And.Not.Contain("beta"));
    }

    [Test]
    public void HaulMarksWarnWhenNoStorageAcceptsThem()
    {
        _world.Things.Add(new ThingInfo { Id = 901, Label = "limestone chunk", DefName = "ChunkLimestone", Kind = ThingKind.Item, X = 40, Z = 40 });
        Assert.That(_tools.DesignateArea("haul", useSelection: false, 40, 40, 40, 40), Does.Not.Contain("no storage"));
        _world.NoStorageFor.Add(901);
        Assert.That(_tools.DesignateArea("haul", useSelection: false, 40, 40, 40, 40), Does.Contain("already marked").And.Contain("no storage accepts 1 of them (limestone chunk)"));
    }

    [Test]
    public void RefusedOutlineDoesNotReadItsInterior()
    {
        _world.BlockedCells[(10, 10)] = "blocked";
        _world.BuildingInfos["Wall"] = new BuildingInfo { DefName = "Wall", Width = 1, Height = 1, TerrainAffordance = "Heavy" };
        int before = _world.CellsRead;
        Assert.That(_tools.PlaceBlueprint("wall", "outline", 10, 10, 60, 60), Does.StartWith("Error:").And.Contain("blocked"));
        Assert.That(_world.CellsRead, Is.EqualTo(before));
    }

    [Test]
    public void WeakGroundPointsAtFirmGround()
    {
        for (int x = 10; x <= 70; x++)
        {
            for (int z = 10; z <= 75; z++)
            {
                if (x is < 30 or > 34 || z is < 50 or > 53) _world.LightOnlyCells.Add((x, z));
            }
        }
        _world.BlockedCells[(41, 44)] = "needs medium ground";
        _world.BuildingInfos["Bed"] = new BuildingInfo { DefName = "Bed", Width = 1, Height = 2, TerrainAffordance = "Medium" };
        Assert.That(_tools.PlaceBlueprint("bed", "single", 41, 44), Does.Contain("too weak (needs Medium support)").And.Contain("cells that holds it: (30,50)-(34,53), 5x4"));
        _world.BuildingInfos["Bed"].Width = 6;
        Assert.That(_tools.PlaceBlueprint("bed", "single", 41, 44), Does.Contain("Nothing within 24 cells holds it"), "矩形裝不下就不能說放得下");
        _world.BuildingInfos["Bed"].Width = 1;
        Assert.That(_tools.PlaceBlueprint("bed", "single", -1, 0), Does.StartWith("Error:").And.Not.Contain("too weak"), "地圖外的格子不能讀");
        Assert.That(_tools.PlaceBlueprint("bed", "single", 5, _world.GetMapBounds().Height - 1), Does.Not.Contain("too weak"));
        _world.BuildingInfos["Bed"].TerrainAffordance = "Light";
        Assert.That(_tools.PlaceBlueprint("bed", "single", 41, 44), Does.Not.Contain("too weak"));
    }

    [Test]
    public void BlockedLargeBuildingListsNearbyCentersThatFit()
    {
        _world.BlockedCells[(41, 44)] = "interaction spot blocked";
        _world.BuildingInfos["Bed"] = new BuildingInfo { DefName = "Bed", Width = 1, Height = 2 };
        Assert.That(_tools.PlaceBlueprint("bed", "single", 41, 44), Does.Contain("interaction spot blocked").And.Contain("(40,44) rotation 0").And.Not.Contain("rotation 1"));
        _world.BlockedCells.Clear();
        _world.BlockedStuff[("Bed", string.Empty)] = "cannot be made of that";
        Assert.That(_tools.PlaceBlueprint("bed", "single", 41, 44), Does.StartWith("Error:").And.Not.Contain("within 3"));
        Assert.That(_world.Blueprints, Is.Empty);
    }

    [Test]
    public void LineWithoutSecondCornerIsRefused()
    {
        Assert.That(_tools.PlaceBlueprint("wall", "line", 3, 3), Does.StartWith("Error:").And.Contain("needs x2 and z2"));
        Assert.That(_tools.PlaceBlueprint("wall", "fill", 120, 110), Does.StartWith("Error:").And.Contain("needs x2 and z2"));
        Assert.That(_world.Blueprints, Is.Empty);
    }

    [Test]
    public void LayoutWithEmptyNameListsLayouts()
    {
        AddTinyLayout();
        string text = _tools.PlaceBlueprint("", "layout", 10, 10, 0, 0, 0, "");
        Assert.That(text, Does.Contain("tiny room (RimAgent_Tiny) 3x3: test room"));
        Assert.That(_world.Blueprints, Is.Empty);
    }

    [Test]
    public void LayoutPlacesEveryPieceAroundTheCenter()
    {
        AddTinyLayout();
        string text = _tools.PlaceBlueprint("tiny room", "layout", 10, 10, 0, 0, 0, "");
        Assert.That(text, Does.StartWith("Placed all 5").And.Contain("(9,9)-(11,11)"));
        Assert.That(_world.Blueprints, Does.Contain(("Door", 10, 11, 0, "")));
        Assert.That(_world.Blueprints, Does.Contain(("Bed", 10, 10, 0, "WoodLog")));
    }

    [Test]
    public void LayoutStuffOverridesStuffableAndFallsBackWhenRefused()
    {
        AddTinyLayout();
        _world.BuildingInfos["Wall"] = new BuildingInfo { DefName = "Wall", Label = "wall", StuffCount = 5 };
        _world.BuildingInfos["Bed"] = new BuildingInfo { DefName = "Bed", Label = "bed", StuffCount = 45 };
        _world.BlockedStuff[("Bed", "BlocksGranite")] = "bed cannot be made of granite blocks";

        string text = _tools.PlaceBlueprint("RimAgent_Tiny", "layout", 10, 10, 0, 0, 0, "granite blocks");

        Assert.That(text, Does.StartWith("Placed all 5").And.Contain("Kept the layout's own material or floor (the requested one was refused): bed."));
        Assert.That(_world.Blueprints, Does.Contain(("Wall", 9, 9, 0, "BlocksGranite")));
        Assert.That(_world.Blueprints, Does.Contain(("Bed", 10, 10, 0, "WoodLog")));
        Assert.That(_world.Blueprints, Does.Contain(("WoodPlankFloor", 10, 10, 0, "")));
    }

    /// <summary>牆（含門）、地板、家具各自指定材料。</summary>
    [Test]
    public void LayoutSetsWallsFloorAndFurnitureIndependently()
    {
        AddTinyLayout();
        AddFloorAndStuffInfos();

        string text = _tools.PlaceBlueprint("tiny room", "layout", 10, 10, 0, 0, 0, "walls=granite blocks; floor=steel tile; furniture=steel");

        Assert.That(text, Does.StartWith("Placed all 5").And.Contain("walls BlocksGranite, floor MetalTile, furniture Steel"));
        Assert.That(_world.Blueprints, Does.Contain(("Wall", 9, 9, 0, "BlocksGranite")));
        Assert.That(_world.Blueprints, Does.Contain(("Door", 10, 11, 0, "BlocksGranite")));
        Assert.That(_world.Blueprints, Does.Contain(("Bed", 10, 10, 0, "Steel")));
        Assert.That(_world.Blueprints, Does.Contain(("MetalTile", 10, 10, 0, "")));
    }

    [Test]
    public void LayoutKeepsOmittedPartsAndFallsBackWhenFloorIsRefused()
    {
        AddTinyLayout();
        AddFloorAndStuffInfos();
        _world.BlockedStuff[("MetalTile", "")] = "steel tile needs heavy support";

        string text = _tools.PlaceBlueprint("tiny room", "layout", 10, 10, 0, 0, 0, "floor: steel tile");

        Assert.That(text, Does.Contain("Kept the layout's own material or floor"));
        Assert.That(_world.Blueprints, Does.Contain(("Wall", 9, 9, 0, "")));
        Assert.That(_world.Blueprints, Does.Contain(("Bed", 10, 10, 0, "WoodLog")));
        Assert.That(_world.Blueprints, Does.Contain(("WoodPlankFloor", 10, 10, 0, "")));
    }

    [Test]
    public void LayoutRejectsUnknownPartsAndNonFloors()
    {
        AddTinyLayout();
        AddFloorAndStuffInfos();

        Assert.That(_tools.PlaceBlueprint("tiny room", "layout", 10, 10, 0, 0, 0, "roof=steel"), Does.StartWith("Error:").And.Contain("unknown part"));
        Assert.That(_tools.PlaceBlueprint("tiny room", "layout", 10, 10, 0, 0, 0, "floor=bed"), Does.StartWith("Error:").And.Contain("not a floor"));
        Assert.That(_tools.PlaceBlueprint("tiny room", "layout", 10, 10, 0, 0, 0, "walls=unobtainium"), Does.StartWith("Error:"));
        Assert.That(_world.Blueprints, Is.Empty);
    }

    private void AddFloorAndStuffInfos()
    {
        _world.Buildables = [.. _world.Buildables, new DefInfo("MetalTile", "steel tile"), new DefInfo("WoodPlankFloor", "wood floor")];
        _world.BuildingInfos["MetalTile"] = new BuildingInfo { DefName = "MetalTile", Label = "steel tile", IsTerrain = true };
        _world.BuildingInfos["WoodPlankFloor"] = new BuildingInfo { DefName = "WoodPlankFloor", Label = "wood floor", IsTerrain = true };
        _world.BuildingInfos["Wall"] = new BuildingInfo { DefName = "Wall", Label = "wall", StuffCount = 5 };
        _world.BuildingInfos["Door"] = new BuildingInfo { DefName = "Door", Label = "door", StuffCount = 5 };
        _world.BuildingInfos["Bed"] = new BuildingInfo { DefName = "Bed", Label = "bed", StuffCount = 45 };
    }

    [Test]
    public void LayoutGroupsFailuresByThingAndReason()
    {
        AddTinyLayout();
        _world.BlockedCells[(9, 9)] = "space already occupied";
        _world.BlockedCells[(11, 9)] = "space already occupied";

        string text = _tools.PlaceBlueprint("tiny room", "layout", 10, 10, 0, 0, 0, "");

        Assert.That(text, Does.StartWith("Error: placed nothing: 2 of 5 parts").And.Contain("Wall: space already occupied (x2)"));
        Assert.That(_world.Blueprints, Is.Empty, "房型缺任何一件就整間都不放");
    }

    [Test]
    public void LayoutRefusesWhenItLeavesTheMap()
    {
        AddTinyLayout();
        string text = _tools.PlaceBlueprint("tiny room", "layout", 0, 0, 0, 0, 0, "");
        Assert.That(text, Does.StartWith("Error:").And.Contain("leaves the map"));
        Assert.That(_world.Blueprints, Is.Empty);
    }

    [Test]
    public void LayoutIsRefusedWhenTurnedOff()
    {
        AddTinyLayout();
        var off = new BuildTools(_world, layoutsEnabled: () => false);
        Assert.That(off.PlaceBlueprint("tiny room", "layout", 10, 10, 0, 0, 0, ""), Does.StartWith("Error:").And.Contain("turned off"));
        Assert.That(_world.Blueprints, Is.Empty);
    }

    [Test]
    public void BlueprintDescriptionOmitsLayoutWhenTurnedOff()
    {
        string Description(bool enabled) => new AgentToolRegistry(_world, new AgentTranscript(), undo: null, gate: null, layoutsEnabled: () => enabled)
            .All.OfType<AIFunction>().Single(f => f.Name == "place_blueprint").Description;

        string on = Description(enabled: true);
        Assert.That(on, Does.Contain("layout"));
        Assert.That(on, Does.Contain("use a layout by default"), "開啟房型時蓋房間預設用房型");
        Assert.That(on.IndexOf("shape: layout", System.StringComparison.Ordinal), Is.LessThan(on.IndexOf("single (", System.StringComparison.Ordinal)), "layout 排在 shape 說明最前面");
        Assert.That(Description(enabled: false), Does.Not.Contain("layout").And.Contain("outline"));
    }

    [Test]
    public void BlueprintErrorsForUnknownBuildingShapeRotationBentLineAndSize()
    {
        Assert.That(_tools.PlaceBlueprint("teleporter", "single", 3, 3, 3, 3, 0, ""), Does.StartWith("Error:").And.Contain("buildable"));
        Assert.That(_tools.PlaceBlueprint("wall", "circle", 3, 3, 5, 5, 0, ""), Does.StartWith("Error:").And.Contain("single, line, fill, outline or layout"));
        Assert.That(_tools.PlaceBlueprint("wall", "single", 3, 3, 3, 3, 7, ""), Does.StartWith("Error:").And.Contain("rotation"));
        Assert.That(_tools.PlaceBlueprint("wall", "line", 3, 3, 5, 5, 0, ""), Does.StartWith("Error:").And.Contain("straight"));
        Assert.That(_tools.PlaceBlueprint("wall", "fill", 0, 0, 20, 19, 0, ""), Does.StartWith("Error:").And.Contain("420 cells"));
        Assert.That(_world.Blueprints, Is.Empty);
    }

    [Test]
    public void BlueprintOutsideMapCellsAreReported()
    {
        Assert.That(_tools.PlaceBlueprint("wall", "line", 99, 99, 101, 99, 0, ""), Does.StartWith("Error: placed nothing").And.Contain("outside the map"));
        Assert.That(_world.Blueprints, Is.Empty);
        Assert.That(_tools.PlaceBlueprint("wall", "single", 200, 200, 200, 200, 0, ""), Does.StartWith("Error:").And.Contain("outside"));
    }

    [Test]
    public void AmbiguousStuffIsAnError()
    {
        _world.Stuffs = [new DefInfo("WoodLog", "wood"), new DefInfo("WoodPlanks", "wooden planks")];
        Assert.That(_tools.PlaceBlueprint("wall", "single", 3, 3, 3, 3, 0, "woo"), Does.StartWith("Error:").And.Contain("WoodLog").And.Contain("WoodPlanks"));
    }

    private void AddShipParts()
    {
        _world.Buildables = [.. _world.Buildables, new DefInfo("Ship_Reactor", "ship reactor"), new DefInfo("Ship_SensorCluster", "ship sensor cluster")];
        _world.BuildingInfos["Ship_Reactor"] = new BuildingInfo
        {
            DefName = "Ship_Reactor",
            Label = "ship reactor",
            Width = 6,
            Height = 7,
            Costs = [new BuildingCost { Label = "steel", Count = 350 }, new BuildingCost { Label = "plasteel", Count = 280 }],
            TerrainAffordance = "Heavy",
            Research = [new BuildingResearch { Label = "ship reactor", Done = false }],
            ConstructionSkill = 8,
            PlaceWorkers = ["PlaceWorker_NotUnderRoof"],
            ShipPart = true,
            PowerWatts = -1000f
        };
        _world.BuildingInfos["Ship_SensorCluster"] = new BuildingInfo { DefName = "Ship_SensorCluster", Label = "ship sensor cluster", Width = 2, Height = 2 };
    }

    [Test]
    public void LargeBlueprintReportsSizeRotationAndCoveredRectangle()
    {
        AddShipParts();

        string text = _tools.PlaceBlueprint("ship reactor", "single", 41, 45, 41, 45, 0, "");

        Assert.That(text, Is.EqualTo("Placed 1 ship reactor blueprint(s) at (41,45). Size 6x7, rotation 0, covers (39,42)-(44,48)."));
    }

    [Test]
    public void RotatedLargeBlueprintSwapsSizeAndShiftsEvenSides()
    {
        AddShipParts();

        string text = _tools.PlaceBlueprint("ship reactor", "single", 41, 45, 41, 45, 1, "");

        Assert.That(text, Does.Contain("Size 7x6, rotation 1, covers (38,42)-(44,47)."));
    }

    [TestCase(0, 10, 20, 11, 21)]
    [TestCase(1, 10, 19, 11, 20)]
    [TestCase(2, 9, 19, 10, 20)]
    [TestCase(3, 9, 20, 10, 21)]
    public void TwoByTwoFootprintFollowsVanillaCenterRule(int rotation, int minX, int minZ, int maxX, int maxZ)
    {
        var info = new BuildingInfo { Width = 2, Height = 2 };

        CellRectSpec rect = BuildTools.OccupiedRect(10, 20, rotation, info);

        Assert.That((rect.MinX, rect.MinZ, rect.MaxX, rect.MaxZ), Is.EqualTo((minX, minZ, maxX, maxZ)));
    }

    [Test]
    public void OneByOneAndOddSizesStayCentered()
    {
        Assert.That(BuildTools.OccupiedRect(5, 5, 3, new BuildingInfo { Width = 1, Height = 1 }).ToString(), Is.EqualTo("(5,5)-(5,5)"));
        Assert.That(BuildTools.OccupiedRect(5, 5, 1, new BuildingInfo { Width = 3, Height = 1 }).ToString(), Is.EqualTo("(5,4)-(5,6)"));
    }

    [Test]
    public void OneByOneThingsKeepTheShortMessage()
    {
        _world.BuildingInfos["Wall"] = new BuildingInfo { DefName = "Wall", Label = "wall" };

        Assert.That(_tools.PlaceBlueprint("wall", "single", 3, 3, 3, 3, 0, ""), Is.EqualTo("Placed 1 wall blueprint(s) at (3,3)."));
    }

    [Test]
    public void LargeBlueprintsThatOverlapEachOtherPlaceNothing()
    {
        AddShipParts();

        string text = _tools.PlaceBlueprint("Ship_SensorCluster", "line", 10, 10, 20, 10, 0, "");

        Assert.That(text, Does.StartWith("Error: placed nothing")
            .And.Contain("(11,10) (would cover (11,10)-(12,11)): overlaps another blueprint of this call"));
        Assert.That(_world.Blueprints, Is.Empty);
    }

    [Test]
    public void RefusedLargeBlueprintShowsWhatItWouldCoverAndTheGameReason()
    {
        AddShipParts();
        _world.BlockedCells[(41, 44)] = "Space already occupied (blocked by: ship reactor (blueprint) #77 (39,42)-(44,48))";

        string text = _tools.PlaceBlueprint("Ship_SensorCluster", "single", 41, 44, 41, 44, 0, "");

        Assert.That(text, Does.StartWith("Error: placed nothing: 1 of 1 ship sensor cluster blueprint(s)"));
        Assert.That(text, Does.Contain("(41,44) (would cover (41,44)-(42,45)): Space already occupied (blocked by: ship reactor (blueprint) #77 (39,42)-(44,48))"));
    }

    [Test]
    public void RefusedSmallBlueprintKeepsTheShortFailureText()
    {
        _world.BlockedCells[(12, 20)] = "space already occupied";

        Assert.That(_tools.PlaceBlueprint("wall", "single", 12, 20, 12, 20, 0, ""), Does.Contain("(12,20): space already occupied").And.Not.Contain("would cover"));
    }

    [Test]
    public void BuildingInfoListsSizeCostResearchAndPlacementRules()
    {
        AddShipParts();

        string text = LookupBuilding("ship reactor");

        Assert.That(text, Does.StartWith("ship reactor (Ship_Reactor), thing"));
        Assert.That(text, Does.Contain("Building:\nSize: 6x7").Or.Contain("Building:\r\nSize: 6x7"));
        Assert.That(text, Does.Contain("Size: 6x7 (x by z, facing north). Rotation 1 or 3 (east/west) makes it 7x6."));
        Assert.That(text, Does.Contain("place_blueprint x,z is the center cell"));
        Assert.That(text, Does.Contain("Cost: steel x350, plasteel x280"));
        Assert.That(text, Does.Contain("Ground: needs Heavy support under every covered cell."));
        Assert.That(text, Does.Contain("Research: ship reactor (NOT done)"));
        Assert.That(text, Does.Contain("Builder skill: construction 8."));
        Assert.That(text, Does.Contain("Placement: PlaceWorker_NotUnderRoof -> must not be under a roof"));
        Assert.That(text, Does.Contain("Ship part:"));
        Assert.That(text, Does.Contain("Power: produces 1000 W."));
        Assert.That(text, Does.Not.Contain("Interaction cell"));
    }

    [Test]
    public void BuildingInfoCoversMaterialsInteractionCellAndUnknownPlaceWorkers()
    {
        _world.BuildingInfos["Bed"] = new BuildingInfo
        {
            DefName = "Bed",
            Label = "bed",
            Width = 1,
            Height = 2,
            Costs = [new BuildingCost { Label = "cloth", Count = 5 }],
            StuffCount = 40,
            StuffCategories = ["metallic", "woody"],
            AffordanceFromStuff = true,
            TerrainAffordance = "Light",
            PlaceWorkers = ["PlaceWorker_Heater", "Placeworker_AttachedToWall"],
            PowerWatts = 120f,
            InteractionOffsets = [(0, -1)]
        };

        string text = LookupBuilding("Bed");

        Assert.That(text, Does.Contain("Cost: cloth x5, 40 of a material (metallic, woody)"));
        Assert.That(text, Does.Contain("Ground: needs Light support under every covered cell (may depend on the material)."));
        Assert.That(text, Does.Contain("Research: none."));
        Assert.That(text, Does.Contain("Placement: PlaceWorker_Heater; Placeworker_AttachedToWall -> must be attached to a wall"));
        Assert.That(text, Does.Contain("Power: uses 120 W."));
        Assert.That(text, Does.Contain("Interaction cell: offset (0,-1) from the center when facing north"));
        Assert.That(text, Does.Not.Contain("Ship part"));
    }

    [Test]
    public void BuildingInfoOfASquareOrUnitThingSaysRotationKeepsTheFootprint()
    {
        _world.BuildingInfos["Wall"] = new BuildingInfo { DefName = "Wall", Label = "wall" };

        string text = LookupBuilding("wall");

        Assert.That(text, Does.Contain("Size: 1x1 (x by z, facing north). Rotation does not change the footprint."));
        Assert.That(text, Does.Contain("Cost: none"));
        Assert.That(text, Does.Not.Contain("center cell"));
    }

    [Test]
    public void LookupShowsAllDefsWhenTheNameMatchesFew()
    {
        _world.AddLookup(new DefLookupInfo { Kind = DefLookupKind.Thing, DefName = "RawCorn", Label = "corn" });
        _world.AddLookup(new DefLookupInfo { Kind = DefLookupKind.Thing, DefName = "Plant_Corn", Label = "corn" });
        Assert.That(_lookup.LookupDef("corn"), Does.StartWith("\"corn\" matches 2").And.Contain("corn (RawCorn)").And.Contain("corn (Plant_Corn)"));
        foreach (string more in new[] { "Meal_Corn", "Corn_B", "Corn_C" }) _world.AddLookup(new DefLookupInfo { Kind = DefLookupKind.Thing, DefName = more, Label = "corn" });
        Assert.That(_lookup.LookupDef("corn"), Does.StartWith("Error:").And.Contain("Use the exact defName"));
    }

    [Test]
    public void LookupErrorsForUnknownNamesKindsAndMissingData()
    {
        _world.AddLookup(new DefLookupInfo { Kind = DefLookupKind.Thing, DefName = "Steel", Label = "steel" });

        Assert.That(_lookup.LookupDef("teleporter"), Does.StartWith("Error:").And.Contain("def"));
        Assert.That(_lookup.LookupDef("steel", "spell"), Does.StartWith("Error: unknown kind \"spell\""));
        Assert.That(_lookup.LookupDef("steel", "research"), Does.StartWith("Error:").And.Contain("research"));
    }

    [Test]
    public void LookupWithWrongKindPointsToTheKindThatHasIt()
    {
        _world.AddLookup(new DefLookupInfo { Kind = DefLookupKind.Hediff, DefName = "PegLeg", Label = "木腿" });
        _world.AddLookup(new DefLookupInfo { Kind = DefLookupKind.Thing, DefName = "SimpleProstheticLeg", Label = "假腿" });

        string text = _lookup.LookupDef("peg leg", DefLookupKind.Thing);

        Assert.That(text, Does.StartWith("Error:").And.Contain("PegLeg (木腿), hediff"));
    }

    [Test]
    public void LookupWithWrongKindAlsoNamesTheSurgeryBesideAnExactHediff()
    {
        _world.AddLookup(new DefLookupInfo { Kind = DefLookupKind.Hediff, DefName = "PegLeg", Label = "木腿" });
        _world.AddLookup(new DefLookupInfo { Kind = DefLookupKind.Recipe, DefName = "InstallPegLeg", Label = "安装木腿" });

        string text = _lookup.LookupDef("peg leg", DefLookupKind.Thing);

        Assert.That(text, Does.Contain("PegLeg (木腿), hediff").And.Contain("InstallPegLeg (安装木腿), recipe"));
    }

    [Test]
    public void SurgeriesAndBillsAreLookedUpAsRecipesAfterOtherKinds()
    {
        _world.AddLookup(new DefLookupInfo { Kind = DefLookupKind.Recipe, DefName = "InstallPegLeg", Label = "安装木腿", Facts = ["Surgery: schedule it on a colonist with schedule_surgery."] });
        _world.AddLookup(new DefLookupInfo { Kind = DefLookupKind.Recipe, DefName = "Make_ComponentIndustrial", Label = "制作零部件" });
        _world.AddLookup(new DefLookupInfo { Kind = DefLookupKind.Thing, DefName = "ComponentIndustrial", Label = "零部件" });

        Assert.That(_lookup.LookupDef("install peg leg"), Does.StartWith("安装木腿 (InstallPegLeg), recipe").And.Contain("schedule_surgery"));
        Assert.That(_lookup.LookupDef("InstallPegLeg", DefLookupKind.Thing), Does.StartWith("Error:").And.Contain("InstallPegLeg (安装木腿), recipe"));
        Assert.That(_lookup.LookupDef("component"), Does.StartWith("零部件 (ComponentIndustrial), thing"));
        Assert.That(_lookup.LookupDef("零部件", DefLookupKind.Recipe), Does.StartWith("制作零部件 (Make_ComponentIndustrial), recipe"));
    }

    [Test]
    public void SeveralMatchingRecipesAreListedWhenKindIsEmpty()
    {
        _world.AddLookup(new DefLookupInfo { Kind = DefLookupKind.Recipe, DefName = "InstallBionicArm", Label = "安装仿生臂" });
        _world.AddLookup(new DefLookupInfo { Kind = DefLookupKind.Recipe, DefName = "InstallBionicLeg", Label = "安装仿生腿" });

        Assert.That(_lookup.LookupDef("install bionic"), Does.StartWith("\"install bionic\" matches 2").And.Contain("InstallBionicArm").And.Contain("InstallBionicLeg"));
    }

    [Test]
    public void LookupShowsDescriptionStatsFactsAndListsHiddenStatGroups()
    {
        var stats = new List<DefStatEntry>
        {
            new() { Category = "Basics", CategoryLabel = "Basics", Label = "Market value", Value = "33" },
            new() { Category = "BasicsNonPawn", CategoryLabel = "Basics", Label = "Mass", Value = "0.6 kg" }
        };
        for (int i = 0; i < 40; i++) stats.Add(new DefStatEntry { Category = "StuffStatFactors", CategoryLabel = "Stuff stat factors", Label = "Factor " + i.ToString(CultureInfo.InvariantCulture), Value = "x1" });
        _world.AddLookup(new DefLookupInfo
        {
            Kind = DefLookupKind.Thing,
            DefName = "ComponentIndustrial",
            Label = "component",
            Description = "Basic mechanical parts.",
            Stats = stats,
            Facts = _madeByComponent,
        });

        string text = _lookup.LookupDef("component");

        Assert.That(text, Does.StartWith("component (ComponentIndustrial), thing"));
        Assert.That(text, Does.Contain("Basic mechanical parts."));
        Assert.That(text, Does.Contain("[Basics] Market value: 33; Mass: 0.6 kg"));
        Assert.That(text, Does.Not.Contain("Factor 0"));
        Assert.That(text, Does.Contain("More stat groups (pass detail=<name> or \"all\"): Stuff stat factors (40)."));
        Assert.That(text, Does.Contain("- Made by \"make component\" (at fabrication bench) -> 1."));
        Assert.That(text, Does.Not.Contain("Building:"));

        string detail = _lookup.LookupDef("component", "", "stuff stat factors");
        Assert.That(detail, Does.Contain("Factor 39").And.Not.Contain("Market value"));
        Assert.That(detail, Does.Contain("More stat groups (pass detail=<name> or \"all\"): Basics (2)."));
        Assert.That(_lookup.LookupDef("component", "", "all"), Does.Contain("Factor 39").And.Contain("Market value").And.Not.Contain("More stat groups"));
        Assert.That(_lookup.LookupDef("component", "", "Weapon"), Does.Contain("No stat group \"Weapon\"."));
    }

    [Test]
    public void LookupSearchesAllKindsAndKindNarrowsTheSearch()
    {
        _world.AddLookup(new DefLookupInfo { Kind = DefLookupKind.Hediff, DefName = "Plague", Label = "plague" });
        _world.AddLookup(new DefLookupInfo { Kind = DefLookupKind.Research, DefName = "PlagueStudies", Label = "plague studies" });

        Assert.That(_lookup.LookupDef("plague"), Does.StartWith("plague (Plague), hediff"));
        Assert.That(_lookup.LookupDef("plague", "research"), Does.StartWith("plague studies (PlagueStudies), research"));
    }

    [Test]
    public void LookupIsAnAlwaysLoadedQueryTool()
    {
        var registry = new AgentToolRegistry(_world, new AgentTranscript());

        Assert.That(registry.RiskOf("lookup_def"), Is.EqualTo(ToolRisk.Query));
        Assert.That(registry.Descriptors.Single(d => d.Name == "lookup_def").Category, Is.EqualTo(ToolCategory.Observe));
        Assert.That(ToolPacks.PackOf("lookup_def", ToolCategory.Observe), Is.Null);
        Assert.That(registry.Descriptors.Any(d => d.Name == "get_building_info"), Is.False);
    }

    [Test]
    public void FormatColonyReadinessSummarizesStockBenchesAndShortages()
    {
        string craftable = DefLookupInfo.FormatColonyReadiness(
            ownedCount: 2,
            benches: [("Machining table", 1), ("Fabrication bench", 0)],
            materials: [("Steel", 40, 60), ("Component", 6, 4)]);
        Assert.That(craftable, Is.EqualTo("Colony now: 2 in stock; benches built: Machining table x1; materials: Steel 40/60 (short 20), Component 6/4."));

        string missingBench = DefLookupInfo.FormatColonyReadiness(
            ownedCount: 0,
            benches: [("Fabrication bench", 0)],
            materials: [("Steel", 100, 60)]);
        Assert.That(missingBench, Is.EqualTo("Colony now: 0 in stock; missing bench: Fabrication bench; materials: Steel 100/60."));

        string building = DefLookupInfo.FormatColonyReadiness(
            ownedCount: null,
            benches: null,
            materials: [("Steel", 40, 100)]);
        Assert.That(building, Is.EqualTo("Colony now: materials: Steel 40/100 (short 60)."));

        Assert.That(DefLookupInfo.FormatColonyReadiness(null, [], []), Is.Null);
    }

    /// <summary>把已登記的建築規格同時登記成 lookup_def 的 thing，再查詢。</summary>
    private string LookupBuilding(string name)
    {
        foreach (BuildingInfo b in _world.BuildingInfos.Values)
        {
            if (_world.LookupDef(DefLookupKind.Thing, b.DefName) == null)
            {
                _world.AddLookup(new DefLookupInfo { Kind = DefLookupKind.Thing, DefName = b.DefName, Label = b.Label });
            }
        }
        return _lookup.LookupDef(name);
    }

    [Test]
    public void BlockedDesignationReturnsPreviewWithoutTouchingWorld()
    {
        var gated = new BuildTools(_world, new ConfirmationGate(() => AgentMode.Confirm));

        string text = gated.DesignateArea("mine", useSelection: false, 0, 0, 10, 10, "steel");

        Assert.That(text, Does.StartWith("Needs confirmation:").And.Contain("mining"));
        Assert.That(_world.Calls, Is.Empty);
        Assert.That(_world.Things.TrueForAll(t => t.Designations.Count == 0), Is.True);
    }

    [Test]
    public void BlockedBlueprintReturnsPreviewWithoutTouchingWorld()
    {
        var gated = new BuildTools(_world, new ConfirmationGate(() => AgentMode.Confirm));

        string text = gated.PlaceBlueprint("wall", "outline", 3, 3, 6, 6, 0, "");

        Assert.That(text, Does.StartWith("Needs confirmation:").And.Contain("wall"));
        Assert.That(_world.Blueprints, Is.Empty);
    }

    [Test]
    public void RemoveBlueprintRejectsNegativeCoordinates()
    {
        Assert.That(_tools.RemoveBlueprint(-5, 0, 10, 10), Does.StartWith(ToolText.ErrorPrefix));
    }

    [Test]
    public void MultiWordStuffPrefixIsSplitFromBuildableName()
    {
        _world.BuildingInfos["Wall"] = new BuildingInfo { DefName = "Wall", Label = "wall", StuffCount = 5 };

        string text = _tools.PlaceBlueprint("granite blocks wall", "single", 5, 5, 5, 5, 0, "");

        Assert.That(text, Does.StartWith("Placed 1 wall (BlocksGranite) blueprint(s)"));
        Assert.That(_world.Blueprints, Does.Contain(("Wall", 5, 5, 0, "BlocksGranite")));
    }
}
