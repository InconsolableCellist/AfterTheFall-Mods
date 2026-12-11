// Console tests of Backpack's pure decisions (src/Backpack/Plan.cs), run without the game or Unity:
//   cd src/BackpackTest && dotnet.exe run -c Release
// Compiles the mod's real Plan.cs; nothing here reimplements it.
using System;
using Backpack;

class Tests
{
    static int fails;

    static void Say(bool ok, string what)
    {
        if (!ok) fails++;
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {what}");
    }

    static void Near(float got, float want, string what) => Say(Math.Abs(got - want) < 1e-5f, $"{what}: {got} (want {want})");

    static int Main()
    {
        // Storage: the container the player does not use.
        Say(Plan.Storage(true, false, true, false, out _) == Plan.Container.Wheel, "holster player: the backpack uses the wheel slots");
        Say(Plan.Storage(false, true, false, true, out _) == Plan.Container.Holster, "wheel player: the backpack uses the holster slots");
        Say(Plan.Storage(true, false, false, true, out _) == Plan.Container.Wheel, "ActiveItemContainer wins over the IsActive flags");
        Say(Plan.Storage(false, false, true, false, out _) == Plan.Container.Wheel, "no active container known, holster active: wheel");
        Say(Plan.Storage(false, false, false, true, out _) == Plan.Container.Holster, "no active container known, wheel active: holster");
        Say(Plan.Storage(false, false, false, false, out var why) == Plan.Container.Wheel && why.Contains("hub"), "nothing active (hub): the wheel, and the reason says so");
        Say(Plan.Storage(false, false, true, true, out _) == Plan.Container.Wheel, "both flags on: the wheel");
        Say(Plan.Storage(true, true, false, false, out _) == Plan.Container.Wheel, "contradictory active container: falls through to the wheel");

        // Capacity.
        Say(Plan.Capacity(8, 6) == 6, "capacity is capped by the slots there are");
        Say(Plan.Capacity(4, 6) == 4, "capacity is the setting when there are more slots");
        Say(Plan.Capacity(8, 0) == 0, "no slots, no capacity");
        Say(Plan.Capacity(-1, 5) == 0, "never negative");

        // Name tag row.
        var t = Plan.TagFor(0, 4);
        Say(!t.Visible && t.Icons == 0 && t.More == 0, "nothing stored: no row");
        t = Plan.TagFor(3, 4);
        Say(t.Visible && t.Icons == 3 && t.More == 0, "3 stored, 4 icons allowed: 3 icons, no label");
        t = Plan.TagFor(4, 4);
        Say(t.Icons == 4 && t.More == 0, "exactly the limit: no label");
        t = Plan.TagFor(7, 4);
        Say(t.Icons == 4 && t.More == 3, "7 stored, 4 icons: 4 icons and +3");
        t = Plan.TagFor(5, 0);
        Say(!t.Visible && t.More == 5, "zero icons allowed: nothing drawn");
        Say(Plan.MoreText(3) == "+3" && Plan.MoreText(0) == "", "label text");

        // Layout: centred on the tag, the label taking one more place at the right.
        Near(Plan.IconX(0, 1, false, 0.04f, 0.01f), 0f, "one icon sits in the middle");
        Near(Plan.IconX(0, 2, false, 0.04f, 0.01f), -0.025f, "two icons: the first left of centre");
        Near(Plan.IconX(1, 2, false, 0.04f, 0.01f), 0.025f, "two icons: the second right of centre");
        Near(Plan.IconX(0, 1, true, 0.04f, 0.01f), -0.025f, "one icon and a label: the icon moves left");
        Near(Plan.IconX(1, 1, true, 0.04f, 0.01f), 0.025f, "one icon and a label: the label takes the right place");
        var a = Plan.IconX(0, 4, true, 0.045f, 0.008f);
        var b = Plan.IconX(4, 4, true, 0.045f, 0.008f);
        Near(a + b, 0f, "four icons and a label are symmetric about the centre");
        Near(Plan.IconX(1, 4, false, 0.045f, 0.008f) - Plan.IconX(0, 4, false, 0.045f, 0.008f), 0.053f, "icons are one size plus one gap apart");

        Console.WriteLine(fails == 0 ? "all passed" : $"{fails} FAILED");
        return fails == 0 ? 0 : 1;
    }
}
