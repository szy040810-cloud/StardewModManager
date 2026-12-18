using System;
using System.IO;
using System.Linq;

class PackMenu
{
    static string Read(string prompt)
    {
        Console.Write(prompt + " > ");
        return (Console.ReadLine() ?? "").Trim();
    }

    static int Index(string input, int count)
    {
        int n;
        if (!Int32.TryParse(input, out n) || n < 1 || n > count)
            throw new ArgumentException("编号不在列表中");
        return n - 1;
    }

    static void Create(PackStore store)
    {
        string name = Read("新整合包名称，留空返回");
        if (name == "") return;
        var library = store.Library();
        foreach (var error in library.Errors) Console.WriteLine(error);
        if (library.Mods.Count == 0) { Console.WriteLine("没有可选模组"); return; }
        for (int i = 0; i < library.Mods.Count; i++)
        {
            var m = library.Mods[i];
            Console.WriteLine("[{0}] {1}  {2}  {3}", i + 1, m.Name, m.Version, m.Id);
        }
        var selection = Read("输入模组编号，以空格或逗号分隔，自动加入必需前置，留空取消");
        if (selection == "") return;
        var ids = selection.Split(new[] { ' ', ',', '，' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => library.Mods[Index(s, library.Mods.Count)].Id).ToArray();
        store.Create(name, ids);
        Console.WriteLine("已创建，选择包编号后可切换。");
        store.Inspect(name).Print();
    }

    static void Details(PackStore store, string name)
    {
        var pack = store.Inspect(name);
        Console.WriteLine("整合包 {0}  {1}", name, store.ModsPath(name));
        for (int i = 0; i < pack.Mods.Count; i++)
        {
            var mod = pack.Mods[i];
            Console.WriteLine("[{0}] {1}  {2}  {3}", i + 1, mod.Name, mod.Version, mod.Id);
        }
        var command = Read("L 启动此包，S 切换至此包，C 编辑该包的模组配置，回车返回").ToUpperInvariant();
        if (command == "L")
        {
            Console.WriteLine("将运行此包中的模组代码。仅启动来源可信的整合包。");
            if (Read("输入 Y 启动「" + name + "」").ToUpperInvariant() != "Y") return;
            using (var game = GameLauncher.Start(store, name))
            {
                Console.WriteLine("已启动 SMAPI，等待退出后返回整合包列表。");
                game.WaitForExit();
                Console.WriteLine("SMAPI 已退出，退出码 {0}。", game.ExitCode);
            }
        }
        if (command == "S")
        {
            store.Switch(name);
            Console.WriteLine("当前整合包已保存，未启动游戏。");
        }
        if (command == "C")
        {
            int i = Index(Read("模组编号"), pack.Mods.Count);
            var file = store.ConfigPath(name, pack.Mods[i].Id);
            Console.WriteLine("配置路径：" + file);
            if (File.Exists(file)) Console.WriteLine(File.ReadAllText(file));
            var json = Read("输入完整的单行 JSON 对象，留空取消");
            if (json == "") return;
            if (Read("输入 Y 确认保存该包的 config.json").ToUpperInvariant() != "Y") return;
            store.SaveConfig(name, pack.Mods[i].Id, json);
            Console.WriteLine("已保存。");
        }
    }

    public static void Run(PackStore store)
    {
        while (true)
        {
            var names = store.Names();
            Console.WriteLine("当前整合包：" + (store.Current() ?? "未选择"));
            for (int i = 0; i < names.Length; ++i) Console.WriteLine("[{0}] {1}", i + 1, names[i]);
            var command = Read("N 创建，输入包编号查看，回车返回");
            if (command == "") return;
            try
            {
                if (command.ToUpperInvariant() == "N") Create(store);
                else Details(store, names[Index(command, names.Length)]);
            }
            catch (Exception e) { Console.WriteLine("操作失败：" + e.Message); }
        }
    }
}
