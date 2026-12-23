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

[assembly: AssemblyVersion("0.2.2.0")]
[assembly: AssemblyFileVersion("0.2.2.0")]

class Desktop
{
    [STAThread]
    static void Main(string[] args)
    {
        AppContext.SetSwitch("Switch.System.IO.UseLegacyPathHandling", false);
        AppContext.SetSwitch("Switch.System.IO.BlockLongPaths", false);
        PackStore.LongPathsEnabled = true;
        var app = new Application();
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StardewModManager");
        var ui = new Manager(data, null, args.Length==1 && String.Equals(Path.GetExtension(args[0]),".zip",StringComparison.OrdinalIgnoreCase) ? args[0] : null);
        ui.WireAppLinks();
        app.Run(ui.Window);
    }
}

class ModRow
{
    internal LocalMod Mod;
    internal string[] Label = new[] { "", "" };
    public bool SameName;
    public string Title { get { return (Label[0] == "" ? (SameName ? Path.GetFileName(Mod.Folder) : Mod.Name) : Label[0]) + (Label[1] == "" ? "" : "   #" + String.Join("  #", Label.Skip(1))); } }
    public string Chinese { get; set; }
    public bool IsNew { get; set; }
    public string Result { get; set; }
    public string LocalVersion { get { return Mod.Version; } }
    public string Version { get { return Mod.Version + "  " + (Result ?? (Mod.Sources.Length == 0 ? "无更新来源" : "未检查")); } }
    public string Author { get { return Mod.Author; } }
    public Visibility Choice { get; set; }
    public bool Chosen { get; set; }
}

class GameRow
{
    internal Installation Game;
    public string Path { get { return Game.Root; } }
}

partial class Manager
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
    string pack;
    bool updating;
    Func<Task> accept;
    internal T Get<T>(string name) where T : FrameworkElement { return (T)Window.FindName(name); }
    Button Btn(string name) { return Get<Button>(name); }
    void Text(string name, string value) { Get<TextBlock>(name).Text = value; }
    void Visible(string name, bool on) { Get<FrameworkElement>(name).Visibility = on ? Visibility.Visible : Visibility.Collapsed; }

    readonly string labelFile;
    Dictionary<string,string[]> labels;
    List<ModRow> rows = new List<ModRow>();

    internal static Dictionary<string,string[]> ReadLabels(string path)
    {
        var result = new Dictionary<string,string[]>(StringComparer.OrdinalIgnoreCase);
        if (File.Exists(path))
        {
            var parser = new System.Web.Script.Serialization.JavaScriptSerializer();
            foreach (var pair in parser.Deserialize<Dictionary<string,string[]>>(File.ReadAllText(path)))
            {
                if (pair.Value == null || pair.Value.Length < 2 || pair.Value.Any(s => s == null))
                    throw new InvalidDataException("别名文件格式无效");
                result.Add(pair.Key, pair.Value);
            }
        }
        return result;
    }

    string[] LabelFor(string id)
    {
        string[] pair;
        return labels.TryGetValue(id, out pair) ? pair : new[] { "", "" };
    }

    void CloseLabels()
    {
        Visible("LabelLayer", false);
        Get<Grid>("Shell").IsEnabled = true;
    }

    readonly List<string> tags = new List<string>();

    void DrawTags()
    {
        var chips = Get<WrapPanel>("Chips");
        chips.Children.Clear();
        foreach (string tag in tags)
        {
            var chip = new Button { Content = tag + "  ×", ToolTip = "移除标签", Margin = new Thickness(0,0,6,4), Padding = new Thickness(9,4,9,4) };
            chip.Click += delegate { tags.Remove(tag); DrawTags(); };
            chips.Children.Add(chip);
        }
    }

    static string[] ParseTags(string text)
    {
        return text.Split(',', '，', '、').Select(s => s.Trim().TrimStart('#').Trim()).Where(s => s.Length > 0).ToArray();
    }

    bool AddTag()
    {
        var box = Get<ComboBox>("Category");
        var entries = ParseTags(box.Text);
        if (entries.Any(s => s.Length > 30)) { Text("LabelError", "每个标签最多 30 个字符"); return false; }
        foreach (var entry in entries)
            if (!tags.Contains(entry, StringComparer.OrdinalIgnoreCase)) tags.Add(entry);
        box.SelectedIndex = -1;
        box.Text = "";
        Text("LabelError", "");
        DrawTags();
        return true;
    }

    readonly Dictionary<string,bool> owners = new Dictionary<string,bool>();
    IEnumerable<CheckBox> OwnerBoxes { get { return Get<StackPanel>("OwnerItems").Children.OfType<CheckBox>(); } }

    readonly Dictionary<string,string> ownerInfo = new Dictionary<string,string>();

    DockPanel OwnerRow(string name)
    {
        var panel = new DockPanel { Height = 30, LastChildFill = true, ToolTip = name };
        var info = new TextBlock { Text = ownerInfo[name], FontSize = 12, Foreground = Brushes.SeaGreen,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10,0,4,0) };
        DockPanel.SetDock(info, Dock.Right);
        panel.Children.Add(info);
        panel.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeights.SemiBold });
        panel.Tag = name;
        return panel;
    }

    readonly Dictionary<string,string> blocked = new Dictionary<string,string>();
    void OwnerSummary()
    {
        var list = Get<StackPanel>("Membership").Children;
        list.Clear();
        var warnings = new List<string>();
        foreach (var box in OwnerBoxes)
        {
            string name = (string)box.Tag;
            bool pending = box.IsChecked.HasValue && owners[name] != box.IsChecked;
            string prefix = pending ? (box.IsChecked == true ? "待加入" : "待移出") : "";
            if (pending && blocked.ContainsKey(name))
            {
                prefix = "无法移出";
                warnings.Add(name + " · " + blocked[name]);
            }
            var panel = OwnerRow(name);
            var info = (TextBlock)panel.Children[0];
            if (pending)
            {
                info.Text = prefix + "    " + info.Text;
                info.Foreground = box.IsChecked == true ? Brushes.DarkGreen : Brushes.Firebrick;
            }
            box.Content = panel;
            if (box.IsChecked != false || pending)
            {
                var summary = OwnerRow(name);
                var right = (TextBlock)summary.Children[0];
                right.Text = info.Text;
                right.Foreground = info.Foreground;
                list.Add(summary);
            }
        }
        Text("OwnerWarning", String.Join(Environment.NewLine, warnings));
        Btn("SaveLabels").IsEnabled = warnings.Count == 0;
        if (list.Count == 0) list.Add(new TextBlock { Text = "尚未加入整合包" });
    }

    async Task LoadOwners(string id)
    {
        var state = await Task.Run(() => {
            var result = new Dictionary<string,bool?>();
            ownerInfo.Clear();
            blocked.Clear();
            string current = store.Current();
            foreach (string n in store.Names())
            {
                try
                {
                    var entries = store.Inspect(n).Mods;
                    result[n] = entries.Any(m => String.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));
                    if (result[n] == true)
                    {
                        var dependent = entries.FirstOrDefault(m => m.Dependencies.Any(d => d.Required &&
                            String.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase)));
                        if (entries.Count == 1) blocked[n] = "至少保留一个模组，请先加入其他模组。";
                        else if (dependent != null) blocked[n] = dependent.Name + " 仍需要此模组。";
                    }
                    ownerInfo[n] = (store.Pinned(n) ? "★ 置顶    " : "") + (n == current ? "默认    " : "") + entries.Count + " 个模组";
                }
                catch (Exception) { result[n] = null; ownerInfo[n] = "无法核对"; }
            }
            return result;
        });
        owners.Clear();
        var items = Get<StackPanel>("OwnerItems");
        items.Children.Clear();
        foreach (var entry in state)
        {
            if (entry.Value.HasValue) owners.Add(entry.Key, entry.Value.Value);
            var box = new CheckBox { Tag = entry.Key, IsChecked = entry.Value, IsEnabled = entry.Value.HasValue,
                Content = OwnerRow(entry.Key), HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(7,3,2,3), VerticalContentAlignment = VerticalAlignment.Center };
            box.Checked += delegate { OwnerSummary(); };
            box.Unchecked += delegate { OwnerSummary(); };
            items.Children.Add(box);
        }
        if (state.Count == 0) items.Children.Add(new TextBlock { Text = "请先创建整合包" });
        OwnerSummary();
    }

    async Task OpenLabels()
    {
        var row = mods.SelectedItem as ModRow;
        if (row == null) return;
        Btn("RemoveMod").Content=pack==null?"移入回收站":"从当前包移除";
        var pair = LabelFor(row.Mod.Id);
        Text("Original", row.Mod.Name + "   ·   " + row.Mod.Id);
        Text("LabelError", "");
        Get<TextBox>("Alias").Text = pair[0];
        var category = Get<ComboBox>("Category");
        category.ItemsSource = labels.Values.SelectMany(v => v.Skip(1)).Where(v => v != "").Distinct().OrderBy(v => v).ToArray();
        category.Text = ""; tags.Clear(); tags.AddRange(pair.Skip(1).Where(v => v != "")); DrawTags();
        Visible("OwnerSummaryView", true);
        Visible("OwnerMenu", false);
        Btn("EditOwners").ToolTip = "更改所属整合包";
        await LoadOwners(row.Mod.Id);
        Get<Grid>("Shell").IsEnabled = false;
        Visible("LabelLayer", true);
        Get<TextBox>("Alias").Focus();
    }

    async Task SaveLabels()
    {
        var row = (ModRow)mods.SelectedItem;
        string id = row.Mod.Id;
        string alias = Get<TextBox>("Alias").Text.Trim();
        if (!AddTag()) return;
        var values = new[] { alias }.Concat(tags.DefaultIfEmpty("")).ToArray();
        var changes = OwnerBoxes.Where(b => b.IsChecked.HasValue && owners[(string)b.Tag] != b.IsChecked)
            .ToDictionary(b => (string)b.Tag, b => b.IsChecked == true);
        if (changes.Count > 0)
        {
            await Task.Run(() => store.SetMembership(id, changes));

        }
        labels = await Task.Run(() => {
            Directory.CreateDirectory(Path.GetDirectoryName(labelFile));
            var updated = ReadLabels(labelFile);
            if (alias == "" && values[1] == "") updated.Remove(id);
            else updated[id] = values;
            WriteLabels(updated);
            return updated;
        });
        CloseLabels();
        if (pack != null && changes.ContainsKey(pack)) { await ShowMods(pack); return; }
        await UpdateMembershipFilter();
        RefreshLabels();
        if (mods.Items.Contains(row))
        {
            mods.SelectedItem = row;
            mods.ScrollIntoView(row);
        }
        Describe();
        Text("Status", "已保存备注、标签和所属整合包。");
    }

    void RefreshLabels()
    {
        foreach (var row in rows) row.Label = LabelFor(row.Mod.Id);
        var filter = Get<ComboBox>("Filter");
        filter.ItemsSource = new[] { "全部标签", "无标签" }.Concat(rows.SelectMany(r => r.Label.Skip(1))
            .Where(v => v != "").Distinct().OrderBy(v => v).Select(v => "· " + v)).ToArray();
        filter.SelectedIndex = 0;
        Get<TextBox>("Query").Clear();
        FilterRows();
    }

    HashSet<string> assigned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    async Task UpdateMembershipFilter()
    {
        var toggle = Get<CheckBox>("Unassigned");
        Visible("Unassigned", pack == null);
        toggle.IsEnabled = false;
        if (pack != null) return;
        var invalid = new List<string>();
        assigned = await Task.Run(() => {
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in store.Names())
            {
                try { ids.UnionWith(store.Inspect(name).Mods.Select(m => m.Id)); }
                catch (Exception) { invalid.Add(name); }
            }
            return ids;
        });
        if (invalid.Count > 0)
        {
            toggle.IsChecked = false;
            toggle.Content = "归属待核对";
            toggle.ToolTip = "无法核对：" + String.Join("、", invalid);
            ToolTipService.SetShowOnDisabled(toggle, true);
            return;
        }
        toggle.IsEnabled = true;
        toggle.Content = "未加入整合包 (" + rows.Count(m => !assigned.Contains(m.Mod.Id)) + ")";
        toggle.ToolTip = "只显示没有加入任何整合包的模组";
    }

    int scanKind;
    ModScanner lastScan;
    readonly HashSet<string> duplicateIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    internal void SetSummary(ModScanner report)
    {
        lastScan = report;
        scanKind = 0;
        duplicateIds.Clear();
        foreach (var group in report.Mods.GroupBy(m => m.Id, StringComparer.OrdinalIgnoreCase))
            if (group.Count() > 1) duplicateIds.Add(group.Key);
        DrawSummary();
    }

    void DrawSummary()
    {
        var bar = Get<TextBlock>("Summary").Inlines;
        bar.Clear();
        var labels = new[] { lastScan.Mods.Count + " 个模组", "重复 ID  " + lastScan.Duplicates.Count,
            "缺少前置  " + lastScan.Missing.Count, "读取异常  " + lastScan.Errors.Count, "跳过  " + lastScan.Skipped.Count };
        for (int i = 0; i < labels.Length; i++)
        {
            int index = i;
            if (index > 0) bar.Add("    ·    ");
            var link = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(labels[i]));
            link.Foreground = index == scanKind ? System.Windows.Media.Brushes.DarkGreen : System.Windows.Media.Brushes.Teal;
            link.FontWeight = index == scanKind ? FontWeights.Bold : FontWeights.Normal;
            link.Click += delegate {
                scanKind = index == scanKind ? 0 : index;
                if (index == 0)
                {
                    Get<TextBox>("Query").Clear();
                    Get<ComboBox>("Filter").SelectedIndex = 0;
                    Get<CheckBox>("OnlyUpdates").IsChecked = false;
                    Get<CheckBox>("Unassigned").IsChecked = false;
                }
                DrawSummary();
                FilterRows();
            };
            bar.Add(link);
        }
    }

    void FilterRows()
    {
        var filter = Get<ComboBox>("Filter");
        string q = Get<TextBox>("Query").Text.Trim();
        string group = filter.SelectedItem as string;
        var selected = mods.SelectedItem as ModRow;
        bool only = Get<CheckBox>("OnlyUpdates").IsChecked == true;
        bool diagnostic = scanKind >= 3;
        Visible("ScanIssues", diagnostic);
        Visible("Mods", !diagnostic);
        if (diagnostic)
        {
            var box = Get<TextBox>("ScanIssues");
            box.Text = String.Join("\n\n", (scanKind == 3 ? lastScan.Errors : lastScan.Skipped)
                .Where(s => s.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0));
            box.ScrollToHome();
        }
        var shown = rows.Where(r => !diagnostic &&
            (scanKind != 1 || duplicateIds.Contains(r.Mod.Id)) &&
            (scanKind != 2 || lastScan.MissingMods.Contains(r.Mod)) && (!only || r.Result == "有可用更新") && (pack != null || Get<CheckBox>("Unassigned").IsChecked != true || !assigned.Contains(r.Mod.Id)) && (filter.SelectedIndex <= 0 ||
            (filter.SelectedIndex == 1 ? r.Label[1] == "" : r.Label.Skip(1).Any(v => "· " + v == group))) &&
            (r.Title + " " + r.Mod.Name + " " + r.Mod.Author + " " + r.Mod.Id).IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
        mods.ItemsSource = shown;
        Btn("BulkManage").IsEnabled = Btn("Edit").IsEnabled = Btn("Upgrade").IsEnabled = shown.Count > 0;
        bool emptyPack = pack != null && rows.Count == 0 && !diagnostic;
        Visible("EmptyPack",emptyPack);
        Visible("ModDetails",!emptyPack);
        if (shown.Count > 0) mods.SelectedItem = shown.Contains(selected) ? selected : shown[0];
        else Text("Details", "");
        Text("Empty", diagnostic ? (Get<TextBox>("ScanIssues").Text.Length == 0 ? "没有匹配的记录" : "") : shown.Count > 0 ? "" : rows.Count == 0 ? (emptyPack ? "" : "暂无模组") : "没有匹配的模组");
    }

    const string ProjectPage = "https://github.com/szy040810-cloud/StardewModManager";
    const string LatestApi = "https://api.github.com/repos/szy040810-cloud/StardewModManager/releases/latest";
    internal static readonly Version AppVersion = typeof(Manager).Assembly.GetName().Version;
    internal static string DisplayAppVersion
    {
        get { return "v" + AppVersion.ToString(AppVersion.Revision > 0 ? 4 : AppVersion.Build > 0 ? 3 : 2); }
    }

    readonly List<UIElement> errorParents = new List<UIElement>();
    string errorKind;
    internal void ShowFailure(Exception ex)
    {
        if (!Window.IsEnabled)
        {
            Window.Dispatcher.BeginInvoke(new Action(() => { if (Window.IsEnabled) ShowFailure(ex); }));
            return;
        }
        var layer=Get<Grid>("ErrorLayer");
        if (layer.Visibility == Visibility.Visible) return;
        errorKind=ex.GetType().Name;
        Text("ErrorMessage",ex.Message);
        foreach (UIElement child in ((Grid)layer.Parent).Children)
            if (child!=layer && child.IsEnabled)
            {
                errorParents.Add(child);
                child.IsEnabled=false;
            }
        Visible("ErrorLayer",true);
        Btn("DismissError").Focus();
    }

    void DismissFailure()
    {
        Visible("ErrorLayer",false);
        foreach (var child in errorParents) child.IsEnabled=true;
        errorParents.Clear();
    }

    internal static string FeedbackUrl(string kind = "")
    {
        string body = "管理器版本 " + DisplayAppVersion + "\n异常类型 " + kind + "\n\n### 遇到了什么问题\n\n### 复现步骤\n1. \n2. \n\n### 预期结果\n\n### 实际结果或报错\n\n<!-- 公开提交前请移除密钥、账号和私人路径。 -->";
        return ProjectPage + "/issues/new?title=" + Uri.EscapeDataString("[Bug] ") + "&body=" + Uri.EscapeDataString(body);
    }

    void OpenProjectPage(string url)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
        catch { Dialog("无法打开浏览器", "请复制以下地址到浏览器：\n" + url, null, null); }
    }

    string newerTag;
    internal async Task CheckAppVersion(bool manual, Func<string> readTag)
    {
        var button = Btn("AppUpdate");
        if (!button.IsEnabled) return;
        button.IsEnabled = false;
        button.Content = "正在检查…";
        try
        {
            string tag = await Task.Run(readTag);
            Version parsed;
            if (String.IsNullOrEmpty(tag) || !System.Text.RegularExpressions.Regex.IsMatch(tag, @"^[vV]?[0-9]+(\.[0-9]+){1,3}\z") ||
                !Version.TryParse(tag.TrimStart('v','V'), out parsed)) throw new InvalidDataException();
            newerTag = parsed > AppVersion ? "v"+parsed : null;
            button.ToolTip = newerTag == null ? "管理器 "+DisplayAppVersion+" 已是最新版本" : "打开 GitHub 正式发布页下载新版";
            if (manual && newerTag == null) Text("Status",button.ToolTip.ToString());
        }
        catch (Exception)
        {
            button.ToolTip = "暂时无法检查管理器更新，点击重试";
            if (manual) Text("Status",button.ToolTip.ToString());
        }
        finally
        {
            button.Content = newerTag == null ? "检查更新" : "下载新版 " + newerTag;
            button.IsEnabled = true;
        }
    }

    internal void WireAppLinks()
    {

        Func<string> readTag = () => Fetch(LatestApi,null,"tag_name");
        Btn("AppUpdate").Click += async delegate {
            if (newerTag != null) OpenProjectPage(ProjectPage+"/releases/latest");
            else await CheckAppVersion(true,readTag);
        };
        Window.ContentRendered += async delegate { await CheckAppVersion(false,readTag); };
    }

    internal Manager(string data, string mockGame, string translationZip=null)
    {
        storage = Path.Combine(data, "Modpacks");
        simulation = mockGame;
        locator = new GameLocatorService(Path.Combine(data, "game.txt"));
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Desktop.xaml"))
            Window = (Window)XamlReader.Load(stream);
        using (var iconStream = typeof(Manager).Assembly.GetManifestResourceStream("Junimo.png"))
        {
            var logo = new System.Windows.Media.Imaging.BitmapImage();
            logo.BeginInit();
            logo.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            logo.StreamSource = iconStream;
            logo.EndInit();
            logo.Freeze();
            Get<System.Windows.Controls.Image>("JunimoLogo").Source = logo;
            Window.Icon = logo;
        }
        Window.MaxHeight = SystemParameters.WorkArea.Height;
        Window.MaxWidth = SystemParameters.WorkArea.Width;
        games = Get<ComboBox>("Games");
        packs = Get<ListBox>("Packs");
        mods = Get<ListBox>("Mods");
        editor = Get<TextBox>("Editor");
        labelFile = Path.Combine(data, "labels.json");
        labels = new Dictionary<string,string[]>(StringComparer.OrdinalIgnoreCase);

        mods.AddHandler(Button.ClickEvent, new RoutedEventHandler((s,e) => {
            var pencil = e.OriginalSource as Button;
            if (pencil == null || (string)pencil.Tag != "Pencil") return;
            e.Handled = true;
            mods.SelectedItem = pencil.DataContext;
            Run(OpenLabels);
        }));
        Btn("EditOwners").Click += delegate {
            bool editing = Get<ScrollViewer>("OwnerMenu").Visibility != Visibility.Visible;
            Visible("OwnerSummaryView", !editing);
            Visible("OwnerMenu", editing);
            Btn("EditOwners").ToolTip = editing ? "收起选择" : "更改所属整合包";
        };
        Btn("AddTag").Click += delegate { AddTag(); };
        Get<ComboBox>("Category").PreviewKeyDown += (s,e) => {
            if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; AddTag(); }
        };
        Btn("DismissLabels").Click += delegate { CloseLabels(); };
        Btn("SaveLabels").Click += delegate { Run(SaveLabels); };
        Get<CheckBox>("Unassigned").Checked += delegate { FilterRows(); };
        Get<CheckBox>("Unassigned").Unchecked += delegate { FilterRows(); };
        Get<TextBox>("Query").TextChanged += delegate { FilterRows(); };
        Get<ComboBox>("Filter").SelectionChanged += delegate { FilterRows(); };
        games.SelectionChanged += delegate {
            if (!updating && games.SelectedItem != null) Run(() => SelectGame(((GameRow)games.SelectedItem).Game));
        };
        packs.AddHandler(Button.ClickEvent, new RoutedEventHandler(RowAction));

        packs.ItemContainerGenerator.StatusChanged += delegate {
            if (store == null || packs.ItemContainerGenerator.Status != System.Windows.Controls.Primitives.GeneratorStatus.ContainersGenerated) return;
            foreach (string item in packs.Items)
            {
                var row = packs.ItemContainerGenerator.ContainerFromItem(item) as ListBoxItem;
                if (row != null) row.Tag = store.Pinned(item) ? "pinned" : null;
            }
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
        WireZh();
        WireBulk();
        Btn("OpenModFolder").Click += delegate {
            var row = mods.SelectedItem as ModRow;
            if (row == null) { Text("Status","请先选择模组"); return; }
            try
            {
                var path=ResolveFolder(row.Mod);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute=true, Verb="open" });
            }
            catch (Exception ex) { ShowFailure(ex); }
        };
        Btn("Refresh").Click += delegate { Run(() => ShowMods(pack)); };
        Btn("Batch").Click += delegate { BatchDialog(); };
        Btn("ImportMods").Click += delegate { Run(() => ImportArchives(PickArchives(true))); };
        Window.PreviewMouseDown += (sender, e) => {
            var creation = Get<StackPanel>("Creation");
            if (Busy || !creation.IsVisible || creation.IsMouseOver || Btn("NewPack").IsMouseOver) return;
            if (mods.IsMouseOver)
            {
                var hit = e.OriginalSource as System.Windows.DependencyObject;
                while (hit is System.Windows.Media.Visual && hit != mods)
                {
                    if (hit is CheckBox || hit is System.Windows.Controls.Primitives.ScrollBar) return;
                    hit = System.Windows.Media.VisualTreeHelper.GetParent(hit);
                }
            }
            Visible("Creation", false);
            Get<TextBox>("PackName").Clear();
        };
        Btn("NewPack").Click += delegate { Run(async () => {
            if (game == null) throw new InvalidOperationException("请先定位游戏");
            if (pack != null) await ShowMods(null);
            bool open = !Get<StackPanel>("Creation").IsVisible;
            Visible("Creation", open);
            if (!open) Get<TextBox>("PackName").Clear();
            if (open) await Get<TextBox>("PackName").Dispatcher.InvokeAsync(new Action(() => Get<TextBox>("PackName").Focus()));
        }); };
        Btn("PackOptions").Click += delegate {
            var menu = new ContextMenu { PlacementTarget = Btn("PackOptions"), Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            foreach (string target in packs.Items)
            {
                string chosen = target;
                var entry = new MenuItem { Header = new TextBlock { Text = chosen } };
                var edit = new MenuItem { Header = "编辑模组" };
                edit.Click += delegate { Run(() => Manage(false, chosen)); };
                var remove = new MenuItem { Header = "删除" };
                remove.Click += delegate {
                    Dialog("删除整合包", "将「" + chosen + "」移入回收站？可从回收站恢复。", "移入回收站", async () => {
                        await Task.Run(() => store.Archive(chosen));
                        CloseDialog();
                        if (chosen == pack) await ShowMods(null);
                        else { RefreshSidebar(pack); if (pack == null) { await UpdateMembershipFilter(); FilterRows(); } }
                    });
                };
                entry.Items.Add(edit);
                entry.Items.Add(remove);
                menu.Items.Add(entry);
            }
            if (menu.Items.Count == 0) menu.Items.Add(new MenuItem { Header = "暂无整合包", IsEnabled = false });
            ShowPackMenu(menu);
        };
        Btn("Create").Click += delegate { Run(Create); };
        Btn("Switch").Click += delegate { Run(async () => {
            await Task.Run(() => store.Switch(pack));
            Text("DefaultPack", "默认  ·  " + pack);
            Text("Status", "默认整合包已保存。");
        }); };
        Btn("Edit").Click += delegate { Run(Edit); };
        Btn("Launch").Click += delegate { ConfirmStart(pack, rows.Select(m => m.Title + "   " + m.Version)); };
        Btn("StartGame").Click += delegate { Run(async () => {
            string target = store.Current();
            string[] details = target == null ? new string[0] : await Task.Run(() =>
                ModScanner.Scan(store.ModsPath(target)).Mods.Select(m => m.Name + "   " + m.Version).ToArray());
            ConfirmStart(target, details);
        }); };
        Get<CheckBox>("OnlyUpdates").Click += delegate { FilterRows(); };
        mods.AddHandler(Button.ClickEvent, new System.Windows.RoutedEventHandler((s,e) => {
            var button = e.OriginalSource as Button;
            if (button == null || !Object.Equals(button.Tag,"RowUpgrade")) return;
            e.Handled = true;
            var row = button.DataContext as ModRow;
            if (Busy || row == null || row.Result != "有可用更新" || !mods.Items.Contains(row)) return;
            mods.SelectedItem = row;
            Run(Upgrade);
        }));
        Btn("Upgrade").Click += delegate { Run(Upgrade); };
        Btn("CloseUpgrade").Click += delegate { CloseUpgrade(); };
        Btn("AutoZip").Click += delegate { Run(() => ApplyUpgrade(true)); };
        Btn("LocalZip").Click += delegate { Run(() => ApplyUpgrade(false)); };
        Btn("WebZip").Click += delegate {
            try
            {
                System.Diagnostics.Process.Start("https://www.nexusmods.com/stardewvalley/mods/" + upgradeId + "?tab=files");
                Btn("LocalZip").Content = "已下载，选择 ZIP 导入";
                Text("UpgradeHint","在浏览器选择对应的主文件，点击 Manual Download。下载完成后，回到这里选择刚下载的 ZIP。");
            }
            catch (Exception) { Text("UpgradeHint","无法打开浏览器。请自行下载后选择手动导入。"); }
        };
        Btn("Account").Click += delegate { Account(); };
        Btn("Cancel").Click += delegate {
            if (!Busy) CloseDialog();
            else if (checkingBatch)
            {
                stopBatch = true;
                Btn("Cancel").Content = "正在等待当前项完成…";
                Btn("Cancel").IsEnabled = false;
            }
        };
        Btn("Accept").Click += delegate { if (accept != null) Run(accept); };
        Btn("Manage").Click += delegate { Run(() => Manage(false)); };
        Btn("FillPack").Click += delegate { Run(() => emptyLibrary ? ShowMods(null) : Manage(false)); };
        Btn("Trash").Click += delegate { Run(() => Manage(true)); };
        Btn("Back").Click += delegate { CloseManager(); };
        WireLogin();
        Btn("DismissError").Click += delegate { DismissFailure(); };
        Btn("Feedback").Click += delegate {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(FeedbackUrl(errorKind)) { UseShellExecute=true }); }
            catch { Text("ErrorMessage","无法打开浏览器，请访问 "+ProjectPage+"/issues/new"); }
        };
        WireSharing();
        RestoreNexus();
        foreach (var op in new[] { "Apply", "Rename", "Duplicate", "Archive", "Restore" })
            Btn(op).Click += delegate { Run(() => Change(op)); };
        Window.Closing += (s,e) => {
            if (Busy) { e.Cancel = true; Text("Status", "请等待操作完成或先退出游戏。"); }
        };
        Window.Loaded += delegate { Run(async delegate {
            await Detect(false);
            if (translationZip!=null && game!=null) await PreviewTranslation(translationZip,null);
        }); };
    }

    void ConfirmStart(string name, System.Collections.Generic.IEnumerable<string> details)
    {
        Dialog(name == null ? "启动原版游戏？" : "启动「" + name + "」？", name == null ? "直接启动 Stardew Valley，不加载 SMAPI 和模组。" : "仅运行来源可信的模组。此次启动不会更改默认包。\n\n" +
                store.ModsPath(name) + "\n\n" + String.Join("\n", details.DefaultIfEmpty("此包为空，将通过 SMAPI 启动，不加载包内模组。")),
                "确认启动", async () => {
                    CloseDialog();
                    LastPid = 0;
                    using (var process = name == null ? System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo {
                        FileName = Path.Combine(game.Root, "Stardew Valley.exe"), WorkingDirectory = game.Root, UseShellExecute = false
                    }) : GameLauncher.Start(store, name))
                    {
                        LastPid = process.Id;
                        Text("Status", "正在运行「" + (name ?? "原版游戏") + "」。请退出游戏后再切换或编辑。");
                        await Task.Run(() => process.WaitForExit());
                        Text("Status", "游戏已退出  ·  退出码 " + process.ExitCode);
                    }
                });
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
            if (Get<Grid>("ShareLayer").IsVisible) Text("ShareHint", ex.Message);
            else if (Get<Grid>("LabelLayer").IsVisible) Text("LabelError", ex.Message);
            else if (Get<Grid>("ManageLayer").IsVisible) Text("ManageError", ex.Message);
            else if (Get<Grid>("Shade").IsVisible) Text("Warning", ex.Message);
            ShowFailure(ex);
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
        Visible("Unassigned", false);
        Get<CheckBox>("Unassigned").IsChecked = false;
        game = selected;
        store = null;
        pack = null;
        Visible("EmptyPack",false);
        Visible("ModDetails",true);
        Visible("ImportMods", false);
        updating = true;
        packs.ItemsSource = null;
        updating = false;
        rows.Clear();  mods.ItemsSource = null;
        Btn("BulkManage").IsEnabled=false;
        Text("DefaultPack", "");
        Text("Heading", "本地模组库");
        Text("Summary", "");
        scanKind = 0;
        Visible("ScanIssues", false);
        Visible("Mods", true);
        Text("Details", "");
        Visible("LibraryStart", false); Visible("Actions", false); Visible("Manage", false);
        Visible("Creation", false);
        Visible("NoPacks", false);
        Btn("ImportPack").IsEnabled = Btn("Trash").IsEnabled = Btn("Remember").IsEnabled = Btn("Refresh").IsEnabled = Btn("Library").IsEnabled = game != null;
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

    bool emptyLibrary;

    async Task ShowMods(string name)
    {
        pack = name;
        bool library = pack == null;
        Visible("LibraryStart", false); Visible("Actions", false); Visible("Manage", false);
        Visible("Creation", false);
        rows.Clear();  mods.ItemsSource = null;
        Btn("BulkManage").IsEnabled=false;
        Text("Heading", name ?? "本地模组库");
        Text("Summary", "");
        scanKind = 0;
        Visible("ScanIssues", false);
        Visible("Mods", true);
        Text("Empty", "未读取到模组");
        Text("Details", "");
        Visible("ImportMods", false);
        var names = await Task.Run(() => store.Names());
        updating = true;
        packs.ItemsSource = names;
        packs.SelectedItem = name;
        updating = false;
        Visible("NoPacks", names.Length == 0);
        Text("DefaultPack", "默认  ·  " + (store.Current() ?? "未设置"));
        Text("StartTarget", store.Current() == null ? "原版游戏（未设置默认整合包）" : "默认整合包  ·  " + store.Current());
        var scan = await Task.Run(() => library ? store.Library() : store.Inspect(name));
        Visible("ImportMods", library);
        SetSummary(scan);
        if (scan.Errors.Count > 0) ShowFailure(new InvalidDataException("读取异常 "+scan.Errors.Count+" 项。关闭后可点「读取异常」查看。\n"+scan.Errors.First()));
        labels = ReadLabels(labelFile);
        var modNames = scan.Mods.ToLookup(m=>m.Name,StringComparer.OrdinalIgnoreCase);
        var translations = await Task.Run(()=>scan.Mods.ToDictionary(m=>m,m=>ZhStatus(m)));
        rows = scan.Mods.OrderBy(m => recentFolders.Contains(m.Folder) ? recentFolders.IndexOf(m.Folder) : Int32.MaxValue)
            .Select(m => new ModRow { Mod = m, Chinese = translations[m], SameName = modNames[m.Name].Count()>1, IsNew = recentFolders.Contains(m.Folder),
            Choice = library ? Visibility.Visible : Visibility.Collapsed }).ToList();
        bool emptyPack = !library && rows.Count == 0;
        if (emptyPack)
        {
            emptyLibrary = await Task.Run(() => store.Library().Mods.Count == 0);
            Text("EmptyPackHint",emptyLibrary ? "先到本地模组库导入模组，再添加到此包。" : "从本地模组库选择，必需前置会自动加入。");
            Btn("FillPack").Content = emptyLibrary ? "前往本地模组库" : "添加模组";
        }
        await UpdateMembershipFilter();
        RefreshLabels();
        Visible("Creation", false);
        Visible("LibraryStart", library); Visible("Actions", !library); Visible("Manage", !library);
        Btn("Create").IsEnabled = library;
        Btn("Batch").IsEnabled = !emptyPack;
        Btn("Launch").IsEnabled = game.ApiMissing.Length == 0;
        Text("Status", library ? "输入名称可创建空包，勾选模组时会自动加入必需前置。" :
            game.ApiMissing.Length > 0 ? "SMAPI 不完整，请查看检测详情。" : "启动此包不会更改默认选择。");
    }

    internal static string OnlineResult(string response, LocalMod mod)
    {
        var parser = new System.Web.Script.Serialization.JavaScriptSerializer();
        var data = parser.Deserialize<Dictionary<string,object>[]>(response);
        var entry = data.SingleOrDefault(x => x.ContainsKey("id") &&
            String.Equals(x["id"] as string, mod.Id, StringComparison.OrdinalIgnoreCase));
        if (entry == null) return "未收到匹配的模组信息";
        object field;
        if (entry.TryGetValue("errors", out field) && field is System.Collections.ICollection &&
            ((System.Collections.ICollection)field).Count > 0) return "服务返回错误，暂时无法确认版本";
        if (!entry.TryGetValue("suggestedUpdate", out field) || field == null)
            return "未返回更新建议，无法确认是否为最新版";
        var suggestion = field as Dictionary<string,object>;
        if (suggestion == null || !suggestion.ContainsKey("version")) return "无法解析推荐版本";
        string version = suggestion["version"] as string;
        if (String.IsNullOrWhiteSpace(version)) return "未提供推荐版本";
        return "SMAPI 推荐版本  " + version + (suggestion.ContainsKey("url") ? "\n" + suggestion["url"] : "");
    }

    static string QueryUpdate(string body)
    {
        // Legacy .NET defaults to SSL3 and TLS 1.0 for this executable.
        System.Net.ServicePointManager.SecurityProtocol = System.Net.SecurityProtocolType.Tls12;
        var request = (System.Net.HttpWebRequest)System.Net.WebRequest.Create("https://smapi.io/api/v3.0/mods");
        request.AllowAutoRedirect = false;
        request.Timeout = request.ReadWriteTimeout = 12000;
        request.Method = "POST";
        request.ContentType = "application/json";
        var bytes = System.Text.Encoding.UTF8.GetBytes(body);
        request.ContentLength = bytes.Length;
        using (var stream = request.GetRequestStream()) stream.Write(bytes, 0, bytes.Length);
        using (var response = request.GetResponse())
        using (var reader = new StreamReader(response.GetResponseStream())) return reader.ReadToEnd();
    }

    internal static string CompareRelease(string local, string remote)
    {
        Version current, latest;
        if (String.IsNullOrWhiteSpace(remote) || !Version.TryParse(local, out current) ||
            !Version.TryParse(remote.Trim().TrimStart('v','V'), out latest)) return "无法确认";
        if (latest == current) return "已是最新";
        return latest > current ? "有可用更新" : "无法确认";
    }

    string nexusKey;
    internal Func<string,string,string> MockNexus = null;
    string Fetch(string url, string key, string field)
    {
        var obj = new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<Dictionary<string,object>>(FetchJson(url,key));
        return obj[field] as string;
    }

    string FetchJson(string url, string key)
    {
        string json;
        if (key != null && MockNexus != null) json = MockNexus(url, key);
        else
        {
            System.Net.ServicePointManager.SecurityProtocol = System.Net.SecurityProtocolType.Tls12;
            var req = (System.Net.HttpWebRequest)System.Net.WebRequest.Create(url);
            req.UserAgent = "StardewModManager/" + DisplayAppVersion.Substring(1);
            req.Accept = "application/json";
            req.AllowAutoRedirect = false;
            req.Timeout = req.ReadWriteTimeout = 10000;
            if (key != null)
            {
                req.Headers["apikey"] = key;
                req.Headers["Application-Name"] = "StardewModManager";
                req.Headers["Application-Version"] = DisplayAppVersion.Substring(1);
            }
            using (var res = (System.Net.HttpWebResponse)req.GetResponse())
            using (var reader = new StreamReader(res.GetResponseStream()))
            {
                if ((int)res.StatusCode != 200) throw new InvalidDataException();
                json = reader.ReadToEnd();
            }
        }
        return json;
    }

    internal async Task BindNexus(string key)
    {
        if (String.IsNullOrWhiteSpace(key) || key.Any(ch => ch < 33 || ch > 126))
            throw new InvalidDataException();
        string name = await Task.Run(() => Fetch("https://api.nexusmods.com/v1/users/validate.json", key, "name"));
        if (String.IsNullOrWhiteSpace(name)) throw new InvalidDataException();
        Directory.CreateDirectory(Path.GetDirectoryName(KeyFile));
        byte[] plain = System.Text.Encoding.UTF8.GetBytes(key + "\n" + name);
        string temp = KeyFile + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temp, System.Security.Cryptography.ProtectedData.Protect(plain, null,
                System.Security.Cryptography.DataProtectionScope.CurrentUser));
            if (File.Exists(KeyFile)) File.Replace(temp, KeyFile, null);
            else File.Move(temp, KeyFile);
        }
        finally
        {
            Array.Clear(plain,0,plain.Length);
            if (File.Exists(temp)) File.Delete(temp);
        }
        SetNexus(key,name);
    }

    string KeyFile { get { return Path.Combine(Path.GetDirectoryName(labelFile),"nexus.dat"); } }

    void RestoreNexus()
    {
        if (!File.Exists(KeyFile)) return;
        try
        {
            byte[] plain = System.Security.Cryptography.ProtectedData.Unprotect(File.ReadAllBytes(KeyFile), null,
                System.Security.Cryptography.DataProtectionScope.CurrentUser);
            try
            {
                string[] parts = System.Text.Encoding.UTF8.GetString(plain).Split(new[] { '\n' }, 2);
                if (parts.Length != 2 || parts.Any(String.IsNullOrWhiteSpace)) return;
                SetNexus(parts[0],parts[1]);
            }
            finally { Array.Clear(plain,0,plain.Length); }
        }
        catch (Exception) { Btn("Account").ToolTip = "无法读取已保存的密钥，请重新登录"; }
    }

    void SetNexus(string key,string name)
    {
        nexusKey = key;
        Btn("Account").Content = "N网 · " + name;
        Btn("Account").ToolTip = name + " · 点击退出授权";
    }

    void Account()
    {
        if (nexusKey != null)
        {
            try { File.Delete(KeyFile); }
            catch (Exception) { Text("Status","无法清除本机密钥，请检查文件权限后重试。"); return; }
            nexusKey = null;
            Btn("Account").Content = "登录 Nexus Mods";
            Btn("Account").ToolTip = null;
            Text("Status", "已退出 Nexus Mods");
            return;
        }
        Text("LoginHint", "");
        Get<Grid>("Shell").IsEnabled = false;
        Visible("LoginLayer", true);
        Get<PasswordBox>("ApiInput").Focus();
    }

    void CloseLogin()
    {
        Get<PasswordBox>("ApiInput").Clear();
        Visible("LoginLayer", false);
        Get<Grid>("Shell").IsEnabled = true;
    }

    void WireLogin()
    {
        var link = Btn("GetKey");
        var input = Get<PasswordBox>("ApiInput");
        var bind = Btn("LoginBind");
        var hint = Get<TextBlock>("LoginHint");
        Btn("LoginBack").Click += delegate { CloseLogin(); };
        link.Click += delegate {
            try { System.Diagnostics.Process.Start("https://www.nexusmods.com/users/myaccount?tab=api+access"); }
            catch { hint.Text = "请在 Nexus Mods 账号设置中打开 API Access。"; }
        };
        bind.Click += async delegate {
            bind.IsEnabled = false;
            Btn("LoginBack").IsEnabled = false;
            hint.Text = "正在验证…";
            try
            {
                await BindNexus(input.Password.Trim());
                bind.IsEnabled = true;
                CloseLogin();
            }
            catch (System.Net.WebException ex)
            {
                using (var res = ex.Response as System.Net.HttpWebResponse)
                    hint.Text = res == null ? "连接失败，请检查网络。" :
                        (int)res.StatusCode == 429 ? "请求频繁，请稍后重试。" :
                        "验证失败，HTTP " + (int)res.StatusCode + "。请检查密钥和访问权限。";
            }
            catch (System.Security.Cryptography.CryptographicException) { hint.Text = "Windows 无法加密密钥，请检查当前用户环境。"; }
            catch (UnauthorizedAccessException) { hint.Text = "无法写入本机密钥，请检查目录权限。"; }
            catch (IOException) { hint.Text = "请检查密钥内容和本机数据目录。"; }
            catch { hint.Text = "请检查个人 API Key 或稍后重试。"; }
            finally { Btn("LoginBack").IsEnabled = true; input.Clear(); bind.IsEnabled = true; }
        };
    }

    internal string Release(string source)
    {
        if (System.Text.RegularExpressions.Regex.IsMatch(source, @"(?i)^GitHub:[\w-]+/[\w.-]+\z"))
            return Fetch("https://api.github.com/repos/" + source.Substring(7) + "/releases/latest", null, "tag_name");
        if (System.Text.RegularExpressions.Regex.IsMatch(source, @"(?i)^Nexus:[0-9]+\z"))
        {
            if (nexusKey == null) throw new InvalidOperationException("请先登录 Nexus Mods");
            return Fetch("https://api.nexusmods.com/v1/games/stardewvalley/mods/" + source.Substring(6) + ".json", nexusKey, "version");
        }
        return null;
    }

    string CheckRelease(LocalMod mod, string body, out string state)
    {
        state = "无法确认";
        var notes = new List<string>();
        foreach (string source in mod.Sources.Distinct().OrderByDescending(s => s.StartsWith("GitHub:", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                string remote = Release(source);
                if (!String.IsNullOrEmpty(remote))
                {
                    state = CompareRelease(mod.Version, remote);
                    notes.Add(source + "   ·   发布版本 " + remote);
                    if (state != "无法确认") return String.Join("\n", notes);
                }
                else notes.Add(source + "   ·   未读取到可比较版本");
            }
            catch (System.Net.WebException ex)
            {
                using (var response = ex.Response as System.Net.HttpWebResponse)
                {
                    string reason = response == null ? "连接失败" :
                        (int)response.StatusCode == 403 ? "API 拒绝访问（403），请检查授权或访问权限" :
                        (int)response.StatusCode == 429 ? "请求过于频繁，请稍后重试" :
                        "来源不可用（HTTP " + (int)response.StatusCode + "）";
                    notes.Add(source + "   ·   " + reason);
                }
            }
            catch (InvalidOperationException) { notes.Add(source + " · 请先登录 Nexus Mods"); }
            catch (Exception) { notes.Add(source + "   ·   无法解析发布版本"); }
        }
        string advice;
        try { advice = OnlineResult(QueryUpdate(body), mod); }
        catch (System.Net.WebException ex)
        {
            notes.Add("SMAPI 查询失败：" + ex.Message);
            return String.Join("\n", notes);
        }
        notes.Add(advice);
        if (advice.StartsWith("SMAPI 推荐版本"))
        {
            string candidate = advice.Split('\n')[0].Substring("SMAPI 推荐版本".Length).Trim();
            if (CompareRelease(mod.Version, candidate) == "有可用更新") state = "有可用更新";
        }
        return String.Join("\n", notes);
    }

    internal Func<LocalMod,string> SimulatedCheck = null;
    bool checkingBatch, stopBatch;
    void BatchDialog()
    {
        var scope = mods.Items.Cast<ModRow>().ToArray();
        var targets = scope.Where(r => r.Mod.Sources.Length > 0).ToArray();
        int skipped = scope.Length - targets.Length;
        if (targets.Length == 0)
        {
            Dialog("批量检查", "当前列表没有可查询的更新来源。", null, null);
            return;
        }
        string api = Program.DisplayVersion(game.ApiVersion);
        string version = Program.DisplayVersion(game.GameVersion);
        string preview = "按当前筛选检查 " + targets.Length + " 个模组，跳过 " + skipped + " 个无来源模组。\n" +
            "先访问 GitHub 或 Nexus。无法确认时会向 smapi.io 发送下列模组的 ID、来源、版本及环境信息。\n" +
            "Windows · 游戏 " + version + " · SMAPI " + api + "\n\n" +
            String.Join("\n", targets.Select(r => r.Mod.Name + "  " + r.Mod.Version + "  ·  " + r.Mod.Id + "  " + String.Join(", ", r.Mod.Sources)));
        Dialog("批量检查更新", preview, "联网检查", async () => {
            var notes = new List<string>();
            var editorBox = Get<TextBox>("Editor");
            Visible("Accept", false);
            var cancel = Btn("Cancel");
            var original = cancel.Content;
            checkingBatch = true;
            stopBatch = false;
            cancel.Content = "当前项完成后停止";
            Window.IsEnabled = true;
            try
            {
                foreach (var row in targets)
                {
                    var mod = row.Mod;
                    if (stopBatch) break;
                    editorBox.Text = "正在检查 " + (notes.Count + 1) + " / " + targets.Length + "   " + mod.Name;
                    string state = "无法确认";
                    string detail = "";
                    try
                    {
                        if (SimulatedCheck != null) state = SimulatedCheck(mod);
                        else
                        {
                            var payload = new { mods = new[] { new { id = mod.Id, updateKeys = mod.Sources, installedVersion = mod.Version } },
                                apiVersion = api, gameVersion = version, platform = "Windows" };
                            string body = new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(payload);
                            detail = await Task.Run(() => CheckRelease(mod, body, out state));
                        }
                    }
                    catch (Exception ex) { state = "无法确认"; detail = ex.Message; }
                    row.Result = state;
                    notes.Add(mod.Name + "  " + mod.Version + "  ·  " + state + "\n" + detail);
                }
            }
            finally
            {
                checkingBatch = false;
                cancel.Content = original;
                cancel.IsEnabled = true;
            }
            FilterRows();
            var completed = targets.Take(notes.Count);
            int remaining = targets.Length - notes.Count;
            int updates = completed.Count(r => r.Result == "有可用更新");
            int unknown = completed.Count(r => r.Result == "无法确认");
            string summary = (remaining > 0 ? "已停止，本次已检查 " + notes.Count + "，未检查 " + remaining + "\n" : "") +
                "可更新 " + updates + "    已是最新 " + (notes.Count - updates - unknown) +
                "    无法确认 " + unknown + "    无来源 " + skipped;
            Dialog("批量检查结果", summary + "\n\n" + String.Join("\n\n", notes), null, null);
            Text("Status", summary);
        });
    }

    void UpdateDialog(string local)
    {
        var row = mods.SelectedItem as ModRow;
        if (row == null || row.Mod.Sources.Length == 0)
        {
            Dialog("更新提示", (row == null ? "请选择模组" : row.Title + " 未声明更新来源") + "\n\n" + local, null, null);
            return;
        }
        var mod = row.Mod;
        var payload = new { mods = new[] { new { id = mod.Id, updateKeys = mod.Sources, installedVersion = mod.Version } },
            apiVersion = Program.DisplayVersion(game.ApiVersion), gameVersion = Program.DisplayVersion(game.GameVersion), platform = "Windows" };
        string body = new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(payload);
        string header = mod.Name + "   ·   本地 " + mod.Version;
        string preview = "先读取所列 GitHub 或 Nexus 官方接口，无法确认时向 smapi.io 查询以下信息。"
            + "\n" + mod.Id + "  ·  " + String.Join(", ", mod.Sources)
            + "\nWindows  ·  游戏 " + payload.gameVersion + "  ·  SMAPI " + payload.apiVersion;
        Dialog(header, preview + "\n\n" + local, "联网查询此模组", async () => {
            string result;
            string state = "无法确认";
            try { result = await Task.Run(() => CheckRelease(mod, body, out state)); }
            catch (System.Net.WebException e)
            {
                result = e.Status == System.Net.WebExceptionStatus.SecureChannelFailure ||
                    e.Status == System.Net.WebExceptionStatus.TrustFailure
                    ? "无法与 smapi.io 建立安全连接。请检查系统时间、证书或代理设置。"
                    : "联网查询失败，请稍后重试。\n" + e.Message;
            }
            catch (Exception) { result = "响应格式无法识别，暂时无法确认版本。"; }
            row.Result = state;
            FilterRows();
            Dialog(header, state + "\n\n" + result + "\n\n" + local, null, null);
            Text("Status", "查询结束");
        });
    }

    internal static string UpdatesFor(IEnumerable<LocalMod> mods, string log)
    {
        var lines = new List<string>();
        string text = "";
        try
        {
            using (var file = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(file)) text = reader.ReadToEnd();
            lines.Add("SMAPI 本机日志  ·  " + File.GetLastWriteTime(log).ToString("yyyy-MM-dd HH:mm"));
        }
        catch (IOException) { lines.Add("暂无可读的 SMAPI 日志"); }
        catch (UnauthorizedAccessException) { lines.Add("无法读取 SMAPI 日志"); }
        lines.Add("仅展示最近一次游戏日志中的更新提示。未提示的模组可能未加载或未检查。");
        var notices = new List<string>();
        foreach (var mod in mods)
        {
            var sources = new List<string>();
            foreach (string key in mod.Sources)
            {
                if (System.Text.RegularExpressions.Regex.IsMatch(key, @"(?i)^Nexus:[0-9]+$"))
                    sources.Add("https://www.nexusmods.com/stardewvalley/mods/" + key.Substring(6));
                else if (System.Text.RegularExpressions.Regex.IsMatch(key, @"(?i)^GitHub:[\w.-]+/[\w.-]+$"))
                    sources.Add("https://github.com/" + key.Substring(7) + "/releases");
                else sources.Add(key);
            }
            lines.Add("\n" + mod.Name + "  ·  本地 " + mod.Version);
            if (sources.Count == 0) lines.Add("未声明更新来源");
            lines.AddRange(sources);
            foreach (string line in text.Split('\n'))
            {
                var match = System.Text.RegularExpressions.Regex.Match(line,
                    @"(?i)^\[[^\]]*SMAPI\]\s+" + System.Text.RegularExpressions.Regex.Escape(mod.Name) +
                    @"\s+([0-9]+(?:\.[0-9]+){1,3}):\s+(https?://\S+)");
                if (!match.Success || !sources.Any(s => String.Equals(s.Replace("www.", "").TrimEnd('/'),
                    match.Groups[2].Value.Replace("www.", "").TrimEnd('/'), StringComparison.OrdinalIgnoreCase))) continue;
                Version installed, offered;
                if (Version.TryParse(mod.Version, out installed) && Version.TryParse(match.Groups[1].Value, out offered) && offered > installed)
                    notices.Add(mod.Name + "  " + mod.Version + " → " + offered);
            }
        }
        lines.Insert(2, notices.Count == 0 ? "\n未匹配到可确认的新版" : "\n可更新\n" + String.Join("\n", notices.Distinct()));
        return String.Join(Environment.NewLine, lines);
    }

    internal static string ResolveFolder(LocalMod mod)
    {
        if (!Directory.Exists(mod.Folder) || !ModScanner.Scan(mod.Folder).Mods.Any(m=>SameLocation(m,mod)))
            throw new IOException("原目录不存在或对应的模组已改变，请重新扫描。");
        return mod.Folder;
    }

    void Describe()
    {
        var row = mods.SelectedItem as ModRow;
        if (row == null) return;
        var m = row.Mod;
        Text("Details", (String.IsNullOrEmpty(row.Chinese) ? "" : row.Chinese+"  ·  ") + m.Name + "  ·  " + m.Id + "   ·   " + m.Folder + "\n" + m.Description +
            String.Concat(m.Dependencies.Select(d => "\n" + (d.Host ? "宿主" : d.Required ? "必需" : "可选") +
                "  " + d.Id + (d.Minimum == "" ? "" : " ≥ " + d.Minimum))));
    }

    async Task Create()
    {
        string name = Get<TextBox>("PackName").Text.Trim();
        var ids = rows.Where(m => m.Chosen).Select(m => m.Mod.Id).ToArray();
        Text("Status", ids.Length == 0 ? "正在创建空整合包…" : "正在复制模组和必需依赖…");
        await Task.Run(() => store.Create(name, ids));
        Get<TextBox>("PackName").Clear();
        await ShowMods(name);
        Text("Status", ids.Length == 0 ? "已创建空整合包「" + name + "」，可稍后添加模组。" : "已创建「" + name + "」，请核对模组列表。");
    }

    void CloseManager()
    {
        Visible("ManageLayer", false);
        Get<Grid>("Shell").IsEnabled = true;
        Text("Status", "就绪");
    }

    void RefreshSidebar(string selected)
    {
        updating = true;
        try
        {
            var names = store.Names();
            packs.ItemsSource = names;
            packs.SelectedItem = selected;
            Visible("NoPacks", names.Length == 0);
            Text("DefaultPack", "默认  ·  " + (store.Current() ?? "未设置"));
        Text("StartTarget", store.Current() == null ? "原版游戏（未设置默认整合包）" : "默认整合包  ·  " + store.Current());
        }
        finally { updating = false; }
    }

    void ShowPackMenu(ContextMenu menu)
    {
        menu.Style = (Style)Window.FindResource("PackPopup");
        var style = (Style)Window.FindResource("PackMenuEntry");
        foreach (MenuItem option in menu.Items)
        {
            option.ClearValue(Control.PaddingProperty);
            option.Style = style;
            foreach (MenuItem child in option.Items) child.Style = style;
        }
        menu.IsOpen = true;
    }

    void RowAction(object sender, RoutedEventArgs args)
    {
        var button = args.OriginalSource as Button;
        if (button == null || Busy) return;
        var name = button.DataContext as string;
        if (name == null) return;
        args.Handled = true;
        if ((string)button.Tag == "pin")
        {
            Run(async () => {
                bool pin = !store.Pinned(name);
                await Task.Run(() => store.Pin(name, pin));
                RefreshSidebar(pack);
                packs.ScrollIntoView(name);
                Text("Status", name + (pin ? " 已置顶" : " 已取消置顶"));
            });
            return;
        }
        if ((string)button.Tag == "delete")
        {
            Dialog("删除「" + name + "」？", "整合包和配置将移入回收站，可以恢复。", "移入回收站", async () => {
                await Task.Run(() => store.Archive(name));
                CloseDialog();
                if (name == pack) await ShowMods(null);
                else { RefreshSidebar(pack); if (pack == null) { await UpdateMembershipFilter(); FilterRows(); } }
                Text("Status", "「" + name + "」已移入回收站");
            });
            return;
        }
        var menu = new ContextMenu { PlacementTarget = button,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom, MinWidth = 144 };
        foreach (string label in new[] { "编辑模组", "重命名", "复制整合包", "设为默认", "分享整合包" })
        {
            var item = new MenuItem { Header = label, Padding = new Thickness(9,6,12,6) };
            item.Click += delegate {
                Run(async () => {
                    if (label == "分享整合包") { OpenShare(name); return; }
                    if (label == "设为默认")
                    {
                        await Task.Run(() => store.Switch(name));
                        RefreshSidebar(pack);
                        Text("Status", "默认整合包已保存。");
                        return;
                    }
                    await Manage(false, name);
                    if (label == "重命名" || label == "复制整合包")
                    {
                        bool rename = label == "重命名";
                        Visible("Apply", false);
                        if (label == "重命名")
                        {
                            var panel = Get<Border>("PackPanel");
                            panel.MaxWidth = 490;
                            panel.MaxHeight = 235;
                        }
                        Visible("Archive", false);
                        Visible("Rename", rename);
                        Visible("Duplicate", !rename);
                        Visible("Choices", !rename);
                        Text("ManageTitle", label + " · " + name);
                        Text("ManageHelp", rename ? "请输入新名称。" : "填写副本名称，可调整勾选的模组。");
                        var target = Get<TextBox>("Target");
                        if (!rename) target.Text = name + " 副本";
                        target.SelectAll();
                        await Window.Dispatcher.InvokeAsync(new Action(() => target.Focus()));
                    }
                });
            };
            menu.Items.Add(item);
        }
        button.ContextMenu = menu;
        ShowPackMenu(menu);
    }

    string managedName;
    string restoreToken;
    async Task Manage(bool trash, string requested = null)
    {
        Get<Border>("PackPanel").ClearValue(FrameworkElement.WidthProperty);
        Get<Border>("PackPanel").ClearValue(FrameworkElement.VerticalAlignmentProperty);
        managedName = requested ?? this.pack;
        string pack = managedName;
        var choices = Get<ListBox>("Choices");
        choices.Items.Clear();
        var target = Get<TextBox>("Target");
        target.Text = trash ? "" : pack;
        restoreToken = null;
        Visible("NameLine", !trash);
        Text("NameCaption", trash ? "恢复为" : "重命名整合包");
        Btn("Back").Content = trash ? "关闭" : "取消";
        Text("ManageError", "");
        Get<Border>("PackPanel").ClearValue(FrameworkElement.MaxWidthProperty);
        Get<Border>("PackPanel").ClearValue(FrameworkElement.MaxHeightProperty);
        Text("ManageTitle", trash ? "回收站" : "管理「" + pack + "」");
        Text("ManageHelp", trash ? "已移除的模组会恢复到原目录。整合包备份可改名恢复，模组旧版本会连同配置一起还原。" :
            "勾选要保留或加入的模组。保存选择会备份旧包。复制和重命名请填写新名称。");
        foreach (string button in new[] { "Archive", "Rename", "Duplicate", "Apply", "Choices" }) Visible(button, !trash);
        Visible("BinView", trash);
        Visible("Restore", false);
        if (trash)
        {
            Get<Border>("PackPanel").Width = 640;
            Get<Border>("PackPanel").VerticalAlignment = VerticalAlignment.Center;
            var rowsPanel = Get<StackPanel>("BinRows");
            rowsPanel.Children.Clear();
            var entries = await Task.Run(() => ReadBin());
            foreach (var entry in entries)
            {
                string key = entry.Key;
                var stamp = entry.Time;
                string when = stamp == DateTime.MinValue ? "时间未知" : stamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
                string title = entry.Title;
                var line = new DockPanel { Margin = new Thickness(10,5,0,5), Tag = key };
                var recover = new Button { Content = "恢复", Width = 62, Style = (Style)Window.FindResource("Primary"), Padding = new Thickness(4,6,4,6) };
                var purge = new Button { Content = "彻底删除", Width = 84, Margin = new Thickness(0,0,8,0), Padding = new Thickness(4,6,4,6),
                    Background = System.Windows.Media.Brushes.Firebrick, Foreground = System.Windows.Media.Brushes.White };
                recover.Click += delegate {
                    if (entry.Backup != null)
                    {
                        if (MessageBox.Show(Window,"恢复「"+title+"」及其配置？"+(entry.Removed==null?"当前版本将保留在回收站。":"恢复到原目录，不覆盖同名文件。")+"\n"+when+"\n"+key,
                            "恢复模组",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes)
                            Run(async () => {
                                await Task.Run(() => entry.Apply(false));
                                CloseManager();
                                await ShowMods(pack);
                                Text("Status","已恢复 "+title);
                            });
                        return;
                    }
                    restoreToken = key;
                    target.Text = title;
                    Visible("NameLine", true);
                    Visible("Restore", true);
                    Run(() => Change("Restore"));
                };
                purge.Click += delegate {
                    if (MessageBox.Show(Window, "永久删除「" + title + "」及此版本的配置？\n" + when + "\n删除后无法恢复。", "彻底删除", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes)
                        Run(async () => { await Task.Run(() => { if (entry.Backup == null) store.Purge(key); else entry.Apply(true); }); await Manage(true); });
                };
                foreach (FrameworkElement cell in new FrameworkElement[] { recover, purge, new TextBlock { Text = when, Width = 176, VerticalAlignment = VerticalAlignment.Center } })
                {
                    DockPanel.SetDock(cell,Dock.Right);
                    line.Children.Add(cell);
                }
                line.Children.Add(new TextBlock { Text = title, ToolTip = title + "\n" + key, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
                rowsPanel.Children.Add(line);
            }
            if (rowsPanel.Children.Count == 0) rowsPanel.Children.Add(new TextBlock { Text = "回收站为空", Margin = new Thickness(12) });
        }
        else
        {
            var entries = await Task.Run(() => store.Choices(pack));
            foreach (var mod in entries)
            {
                bool included = mod.Folder.StartsWith(store.ModsPath(pack) + "\\", StringComparison.OrdinalIgnoreCase);
                choices.Items.Add(new CheckBox { Tag = mod.Id, IsChecked = included,
                    Content = new ModRow { Mod = mod, Label = LabelFor(mod.Id) }.Title + "    " + mod.Version + "    ·    " + mod.Id + (included ? "    已在包内" : "") });
            }
        }
        Visible("ManageLayer", true);
        Get<Grid>("Shell").IsEnabled = false;
        Text("Status", "就绪");
    }

    async Task Change(string operation)
    {
        string name = managedName;
        string target = Get<TextBox>("Target").Text.Trim();
        string[] selected = Get<ListBox>("Choices").Items.Cast<CheckBox>().Where(c => c.IsChecked == true)
            .Select(c => (string)c.Tag).ToArray();
        string token = restoreToken;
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
