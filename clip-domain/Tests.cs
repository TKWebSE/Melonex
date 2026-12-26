using System;
using System.Collections.Generic;
using Dtm.Editing;

static class Tests
{
    static int count;
    static void Check(bool ok)
    {
        if (!ok) throw new Exception("Failed assertion " + (count + 1));
        count++;
    }

    static void Reject(Action action)
    {
        try { action(); }
        catch (ArgumentException) { count++; return; }
        throw new Exception("Expected invalid argument");
    }

    static void Main()
    {
        const long max = long.MaxValue;
        Reject(() => new Timeline(0));
        Reject(() => new Clip(null, "t", "s", 1, 0, 0, 1));
        Reject(() => new Clip("a", "t", " ", 1, 0, 0, 1));
        Reject(() => new Clip("a", "t", "s", 1, 0, 0, 0));
        Reject(() => new Clip("a", "t", "s", max, 0, max, 1));
        Reject(() => new Clip("a", "t", "s", 1, 0, -1, 1));
        Reject(() => new Clip("a", "t", "s", long.MinValue, 0, 0, 1));

        var p = new Timeline(48000);
        Check(p.Length == 0 && !p.Undo() && !p.Redo());
        Check(p.Seconds(24000) == 0.5m);
        Reject(() => p.Seconds(-1));
        var a = new Clip("a", "t", "s", 20, 10, 4, 12);
        p.Add(a);
        p.Move("a", "u", 20);
        Check(p.Length == 32 && p["a"].TrackId == "u" && p["a"].Offset == 4);
        Check(p.Undo() && p["a"] == a);
        Reject(() => p.Split("a", 11, "a"));
        Reject(() => p.Split("a", 10, "b"));
        Reject(() => p.Split("a", 22, "b"));
        Reject(() => p.Trim("a", 9, 11));
        Reject(() => p.Trim("a", 11, 23));
        Reject(() => p.Trim("a", 11, 11));
        Reject(() => p.Move("a", "t", max - 11));
        Reject(() => p.Move("a", " ", 1));
        Reject(() => p.Move("a", "t", -1));
        Reject(() => p.Add(a));
        Reject(() => p.Add(new Clip("b", "t", "s", 21, 0, 0, 1)));
        Reject(() => p.Duplicate("a", "a", "t", 0));
        Reject(() => p.SetFades("a", max, max));
        Reject(() => p.SetFades("a", -1, 0));
        Reject(() => p.SetGain("a", double.NaN));
        Reject(() => p.SetGain("a", double.PositiveInfinity));
        Reject(() => p.SetGain("a", -1));
        try { p.Delete("missing"); throw new Exception(); }
        catch (KeyNotFoundException) { }
        Check(p["a"] == a && p.Redo() && p.Length == 32);
        Check(p.Undo() && p.Undo() && p.Length == 0 && !p.Undo());
        Check(p.Redo());
        p.SetGain("a", 2);
        Check(!p.Redo());
        p.SetFades("a", 4, 2);
        Clip original = p["a"];
        Check(original.GainAt(9) == 0 && original.GainAt(10) == 0 &&
              original.GainAt(11) == .5 && original.GainAt(14) == 2 &&
              original.GainAt(20) == 1 && original.GainAt(21) == 0 && original.GainAt(22) == 0);

        for (int cut = 11; cut < 22; cut++)
        {
            p.Split("a", cut, "b");
            Check(p["a"].End == cut && p["b"].Start == cut && p["b"].Offset == cut - 6);
            for (int i = 10; i < 22; i++)
                Check(p["a"].GainAt(i) + p["b"].GainAt(i) == original.GainAt(i));
            Check(p.Undo() && p["a"] == original);
        }
        p.Trim("a", 11, 21);
        p.Duplicate("a", "b", "v", 0);
        p.SetGain("b", 1);
        Check(p["b"].Offset == 5 && p["b"].Length == 10 && p["b"].SourceId == "s");
        Check(p["b"].GainAt(0) == .25 && p["a"].GainAt(11) == .5);
        p.Delete("a");
        Check(p.Length == 10 && p.Undo() && p.Length == 21 && p.Redo());
        p.Add(new Clip("z", "t", "x", max, max - 2, max - 2, 2));
        p.Split("z", max - 1, "last");
        Check(p.Length == max && p["last"].Offset == max - 1 && p["last"].GainAt(max - 1) == 1);
        Check(p["last"].GainAt(max) == 0 && p["last"].GainAt(long.MinValue) == 0);
        Console.WriteLine("PASS {0} checks", count);
    }
}
