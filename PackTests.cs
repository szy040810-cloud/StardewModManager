using System;
using System.IO;
using System.Linq;

partial class Tests
{
    static void Reject<T>(Action action, string label) where T : Exception
    {
        try { action(); }
        catch (T) { Assert(true, label); return; }
        throw new Exception("unexpected success: " + label);
    }

    static void PackTests(string temp)
    {
        string library = Path.Combine(temp, "模拟游戏", "Mods");
        string storage = Path.Combine(temp, "packs");
        Action<string,string,string> add = (folder, id, extra) => {
            var path = Directory.CreateDirectory(Path.Combine(library, folder)).FullName;
            File.WriteAllText(Path.Combine(path, "manifest.json"),
                ("{'Name':'" + id + "','Version':'1.0','UniqueID':'" + id + "'" + extra + "}").Replace('\'','"'));
        };
        add("Core", "Base", "");
        add("Framework", "Host", ",'Dependencies':[{'UniqueID':'base'}]");
        add(@"合集\休闲内容", "Fun", ",'ContentPackFor':{'UniqueID':'Host'}");
        add("Multi", "Coop", ",'Dependencies':[{'UniqueID':'Base'},{'UniqueID':'Fun','IsRequired':false}]");
        add("Broken", "Broken", ",'Dependencies':[{'UniqueID':'Absent'}]");
        add("Other1", "Dupe", "");
        add("Other2", "dupe", "");
        var original = Path.Combine(library, "Core", "config.json");
        File.WriteAllText(original, "{\"speed\":0}");
        var assets = Directory.CreateDirectory(Path.Combine(library, "Core", "assets")).FullName;
        File.WriteAllBytes(Path.Combine(assets, "test.bin"), new byte[] { 0, 1, 255 });
        var snapshot = Directory.GetFiles(library, "*", SearchOption.AllDirectories)
            .ToDictionary(f => f, f => File.ReadAllBytes(f));
        var store = new PackStore(library, storage);
        store.Create("休闲", new[] { "Fun", "FUN" });
        store.Create("联机", new[] { "Coop" });
        Assert(store.Names().Length == 2 && store.Current() == null, "create without activating");
        Assert(store.Inspect("休闲").Mods.Count == 3 && store.Inspect("联机").Mods.Count == 2,
            "host, transitive dependency, dedupe and optional exclusion");
        string a = store.ConfigPath("休闲", "Base"), b = store.ConfigPath("联机", "Base");
        Assert(a != b && File.ReadAllText(a) == File.ReadAllText(original) &&
            File.ReadAllText(b) == File.ReadAllText(original), "initial configuration copies");
        Assert(File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(a), "assets", "test.bin"))
            .SequenceEqual(new byte[] { 0, 1, 255 }), "binary assets copied");
        store.Switch("休闲");
        store.SaveConfig("休闲", "Base", "{\"speed\":1}");
        Assert(store.Current() == "休闲" && File.ReadAllText(b) == File.ReadAllText(original), "A isolated from B");
        store.Switch("联机");
        store.SaveConfig("联机", "Base", "{\"speed\":2}");
        Assert(store.Current() == "联机" && File.ReadAllText(a) == "{\"speed\":1}", "B isolated from A");
        store.Switch("休闲");
        store = new PackStore(library, storage);
        Assert(store.Current() == "休闲" && File.ReadAllText(a) == "{\"speed\":1}" &&
            File.ReadAllText(b) == "{\"speed\":2}", "A-B-A restart persistence");
        store.SaveConfig("休闲", "Fun", "{}");
        Assert(File.Exists(store.ConfigPath("休闲", "Fun")), "new config inside pack");
        Reject<ArgumentException>(() => store.SaveConfig("休闲", "Base", "{"), "invalid JSON");
        Reject<IOException>(() => store.Create("休闲", new[] { "Coop" }), "no overwrite");
        Reject<ArgumentException>(() => store.Create(@"..\escape", new[] { "Fun" }), "path traversal");
        Reject<InvalidDataException>(() => store.Create("缺失", new[] { "Broken" }), "missing dependency");
        Reject<InvalidDataException>(() => store.Create("重复", new[] { "Dupe" }), "ambiguous dependency");
        var emptyStorage=Path.Combine(temp,"empty-store");
        var empty=new PackStore(library,emptyStorage);
        empty.Create("预留",new string[0]);
        Assert(Directory.Exists(empty.ModsPath("预留")) && empty.Inspect("预留").Mods.Count==0 &&
            File.ReadAllText(Path.Combine(Path.GetDirectoryName(empty.ModsPath("预留")),"selection.json"))=="[]","empty pack persists explicit roster");
        empty=new PackStore(library,emptyStorage);
        empty.Rename("预留","空包");
        empty.Revise("空包","副本",new string[0]);
        empty.Switch("空包");
        Assert(empty.Current()=="空包" && empty.Inspect("副本").Mods.Count==0,"empty pack rename copy switch");
        empty.SetMembership("Coop",new System.Collections.Generic.Dictionary<string,bool>{{"空包",true}});
        Assert(empty.Inspect("空包").Mods.Count==2,"empty pack membership adds required mods");
        Reject<InvalidDataException>(()=>empty.Revise("空包",null,new string[0]),"empty selection cannot clear existing pack");
        empty.Create("校验",new[]{"Base"});
        Directory.Move(empty.Inspect("校验").Mods.Single().Folder,Path.Combine(temp,"missing-only-mod"));
        Reject<InvalidDataException>(()=>empty.Inspect("校验"),"empty folder with nonempty roster is damaged");
        Assert(store.Names().Length == 2 && File.ReadAllText(a) == "{\"speed\":1}", "failed writes preserved packs");
        Assert(new PackStore(Path.Combine(temp, "Other", "Mods"), storage).Names().Length == 0, "game scopes");

        var input = Console.In;
        var output = Console.Out;
        var transcript = new StringWriter();
        try
        {
            int choice = store.Library().Mods.FindIndex(m => m.Id == "Coop") + 1;
            Console.SetIn(new StringReader("N\nTest\n" + choice + "\n\n"));
            Console.SetOut(transcript);
            PackMenu.Run(store);
        }
        finally { Console.SetIn(input); Console.SetOut(output); }
        Assert(store.Names().Contains("Test") && store.Current() == "休闲", "menu creates from numbered selection");
        int packIndex = Array.IndexOf(store.Names(), "Test") + 1;
        int modIndex = store.Inspect("Test").Mods.FindIndex(m => m.Id == "Base") + 1;
        try
        {
            Console.SetIn(new StringReader(packIndex + "\nC\n" + modIndex + "\n{\"speed\":3}\nY\n" +
                packIndex + "\nS\n\n"));
            Console.SetOut(transcript);
            PackMenu.Run(store);
        }
        finally { Console.SetIn(input); Console.SetOut(output); }
        Assert(store.Current() == "Test" && File.ReadAllText(store.ConfigPath("Test", "Base")) ==
            "{\"speed\":3}", "menu config save and switch");
        store.Switch("休闲");
        var game = store.GameRoot;
        Directory.CreateDirectory(Path.Combine(game, "Content"));
        Directory.CreateDirectory(Path.Combine(game, "smapi-internal"));
        foreach (var f in new[] { "Stardew Valley.dll", "Stardew Valley.exe", "StardewModdingAPI.dll" })
            File.WriteAllText(Path.Combine(game, f), "");
        Reject<InvalidOperationException>(() => GameLauncher.Start(store, "休闲"), "missing SMAPI blocked");
        File.Copy(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "FakeSmapi.exe"),
            Path.Combine(game, "StardewModdingAPI.exe"));
        store.Create("测试 包 & A", new[] { "Fun" });
        foreach (string name in new[] { "休闲", "联机", "休闲", "测试 包 & A" })
        {
            using (var process = GameLauncher.Start(store, name))
            {
                if (!process.WaitForExit(10000) || process.ExitCode != 0)
                    throw new Exception("Fake SMAPI failed");
            }
            var args = File.ReadAllLines(Path.Combine(game, "received.txt"));
            Assert(args.SequenceEqual(new[] { game, "--mods-path", store.ModsPath(name) }),
                "SMAPI arguments and working directory: " + name);
        }
        try
        {
            Console.SetIn(new StringReader((Array.IndexOf(store.Names(), "联机") + 1) + "\nL\nY\n\n"));
            Console.SetOut(transcript);
            PackMenu.Run(store);
        }
        finally { Console.SetIn(input); Console.SetOut(output); }
        Assert(File.ReadAllLines(Path.Combine(game, "received.txt"))[2] == store.ModsPath("联机") &&
            transcript.ToString().Contains("退出码 0"), "menu launches viewed pack and waits for exit");
        Assert(store.Current() == "休闲", "one-off launch preserves chosen default");
        var removed = store.Inspect("Test").Mods.Single(m => m.Id == "Coop").Folder;
        Directory.Move(removed, Path.Combine(temp, "removed"));
        Reject<InvalidDataException>(() => store.Switch("Test"), "removed top level mod detected");
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(b), "manifest.json"), "{");
        Reject<InvalidDataException>(() => store.Switch("联机"), "broken target blocked");
        Reject<InvalidDataException>(() => GameLauncher.Start(store, "联机"), "broken launch blocked");
        Assert(store.Current() == "休闲", "failed switch preserves current");
        Assert(snapshot.Count == Directory.GetFiles(library, "*", SearchOption.AllDirectories).Length &&
            snapshot.All(kv => File.ReadAllBytes(kv.Key).SequenceEqual(kv.Value)), "original library unchanged");
    }
}
