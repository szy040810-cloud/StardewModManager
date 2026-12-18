using System;
using System.IO;
using System.Linq;

class Tests
{
    static void Assert(bool ok, string label)
    {
        if (!ok) throw new Exception(label);
        Console.WriteLine("PASS " + label);
    }

    static string MakeGame(string library, string dir)
    {
        var apps = Path.Combine(library, "steamapps");
        var root = Path.Combine(apps, "common", dir);
        Directory.CreateDirectory(Path.Combine(root, "Content"));
        File.WriteAllText(Path.Combine(root, "Stardew Valley.exe"), "");
        File.WriteAllText(Path.Combine(root, "Stardew Valley.dll"), "");
        File.WriteAllText(Path.Combine(apps, "appmanifest_413150.acf"),
            "\"AppState\" { \"appid\" \"413150\" \"installdir\" \"" + dir + "\" }");
        return root;
    }

    static int Main()
    {
        var temp = Path.Combine(Path.GetTempPath(), "SMM-" + Guid.NewGuid());
        Directory.CreateDirectory(temp);
        try
        {
            var first = Path.Combine(temp, "Steam");
            var second = Path.Combine(temp, "我的 游戏库");
            var apps = Directory.CreateDirectory(Path.Combine(first, "steamapps")).FullName;
            var cache = Path.Combine(temp, "user", "game.txt");
            var service = new GameLocatorService(cache);
            var roots = new[] { first };
            var empty = new string[0];
            var b = MakeGame(second, "星露谷 Valley");
            var vdf = Path.Combine(apps, "libraryfolders.vdf");
            File.WriteAllText(vdf, "\"libraryfolders\" { // comment\n \"0\" { \"path\" \"" +
                first.Replace(@"\", @"\\") + "\" } \"1\" { \"path\" \"" +
                second.Replace(@"\", @"\\") + "\" \"apps\" { \"413150\" \"123\" } } }");
            Directory.CreateDirectory(Path.GetDirectoryName(cache));
            File.WriteAllText(cache, Path.Combine(temp, "gone"));
            var found = service.Find(roots, empty, false).Single();
            Assert(found.Root == b && found.GameVersion == "未知", "stale cache + Unicode second library");
            var manifest = Path.Combine(apps, "appmanifest_413150.acf");
            File.WriteAllText(manifest, "\"AppState\" { \"installdir\" \"Broken\"");
            Assert(service.Find(roots, empty, true).Single().Root == b &&
                service.Diagnostics.Any(s => s.Contains(manifest)), "broken manifest diagnostic and recovery");
            var a = MakeGame(first, "A");
            Assert(service.Find(roots, new[] { a + @"\", b.ToUpperInvariant() }, true).Count == 2,
                "two installs, normalized duplicates");
            Assert(found.ApiState == "未检测到", "missing SMAPI");
            File.WriteAllText(Path.Combine(b, "StardewModdingAPI.exe"), "");
            Assert(service.Inspect(b).ApiMissing.Length == 2 && service.Inspect(b).ApiState == "安装不完整",
                "partial SMAPI");
            Directory.CreateDirectory(Path.Combine(b, "smapi-internal"));
            File.Copy(typeof(Tests).Assembly.Location, Path.Combine(b, "StardewModdingAPI.dll"));
            Assert(service.Inspect(b).ApiState == "完整" && service.Inspect(b).ApiVersion != "未知",
                "complete SMAPI and version resource");
            Assert(service.Find(empty, empty, true).Count == 0, "no Steam");
            service.Confirm(b);
            service = new GameLocatorService(cache);
            Assert(service.Find(empty, empty, false).Single().Root == b, "manual confirmation and restart");
            Assert(service.Find(roots, empty, true).Count == 2, "refresh bypasses valid cache");
            File.Delete(Path.Combine(b, "Stardew Valley.dll"));
            Assert(service.Find(roots, empty, false).Single().Root == a, "invalidated cache rescans");
            try { service.Confirm(b); return 1; }
            catch (ArgumentException) { Assert(File.ReadAllText(cache) == b, "reject incomplete game"); }
            File.WriteAllText(manifest, "\"AppState\" { \"installdir\" \"../A\" }");
            Assert(service.Find(roots, empty, true).Count == 0, "reject escaping installdir");
            File.WriteAllText(vdf, "\"LibraryFolders\" { \"1\" \"" +
                second.Replace(@"\", @"\\") + "\" }");
            File.WriteAllText(Path.Combine(b, "Stardew Valley.dll"), "");
            Assert(service.Find(roots, empty, true).Single().Root == b, "legacy library list");
            File.Copy(typeof(Tests).Assembly.Location, Path.Combine(a, "Stardew Valley.dll"), true);
            Assert(service.Find(empty, new[] { a }, true).Single().GameVersion != "未知",
                "common location and game version");
            Assert(File.ReadAllText(cache) == b, "scan leaves confirmed path unchanged");
            Assert(Program.DisplayVersion("1.6.15, , 24356, ") == "1.6.15", "game display");
            Assert(Program.DisplayVersion("4.5.2+abc") == "4.5.2", "SMAPI display");
            Assert(Program.DisplayVersion("4.6.0-beta.1+abc") == "4.6.0-beta.1" &&
                Program.DisplayVersion("未知") == "未知", "prerelease and unknown");
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        finally { Directory.Delete(temp, true); }
    }
}
