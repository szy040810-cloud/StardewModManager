using System;
using System.IO;
using System.Linq;
using System.Windows.Forms;

class Program
{
    public static string DisplayVersion(string value)
    {
        var match = System.Text.RegularExpressions.Regex.Match(value,
            @"^\d+\.\d+\.\d+(?:\.\d+)?(?:-[\w.-]+)?(?=,|\+|$)");
        return match.Success ? match.Value : value;
    }

    static void Show(Installation game)
    {
        Console.WriteLine(game.Root);
        Console.WriteLine("  游戏 {0} · 版本 {1}", game.GameMissing.Length == 0 ?
            "完整" : "缺少 " + String.Join(", ", game.GameMissing), DisplayVersion(game.GameVersion));
        Console.WriteLine("  SMAPI {0} · 版本 {1}", game.ApiState, DisplayVersion(game.ApiVersion));
        if (game.ApiMissing.Length > 0)
            Console.WriteLine("  请检查安装，缺少 {0}  https://smapi.io/", String.Join(", ", game.ApiMissing));
    }

    public static System.Collections.Generic.List<Installation> FindGames(GameLocatorService service, bool refresh)
    {
        var defaults = new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) }
            .Where(p => !String.IsNullOrEmpty(p)).Distinct().ToArray();
        var steam = service.SteamRoots().Concat(defaults.Select(p => Path.Combine(p, "Steam"))
            .Where(Directory.Exists));
        var common = defaults.Select(p => Path.Combine(p, "GOG Galaxy", "Games", "Stardew Valley"))
            .Concat(new[] { @"C:\GOG Games\Stardew Valley", @"C:\XboxGames\Stardew Valley\Content" });
        return service.Find(steam, common, refresh);
    }

    [STAThread]
    static void Main()
    {
        var service = new GameLocatorService(Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData), "StardewModManager", "game.txt"));
        var games = FindGames(service, false);
        while (true)
        {
            foreach (var line in service.Diagnostics) Console.WriteLine(line);
            if (games.Count == 0) Console.WriteLine("未找到完整游戏，请浏览安装目录。");
            for (int i = 0; i < games.Count; ++i)
            {
                Console.Write("[{0}] ", i + 1);
                Show(games[i]);
            }
            Console.Write("输入编号选择，B 浏览目录，R 重新检测，Q 退出 > ");
            var input = (Console.ReadLine() ?? "Q").Trim().ToUpperInvariant();
            if (input == "Q") return;
            if (input == "R") { games = FindGames(service, true); continue; }
            try
            {
                Installation selected;
                int index;
                if (input == "B")
                {
                    using (var dialog = new FolderBrowserDialog { Description = "选择星露谷物语安装目录",
                        ShowNewFolderButton = false })
                    {
                        if (dialog.ShowDialog() != DialogResult.OK) continue;
                        selected = service.Inspect(dialog.SelectedPath);
                    }
                }
                else if (Int32.TryParse(input, out index) && index > 0 && index <= games.Count)
                    selected = games[index - 1];
                else continue;
                Show(selected);
                if (selected.GameMissing.Length != 0) continue;
                Console.Write("M 扫描本地模组，P 管理整合包，Y 保存游戏路径，其他键返回 > ");
                var action = Console.ReadLine();
                if (String.Equals(action, "P", StringComparison.OrdinalIgnoreCase))
                {
                    var storage = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "StardewModManager", "Modpacks");
                    PackMenu.Run(new PackStore(Path.Combine(selected.Root, "Mods"), storage));
                    continue;
                }
                if (String.Equals(action, "M", StringComparison.OrdinalIgnoreCase))
                {
                    ModScanner.Scan(Path.Combine(selected.Root, "Mods")).Print();
                    continue;
                }
                if (!String.Equals(action, "y", StringComparison.OrdinalIgnoreCase)) continue;
                service.Confirm(selected.Root);
                Console.WriteLine("已保存游戏路径。");
                return;
            }
            catch (Exception e) { Console.WriteLine("操作失败：" + e.Message); }
        }
    }
}
