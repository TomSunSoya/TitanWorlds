using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;

// Reproducible S3 mixed-line modules for Titan Worlds 5x equatorial grid
// (real radius 1000, 500 segments). Native prototypes only: no monitors and
// no sandbox item sources or sinks.
internal static class S3BlueprintGenerator
{
    const int Smelter = 2302, Assembler = 2304, Arm = 2013, Belt = 2003, Tower = 2201, Star = 2210, Storage = 2101;
    const double Cell = 2 * Math.PI * 1000 / 2500;
    const int Units = 10;
    const int CircuitUnits = 8;
    static readonly Dictionary<int, int> Models = new Dictionary<int, int>
    {
        { Smelter, 62 }, { Assembler, 66 }, { Arm, 43 }, { Belt, 37 }, { Tower, 44 }, { Star, 56 }, { Storage, 51 }, { 2104, 50 }, { 2212, 68 }
    };
    static readonly List<BlueprintBuilding> Parts = new List<BlueprintBuilding>();

    internal static void Main(string[] args)
    {
        Console.OutputEncoding = new System.Text.UTF8Encoding(false);
        string dir = args.Length > 0 ? args[0] : "out";
        Directory.CreateDirectory(dir);
        ExportGear(Path.Combine(dir, "s3-gear.txt"));
        ExportCopper(Path.Combine(dir, "s3-copper.txt"));
        ExportCircuit(Path.Combine(dir, "s3-circuit.txt"));
        ExportSplitCircuit(Path.Combine(dir, "s3-circuit-split.txt"));
        ExportStation(Path.Combine(dir, "s3-station.txt"));
    }

    static void ExportStation(string path)
    {
        Parts.Clear();
        int cx = 24, cy = 24;
        Place(2104, cx, cy);
        Place(Star, cx, 13.0f);
        Place(2212, cx, 17.5f);
        SaveArea(path, 48, 48, "S3 Interstellar Logistics Station with nearby native Tesla tower and artificial star");
    }

    static void SaveArea(string path, int width, int height, string desc)
    {
        var bp = new BlueprintData
        {
            gameVersion = "0.10.35.29151", time = new DateTime(2026, 12, 16, 0, 0, 0),
            shortDesc = Path.GetFileNameWithoutExtension(path), author = "Titan Worlds", customVersion = "1",
            externalFields = "", desc = desc, layout = EIconLayout.OneIcon, icon0 = 1201,
            primaryAreaIdx = 0, cursorTargetArea = 0, cursorOffset_x = (width - 1) / 2, cursorOffset_y = (height - 1) / 2,
            dragBoxSize_x = width, dragBoxSize_y = height,
            areas = new[] { new BlueprintArea { index = 0, parentIndex = -1, areaSegments = 500, width = width, height = height } },
            buildings = Parts.ToArray()
        };
        if (!bp.SaveBlueprintData(path, out var error)) throw error ?? new Exception("Save failed.");
        var check = BlueprintData.CreateFromFile(path);
        if (check?.isValid != true || check.buildings.Length != Parts.Count) throw new InvalidDataException(Path.GetFileName(path));
        Console.WriteLine($"{Path.GetFileName(path)}: {Parts.Count} objects, area {width}x{height}; " +
            string.Join(" ", Parts.GroupBy(p => p.itemId).OrderBy(g => g.Key).Select(g => g.Key + "=" + g.Count())));
    }

    static void ExportGear(string path)
    {
        Parts.Clear();
        const int ox = 6, oy = 4;
        int lastX = 4 * (Units + 1);
        var inLane = Line(ox, oy, lastX);
        var midLane = Line(ox, oy + 4, lastX);
        var outLane = Line(ox, oy + 8, lastX);
        for (int i = 0; i < Units; i++)
        {
            int col = 4 + i * 4;
            int cx = ox + col;
            Machine(Smelter, 1, cx, oy + 2, inLane[col], midLane[col], 1.0f);
            Machine(Assembler, 5, cx + 1, oy + 6, midLane[col + 1], outLane[col + 1], 1.1f);
        }
        AddPower(ox, oy, lastX, twinRows: true);
        AddStorage(ox, oy - 2, inLane[0], false, true, ox + lastX, oy + 10, outLane[lastX], true);
        Save(path, ox, oy, lastX, 24,
          "S3 Gear: iron ore -> iron ingot -> gear, 10 smelters + 10 assemblers, storage buffers, native power");
    }

    static void ExportCopper(string path)
    {
        Parts.Clear();
        const int ox = 6, oy = 4;
        int lastX = 4 * (Units + 1);
        var inLane = Line(ox, oy, lastX);
        var outLane = Line(ox, oy + 4, lastX);
        for (int i = 0; i < Units; i++)
        {
            int col = 4 + i * 4;
            int cx = ox + col;
            Machine(Smelter, 3, cx, oy + 2, inLane[col], outLane[col], 1.0f);
        }
        AddPower(ox, oy, lastX, twinRows: false);
        AddStorage(ox, oy - 2, inLane[0], false, true, ox + lastX, oy + 6, outLane[lastX], true);
        Save(path, ox, oy, lastX, 24,
          "S3 Copper: copper ore -> copper ingot, 10 smelters, storage buffers, native power");
    }

    static void ExportCircuit(string path)
    {
        Parts.Clear();
        const int ox = 6, oy = 6;
        int units = CircuitUnits;
        int lastX = 4 * (units + 1);
        int inRow = oy + 4, outRow = oy + 8;
        var inLane = Line(ox, inRow, lastX);
        var outLane = Line(ox, outRow, lastX);
        for (int i = 0; i < units; i++)
        {
            int col = 4 + i * 4;
            int cx = ox + col;
            Machine(Assembler, 50, cx + 1, oy + 6, inLane[col + 1], outLane[col + 1], 1.1f);
        }
        AddPower(ox, oy, lastX, twinRows: false, extraRow: oy + 6);
        // Two dedicated single-item input boxes (iron ingot and copper ingot)
        // feed the same mixed input lane; a third box collects circuit boards.
        float delta = (float)(1.0 / Cell);
        var boxIron = Place(Storage, ox, inRow - 2);
        var boxCopper = Place(Storage, ox + 4, inRow - 2);
        var boxOut = Place(Storage, ox + lastX, outRow + 2);
        Sorter(ox, (inRow - 2) + delta, inRow, boxIron, 1, inLane[0], -1, false);
        Sorter(ox + 4, (inRow - 2) + delta, inRow, boxCopper, 1, inLane[4], -1, false);
        Sorter(ox + lastX, outRow, (outRow + 2) - delta, outLane[lastX], -1, boxOut, 7, true);
        Save(path, ox, oy, lastX, 24,
          "S3 Circuit: iron ingot + copper ingot -> circuit board, 8 assemblers, two single-item input boxes + output box, native power");
    }

    // Keep the original shared lane available for replay of the jammed sample.
    // The independent feeder lanes expose the same native 2:1 recipe to each
    // assembler without relying on the order in which cargo reaches a merger.
    static void ExportSplitCircuit(string path)
    {
        Parts.Clear();
        const int ox = 6, oy = 6, lastX = 36, units = 5;
        const int ironRow = oy + 4, copperRow = oy + 8, center = oy + 6;
        var iron = Line(ox, ironRow, lastX);
        var copper = Line(ox, copperRow, lastX);
        float boxPort = (float)(1.0 / Cell), port = (float)(1.1 / Cell);
        // Keep the two feed boxes first so that the fixture only supplies these.
        var ironBox = Place(Storage, ox, ironRow - 2);
        var copperBox = Place(Storage, ox, copperRow + 2);
        Sorter(ox, ironRow - 2 + boxPort, ironRow, ironBox, 1, iron[0], -1, false);
        var feeder = Sorter(ox, copperRow + 2 - boxPort, copperRow, copperBox, 7, copper[0], -1, false);
        feeder.yaw = feeder.yaw2 = 180;
        for (int i = 0; i < units; i++)
        {
            int col = 1 + i * 7, x = ox + col;
            var machine = Place(Assembler, x, center);
            machine.recipeId = 50;
            machine.parameters = new[] { 0 };
            Sorter(x, ironRow, center - port, iron[col], -1, machine, 7, true);
            var second = Sorter(x, copperRow, center + port, copper[col], -1, machine, 1, true);
            second.yaw = second.yaw2 = 180;
            var outlet = Line(x + 2, center, 1);
            var box = Place(Storage, x + 5, center);
            var drain = Sorter(x + port, center, center, machine, 4, outlet[0], -1, false);
            drain.localOffset_x2 = x + 2;
            drain.yaw = drain.yaw2 = 90;
            var collect = Sorter(x + 3, center, center, outlet[1], -1, box, 10, true);
            collect.localOffset_x2 = x + 5 - boxPort;
            collect.yaw = collect.yaw2 = 90;
        }
        for (int i = 0; i <= lastX; i += 7) Place(Tower, ox + i, center);
        Place(Tower, ox + 2, ironRow - 2);
        Place(Tower, ox + 2, copperRow + 2);
        Place(Star, ox + lastX + 5, center);
        Place(Tower, ox + lastX + 9, center);
        Save(path, ox, oy, lastX, 24, "S3 Circuit, separate iron and copper belts, 5 assemblers with local output boxes");
    }

    static void AddPower(int ox, int oy, int lastX, bool twinRows, int extraRow = -1)
    {
        for (int pole = 2; pole < lastX; pole += 8)
        {
            Place(Tower, ox + pole, oy + 2);
            if (twinRows) Place(Tower, ox + pole, oy + 6);
            if (extraRow >= 0) Place(Tower, ox + pole, extraRow);
        }
        if ((lastX - 2) % 8 != 2)
        {
            Place(Tower, ox + lastX - 2, oy + 2);
            if (twinRows) Place(Tower, ox + lastX - 2, oy + 6);
        }
        var star = Place(Star, ox + lastX + 6, oy + 2);
        Place(Tower, ox + lastX + 3, oy + 4);
        Place(Tower, ox + lastX + 10, oy + 2);
    }

    static void AddStorage(int inputBoxX, int inputBoxY, BlueprintBuilding inputBeltCell, bool inputBoxAboveBelt,
        bool unused, int outputBoxX, int outputBoxY, BlueprintBuilding outputBeltCell, bool outputBoxAboveBelt)
    {
        var inputBox = Place(Storage, inputBoxX, inputBoxY);
        var outputBox = Place(Storage, outputBoxX, outputBoxY);
        float delta = (float)(1.0 / Cell);
        // Input storage -> input belt. Source port faces the belt (slot 7 is -z, slot 1 is +z).
        if (inputBoxAboveBelt)
            Sorter(inputBoxX, inputBoxY - delta, inputBeltCell.localOffset_y, inputBox, 7, inputBeltCell, -1, false);
        else
            Sorter(inputBoxX, inputBoxY + delta, inputBeltCell.localOffset_y, inputBox, 1, inputBeltCell, -1, false);
        // Output belt -> output storage. Target port faces the belt.
        if (outputBoxAboveBelt)
            Sorter(outputBoxX, outputBeltCell.localOffset_y, outputBoxY - delta, outputBeltCell, -1, outputBox, 7, true);
        else
            Sorter(outputBoxX, outputBeltCell.localOffset_y, outputBoxY + delta, outputBeltCell, -1, outputBox, 1, true);
    }

    static BlueprintBuilding Place(int id, float x, float y, float yaw = 0)
    {
        var b = new BlueprintBuilding
        {
            index = Parts.Count, areaIndex = 0, itemId = (short)id, modelIndex = (short)Models[id],
            localOffset_x = x, localOffset_x2 = x, localOffset_y = y, localOffset_y2 = y,
            yaw = yaw, yaw2 = yaw, parameters = Array.Empty<int>()
        };
        Parts.Add(b);
        return b;
    }

    static BlueprintBuilding[] Line(int x, int y, int last)
    {
        var lane = new BlueprintBuilding[last + 1];
        for (int i = 0; i <= last; i++)
        {
            var b = lane[i] = Place(Belt, x + i, y, 90);
            b.inputToSlot = 1;
            if (i > 0) { lane[i - 1].outputObj = b; lane[i - 1].outputToSlot = 1; }
        }
        return lane;
    }

    static void Machine(int item, int recipe, int x, int y, BlueprintBuilding input, BlueprintBuilding output, float port)
    {
        var m = Place(item, x, y);
        m.recipeId = recipe;
        m.parameters = new[] { 0 };
        float delta = (float)(port / Cell);
        Sorter(x, input.localOffset_y, y - delta, input, -1, m, 7, true);
        Sorter(x, y + delta, output.localOffset_y, m, 1, output, -1, false);
    }

    static BlueprintBuilding Sorter(float x, float startY, float endY, BlueprintBuilding from, int sourceSlot,
        BlueprintBuilding to, int targetSlot, bool pickup)
    {
        var s = Place(Arm, x, startY);
        s.localOffset_y2 = endY;
        s.localOffset_z = pickup ? 0f : -.0045f;
        s.localOffset_z2 = pickup ? -.0045f : 0f;
        s.inputObj = from;
        s.inputFromSlot = sourceSlot;
        s.inputToSlot = 1;
        s.outputObj = to;
        s.outputToSlot = targetSlot;
        s.outputFromSlot = 0;
        s.parameters = new[] { 2 };
        return s;
    }

    static void Save(string path, int ox, int oy, int lastX, int height, string desc)
    {
        int width = ox + lastX + 14;
        var bp = new BlueprintData
        {
            gameVersion = "0.10.35.29151",
            time = new DateTime(2026, 12, 16, 0, 0, 0),
            shortDesc = Path.GetFileNameWithoutExtension(path),
            author = "Titan Worlds",
            customVersion = "1",
            externalFields = "",
            desc = desc,
            layout = EIconLayout.OneIcon,
            icon0 = 1201,
            primaryAreaIdx = 0,
            cursorTargetArea = 0,
            cursorOffset_x = (width - 1) / 2,
            cursorOffset_y = (height - 1) / 2,
            dragBoxSize_x = width,
            dragBoxSize_y = height,
            areas = new[] { new BlueprintArea { index = 0, parentIndex = -1, areaSegments = 500, width = width, height = height } },
            buildings = Parts.ToArray()
        };
        if (!bp.SaveBlueprintData(path, out var error)) throw error ?? new Exception("Save failed.");
        var check = BlueprintData.CreateFromFile(path);
        if (check?.isValid != true || check.buildings.Length != Parts.Count) throw new InvalidDataException(Path.GetFileName(path));
        foreach (var b in check.buildings.Where(e => e.itemId == Arm))
            if (b.inputObj == null || b.outputObj == null) throw new InvalidDataException("Unconnected sorter");
        Console.WriteLine($"{Path.GetFileName(path)}: {Parts.Count} objects, area {width}x{height}; " +
            string.Join(" ", Parts.GroupBy(p => p.itemId).OrderBy(g => g.Key).Select(g => g.Key + "=" + g.Count())));
    }
}
