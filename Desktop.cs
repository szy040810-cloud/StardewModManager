using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using Forms = System.Windows.Forms;

class Desktop
{
    [STAThread]
    static void Main()
    {
        var app = new Application();
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StardewModManager");
        var ui = new Manager(data, null);
        app.Run(ui.Window);
    }
}

class ModRow
{
    internal LocalMod Mod;
    public string Title { get { return Mod.Name; } }
    public string Version { get { return Mod.Version; } }
    public string Author { get { return Mod.Author; } }
    public Visibility Choice { get; set; }
    public bool Chosen { get; set; }
}

class GameRow
{
    internal Installation Game;
    public string Path { get { return Game.Root; } }
}

class Manager
{
    internal readonly Window Window;
    internal bool Busy;
    internal int LastPid;
    readonly GameLocatorService locator;
    readonly string storage, simulation;
    readonly ComboBox games;
    readonly ListBox packs, mods;
    readonly TextBox editor;
    PackStore store;
    Installation game;
    string pack, report = "";
    bool updating;
    Func<Task> accept;
    internal T Get<T>(string name) where T : FrameworkElement { return (T)Window.FindName(name); }
    Button Btn(string name) { return Get<Button>(name); }
    void Text(string name, string value) { Get<TextBlock>(name).Text = value; }
    void Visible(string name, bool on) { Get<FrameworkElement>(name).Visibility = on ? Visibility.Visible : Visibility.Collapsed; }

    internal Manager(string data, string mockGame)
    {
        storage = Path.Combine(data, "Modpacks");
        simulation = mockGame;
        locator = new GameLocatorService(Path.Combine(data, "game.txt"));
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Desktop.xaml"))
            Window = (Window)XamlReader.Load(stream);
        Window.MaxHeight = SystemParameters.WorkArea.Height;
        Window.MaxWidth = SystemParameters.WorkArea.Width;
        games = Get<ComboBox>("Games");
        packs = Get<ListBox>("Packs");
        mods = Get<ListBox>("Mods");
        editor = Get<TextBox>("Editor");
        games.SelectionChanged += delegate {
            if (!updating && games.SelectedItem != null) Run(() => SelectGame(((GameRow)games.SelectedItem).Game));
        };
        packs.SelectionChanged += delegate {
            if (!updating && packs.SelectedItem != null) Run(() => ShowMods((string)packs.SelectedItem));
        };
        mods.SelectionChanged += delegate { Describe(); };
        Btn("Detect").Click += delegate { Run(() => Detect(true)); };
        Btn("Browse").Click += delegate {
            using (var dialog = new Forms.FolderBrowserDialog { Description = "选择星露谷物语安装目录", ShowNewFolderButton = false })
                if (dialog.ShowDialog() == Forms.DialogResult.OK) Run(() => Manual(dialog.SelectedPath));
        };
        Btn("Remember").Click += delegate { Run(async () => {
            await Task.Run(() => locator.Confirm(game.Root));
            Text("Status", "已保存此游戏路径。");
        }); };
        Btn("Library").Click += delegate { Run(() => ShowMods(null)); };
        Btn("Refresh").Click += delegate { Run(() => ShowMods(pack)); };
        Btn("Report").Click += delegate {
            Dialog("检测详情", report + "\n\n游戏定位\n" + String.Join("\n", locator.Diagnostics), null, null);
        };
        Btn("Create").Click += delegate { Run(Create); };
        Btn("Switch").Click += delegate { Run(async () => {
            await Task.Run(() => store.Switch(pack));
            Text("DefaultPack", "默认  ·  " + pack);
            Text("Status", "默认整合包已保存。");
        }); };
        Btn("Edit").Click += delegate { Run(Edit); };
        Btn("Launch").Click += delegate {
            string name = pack;
            Dialog("启动「" + name + "」？", "仅运行来源可信的模组。此次启动不会更改默认包。\n\n" +
                store.ModsPath(name) + "\n\n" + String.Join("\n", mods.Items.Cast<ModRow>().Select(m => m.Title + "   " + m.Version)),
                "确认启动", async () => {
                    CloseDialog();
                    LastPid = 0;
                    using (var process = GameLauncher.Start(store, name))
                    {
                        LastPid = process.Id;
                        Text("Status", "正在运行「" + name + "」。请退出游戏后再切换或编辑。");
                        await Task.Run(() => process.WaitForExit());
                        Text("Status", "游戏已退出  ·  退出码 " + process.ExitCode);
                    }
                });
        };
        Btn("Cancel").Click += delegate { CloseDialog(); };
        Btn("Accept").Click += delegate { if (accept != null) Run(accept); };
        Btn("Manage").Click += delegate { Run(() => Manage(false)); };
        Btn("Trash").Click += delegate { Run(() => Manage(true)); };
        Btn("Back").Click += delegate { CloseManager(); };
        Get<ComboBox>("Deleted").SelectionChanged += delegate {
            var item = Get<ComboBox>("Deleted").SelectedItem as ComboBoxItem;
            if (item != null) Get<TextBox>("Target").Text = ((string)item.Tag).Substring(40);
        };
        foreach (var op in new[] { "Apply", "Rename", "Duplicate", "Archive", "Restore" })
            Btn(op).Click += delegate { Run(() => Change(op)); };
        Window.Closing += (s,e) => {
            if (Busy) { e.Cancel = true; Text("Status", "请等待操作完成或先退出游戏。"); }
        };
        Window.Loaded += delegate { Run(() => Detect(false)); };
    }

    async void Run(Func<Task> action)
    {
        if (Busy) return;
        Busy = true;
        Window.IsEnabled = false;
        Text("Status", "正在处理…");
        try { await action(); }
        catch (Exception ex)
        {
            Text("Status", ex.Message);
            if (Get<Grid>("ManageLayer").IsVisible) Text("ManageError", ex.Message);
            else if (Get<Grid>("Shade").IsVisible) Text("Warning", ex.Message);
            else Dialog("操作未完成", ex.Message, null, null);
        }
        finally { Busy = false; Window.IsEnabled = true; }
    }

    void Dialog(string title, string value, string button, Func<Task> save)
    {
        accept = save;
        Text("DialogTitle", title);
        Text("Warning", "");
        editor.IsReadOnly = button != "保存配置";
        editor.Text = value;
        editor.ScrollToHome();
        Btn("Accept").Content = button;
        Visible("Accept", save != null);
        Get<Grid>("Shell").IsEnabled = false;
        Visible("Shade", true);
    }

    void CloseDialog()
    {
        Visible("Shade", false);
        Get<Grid>("Shell").IsEnabled = true;
        accept = null;
        Text("Status", "就绪");
    }

    async Task Detect(bool refresh)
    {
        var found = await Task.Run(() => simulation == null ? Program.FindGames(locator, refresh) :
            locator.Find(new string[0], new[] { simulation }, refresh));
        await SetGames(found);
    }

    internal async Task Manual(string path)
    {
        var selected = await Task.Run(() => locator.Inspect(path));
        if (selected.GameMissing.Length != 0) throw new InvalidDataException("游戏缺少 " + String.Join(", ", selected.GameMissing));
        await SetGames(new List<Installation> { selected });
    }

    async Task SetGames(List<Installation> found)
    {
        updating = true;
        games.ItemsSource = found.Select(g => new GameRow { Game = g }).ToList();
        games.SelectedIndex = found.Count == 0 ? -1 : 0;
        updating = false;
        await SelectGame(found.FirstOrDefault());
    }

    async Task SelectGame(Installation selected)
    {
        game = selected;
        store = null;
        report = "";
        updating = true;
        packs.ItemsSource = null;
        updating = false;
        mods.ItemsSource = null;
        Text("DefaultPack", "");
        Text("Heading", "本地模组库");
        Text("Summary", "");
        Text("Details", "");
        Visible("Actions", false); Visible("Manage", false);
        Visible("Creation", false);
        Visible("NoPacks", false);
        Btn("Trash").IsEnabled = Btn("Remember").IsEnabled = Btn("Refresh").IsEnabled = Btn("Library").IsEnabled = game != null;
        if (game == null)
        {
            Text("Versions", "未找到游戏");
            Text("Empty", "请点击「浏览」选择游戏安装目录");
            Text("Status", "可在检测详情中查看定位记录。");
            return;
        }
        Text("Versions", "游戏  " + Program.DisplayVersion(game.GameVersion) + "      •      SMAPI  " +
            (game.ApiMissing.Length == 0 ? Program.DisplayVersion(game.ApiVersion) : game.ApiState + "  ·  smapi.io"));
        store = new PackStore(Path.Combine(game.Root, "Mods"), storage);
        Get<TextBox>("PackName").Clear();
        await ShowMods(null);
    }

    async Task ShowMods(string name)
    {
        pack = name;
        bool library = pack == null;
        Visible("Actions", false); Visible("Manage", false);
        Visible("Creation", false);
        mods.ItemsSource = null;
        Text("Heading", name ?? "本地模组库");
        Text("Summary", "");
        Text("Empty", "未读取到模组");
        Text("Details", "");
        report = "";
        var names = await Task.Run(() => store.Names());
        updating = true;
        packs.ItemsSource = names;
        packs.SelectedItem = name;
        updating = false;
        Visible("NoPacks", names.Length == 0);
        Text("DefaultPack", "默认  ·  " + (store.Current() ?? "未设置"));
        var scan = await Task.Run(() => library ? store.Library() : store.Inspect(name));
        var issues = scan.Errors.Concat(scan.Duplicates).Concat(scan.Missing).Concat(scan.Skipped).ToArray();
        report = (game.ApiMissing.Length == 0 ? "SMAPI 组件完整" : "SMAPI 缺少 " + String.Join(", ", game.ApiMissing)) +
            "\n" + (library ? Path.Combine(game.Root, "Mods") : store.ModsPath(name)) + "\n\n" +
            (issues.Length == 0 ? "未发现清单问题。" : String.Join("\n", issues));
        Text("Summary", String.Format("{0} 个模组     ·     重复 ID  {1}     ·     缺少前置  {2}     ·     读取异常  {3}     ·     跳过  {4}",
            scan.Mods.Count, scan.Duplicates.Count, scan.Missing.Count, scan.Errors.Count, scan.Skipped.Count));
        mods.ItemsSource = scan.Mods.Select(m => new ModRow { Mod = m,
            Choice = library ? Visibility.Visible : Visibility.Collapsed }).ToList();
        Text("Empty", scan.Mods.Count == 0 ? "暂无模组，请检查游戏的 Mods 目录" : "");
        if (scan.Mods.Count > 0) mods.SelectedIndex = 0;
        Visible("Creation", library);
        Visible("Actions", !library); Visible("Manage", !library);
        Btn("Create").IsEnabled = scan.Mods.Count > 0;
        Btn("Launch").IsEnabled = game.ApiMissing.Length == 0;
        Text("Status", library ? "勾选模组后创建独立副本，必需前置会自动加入。" :
            game.ApiMissing.Length > 0 ? "SMAPI 不完整，请查看检测详情。" : "启动此包不会更改默认选择。");
    }

    void Describe()
    {
        var row = mods.SelectedItem as ModRow;
        if (row == null) return;
        var m = row.Mod;
        Text("Details", m.Id + "   ·   " + m.Folder + "\n" + m.Description +
            String.Concat(m.Dependencies.Select(d => "\n" + (d.Host ? "宿主" : d.Required ? "必需" : "可选") +
                "  " + d.Id + (d.Minimum == "" ? "" : " ≥ " + d.Minimum))));
    }

    async Task Create()
    {
        string name = Get<TextBox>("PackName").Text.Trim();
        var ids = mods.Items.Cast<ModRow>().Where(m => m.Chosen).Select(m => m.Mod.Id).ToArray();
        Text("Status", "正在复制模组和必需依赖…");
        await Task.Run(() => store.Create(name, ids));
        Get<TextBox>("PackName").Clear();
        await ShowMods(name);
        Text("Status", "已创建「" + name + "」，请核对模组列表。");
    }

    void CloseManager()
    {
        Visible("ManageLayer", false);
        Get<Grid>("Shell").IsEnabled = true;
        Text("Status", "就绪");
    }

    async Task Manage(bool trash)
    {
        var choices = Get<ListBox>("Choices");
        choices.Items.Clear();
        var target = Get<TextBox>("Target");
        target.Text = trash ? "" : pack;
        var deleted = Get<ComboBox>("Deleted");
        deleted.Items.Clear();
        Text("ManageError", "");
        Text("ManageTitle", trash ? "回收站与编辑前备份" : "管理「" + pack + "」");
        Text("ManageHelp", trash ? "选择一个版本恢复。若有同名包，请修改目标名称。" :
            "勾选要保留或加入的模组。保存选择会备份旧包。复制和重命名请填写新名称。");
        foreach (string button in new[] { "Archive", "Rename", "Duplicate", "Apply", "Choices" }) Visible(button, !trash);
        Visible("Deleted", trash);
        Visible("Restore", trash);
        if (trash)
        {
            foreach (string token in store.Trash())
                deleted.Items.Add(new ComboBoxItem { Content = token.Substring(40) + "   ·   " + token.Substring(7, 8), Tag = token });
            if (deleted.Items.Count == 0) throw new InvalidOperationException("回收站为空。");
            deleted.SelectedIndex = 0;
        }
        else
        {
            var entries = await Task.Run(() => store.Choices(pack));
            foreach (var mod in entries)
            {
                bool included = mod.Folder.StartsWith(store.ModsPath(pack) + "\\", StringComparison.OrdinalIgnoreCase);
                choices.Items.Add(new CheckBox { Tag = mod.Id, IsChecked = included,
                    Content = mod.Name + "    " + mod.Version + "    ·    " + mod.Id + (included ? "    已在包内" : "") });
            }
        }
        Visible("ManageLayer", true);
        Get<Grid>("Shell").IsEnabled = false;
        Text("Status", "就绪");
    }

    async Task Change(string operation)
    {
        string name = pack;
        string target = Get<TextBox>("Target").Text.Trim();
        string[] selected = Get<ListBox>("Choices").Items.Cast<CheckBox>().Where(c => c.IsChecked == true)
            .Select(c => (string)c.Tag).ToArray();
        string token = Get<ComboBox>("Deleted").SelectedItem == null ? null :
            (string)((ComboBoxItem)Get<ComboBox>("Deleted").SelectedItem).Tag;
        if (operation == "Apply" && target != name) throw new InvalidOperationException("修改名称请使用重命名或复制。");
        await Task.Run(() => {
            if (operation == "Rename") store.Rename(name, target);
            else if (operation == "Duplicate") store.Revise(name, target, selected);
            else if (operation == "Archive") store.Archive(name);
            else if (operation == "Restore") store.Restore(token, target);
            else store.Revise(name, null, selected);
        });
        CloseManager();
        await ShowMods(operation == "Archive" ? null : target);
        Text("Status", operation == "Archive" ? "已移入回收站，可随时恢复。" : "已保存「" + target + "」。");
    }
    async Task Edit()
    {
        var row = mods.SelectedItem as ModRow;
        if (row == null) throw new InvalidOperationException("请先选择模组");
        string id = row.Mod.Id;
        string path = await Task.Run(() => store.ConfigPath(pack, id));
        string before = File.Exists(path) ? File.ReadAllText(path) : null;
        Dialog(pack + "   /   " + row.Title + "   ·   config.json", before ?? "{\r\n\r\n}", "保存配置", async () => {
            string json = editor.Text;
            await Task.Run(() => {
                if ((File.Exists(path) ? File.ReadAllText(path) : null) != before)
                    throw new IOException("配置已在外部更改，请关闭后重新打开。");
                store.SaveConfig(pack, id, json);
            });
            CloseDialog();
            Text("Status", "已保存「" + pack + "」中的 " + row.Title + " 配置。");
        });
    }
}
