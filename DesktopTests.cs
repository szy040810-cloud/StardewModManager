using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

class DesktopTests
{
    static Manager ui;
    static string root;
    static int count;
    static bool live;
    static int result = 1;

    static void Assert(bool ok, string description)
    {
        if (!ok) throw new Exception(description + " / " + ui.Get<TextBlock>("Status").Text +
            " / " + ui.Get<TextBox>("Editor").Text.Substring(0, Math.Min(100, ui.Get<TextBox>("Editor").Text.Length)));
        Console.WriteLine("PASS " + description);
        count++;
    }

    static async Task WaitReady()
    {
        for (int i = 0; i < 600 && ui.Busy; i++) await Task.Delay(50);
        if (ui.Busy) throw new TimeoutException("Window busy");
        ui.Window.UpdateLayout();
    }

    static void Click(string name)
    {
        Button b = ui.Get<Button>(name);
        if (!b.IsEnabled || !b.IsVisible) throw new Exception("Unavailable: " + name);
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    static async Task Press(string name)
    {
        Click(name);
        await WaitReady();
    }

    static T Child<T>(DependencyObject parent) where T : DependencyObject
    {
        if (parent is T) return (T)parent;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var match = Child<T>(VisualTreeHelper.GetChild(parent, i));
            if (match != null) return match;
        }
        return null;
    }

    static void Snapshot(string name)
    {
        ui.Window.UpdateLayout();
        var surface = (FrameworkElement)ui.Window.Content;
        var bitmap = new RenderTargetBitmap((int)surface.ActualWidth, (int)surface.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(surface);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var file = File.Create(Path.Combine(root, name + ".png"))) encoder.Save(file);
    }

    static void Mock(string game)
    {
        Directory.CreateDirectory(Path.Combine(game, "Content"));
        Directory.CreateDirectory(Path.Combine(game, "smapi-internal"));
        foreach (string f in new[] { "Stardew Valley.exe", "Stardew Valley.dll", "StardewModdingAPI.dll" })
            File.WriteAllText(Path.Combine(game, f), "");
        File.Copy(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "FakeSmapi.exe"), Path.Combine(game, "StardewModdingAPI.exe"));
        foreach (string id in new[] { "Sample.Core", "Sample.Farm", "Sample.Fishing" })
        {
            string dir = Directory.CreateDirectory(Path.Combine(game, "Mods", id)).FullName;
            string deps = id == "Sample.Core" ? "" : ",'Dependencies':[{'UniqueID':'Sample.Core'}]";
            File.WriteAllText(Path.Combine(dir, "manifest.json"),
                ("{'Name':'" + id + "','Version':'1.0.0','Description':'模拟模组','Author':'Demo','UniqueID':'" + id + "'" + deps + "}").Replace('\'','"'));
            File.WriteAllText(Path.Combine(dir, "config.json"), "{\"speed\":0}");
        }
    }

    static async Task Pencil(ListBox list, string id)
    {
        var item = list.Items.Cast<ModRow>().Single(m => m.Mod.Id == id);
        list.ScrollIntoView(item);
        list.UpdateLayout();
        var pencil = Child<Button>(list.ItemContainerGenerator.ContainerFromItem(item));
        pencil.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitReady();
    }

    static async Task MakePack(string name, params string[] ids)
    {
        var list = ui.Get<ListBox>("Mods");
        foreach (string id in ids)
        {
            var row = list.Items.Cast<ModRow>().Single(r => r.Mod.Id == id);
            list.ScrollIntoView(row);
            list.UpdateLayout();
            var box = Child<CheckBox>(list.ItemContainerGenerator.ContainerFromItem(row));
            box.SetCurrentValue(CheckBox.IsCheckedProperty, true);
            await Task.Delay(60);
            Assert(row.Chosen, "checkbox " + id);
        }
        await Press("NewPack");
        ui.Get<TextBox>("PackName").Text = name;
        await Press("Create");
        Assert(ui.Get<TextBlock>("Heading").Text == name && list.Items.Count == 2, "create " + name);
    }

    static string ReadLog(string path)
    {
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var reader = new StreamReader(file)) return reader.ReadToEnd();
    }

    static async Task Exercise()
    {
        await WaitReady();
        await Press("Detect");
        var games = ui.Get<ComboBox>("Games");
        var list = ui.Get<ListBox>("Mods");
        Assert(games.Items.Count > 0, "locate game");
        if (live)
        {
            games.SelectedItem = games.Items.Cast<GameRow>().Single(g =>
                String.Equals(g.Path, @"D:\Steam\steamapps\common\Stardew Valley", StringComparison.OrdinalIgnoreCase));
            await WaitReady();
        }
        var game = ((GameRow)games.SelectedItem).Path;
        if (!live)
        {
            await ui.Manual(game);
            Assert(list.Items.Count == 3 && games.Items.Count == 1, "manual path validation");
            bool invalid = false;
            try { await ui.Manual(root); }
            catch (InvalidDataException) { invalid = true; }
            Assert(invalid && list.Items.Count == 3, "reject incomplete manual selection");
        }
        await Press("Remember");
        Assert(File.ReadAllText(Path.Combine(root, "game.txt")) == game, "isolated path cache");
        await Press("Refresh");
        Assert(list.Items.Count == (live ? 12 : 3), "library count " + list.Items.Count);
        if (!live)
        {
            list.SelectedItem = list.Items.Cast<ModRow>().Single(m => m.Mod.Id == "Sample.Core");
            await Pencil(list, "Sample.Core");
            Assert(Child<TextBlock>(ui.Get<StackPanel>("Membership")).Text.Contains("尚未"), "no membership");
            ui.Get<TextBox>("Alias").Text = "核心框架";
            ui.Get<ComboBox>("Category").Text = "基础，框架，基础";
            await Press("AddTag");
            Assert(ui.Get<WrapPanel>("Chips").Children.Count == 2, "deduplicate tags");
            await Press("SaveLabels");
            Assert(Manager.ReadLabels(Path.Combine(root, "labels.json"))["sample.core"][0] == "核心框架", "alias persisted");
            ui.Get<ComboBox>("Filter").SelectedIndex = 2;
            Assert(list.Items.Count == 1, "category filter");
            ui.Get<TextBox>("Query").Text = "Sample.Core";
            Assert(list.Items.Count == 1 && ((ModRow)list.Items[0]).Title.Contains("核心框架"), "original name still searchable");
            ui.Get<TextBox>("Query").Clear();
            ui.Get<ComboBox>("Filter").SelectedIndex = 0;
        }
        if (!live)
        {
            var batch = list.Items.Cast<ModRow>().ToArray();
            list.SelectedItem = batch[0];
            batch[0].Mod.Sources = new string[0];
            await ui.Upgrade();
            Assert(ui.Get<Button>("LocalZip").IsEnabled && !ui.Get<Button>("WebZip").IsEnabled && !ui.Get<Button>("AutoZip").IsEnabled,"upgrade manual only");
            await Press("CloseUpgrade");
            batch[0].Mod.Sources = new[] { "Nexus:1" };
            await ui.Upgrade();
            Assert(ui.Get<Button>("WebZip").IsEnabled && !ui.Get<Button>("AutoZip").IsEnabled,"upgrade web without key");
            await Press("CloseUpgrade");
            batch[1].Mod.Sources = new[] { "Nexus:2" };
            int calls = 0;
            batch[1].Result = "有可用更新";
            ui.SimulatedCheck = m => {
                calls++;
                var stop = ui.Get<Button>("Cancel");
                if (stop.IsEnabled) stop.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
                return "无法确认";
            };
            await Press("Batch");
            await Press("Accept");
            Assert(calls == 1 && batch[0].Result == "无法确认" && batch[1].Result == "有可用更新" &&
                ui.Get<TextBox>("Editor").Text.Contains("未检查 1") && ui.Get<TextBox>("Editor").Text.Contains("可更新 0"), "stop excludes previous results");
            await Press("Cancel");
            calls = 0;
            ui.SimulatedCheck = m => {
                if (++calls == 1) throw new IOException("offline");
                return "有可用更新";
            };
            ui.Get<TextBox>("Query").Text = batch[0].Mod.Id;
            await Press("Batch");
            Assert(!ui.Get<TextBox>("Editor").Text.Contains(batch[1].Mod.Id) && calls == 0, "batch respects filter before consent");
            await Press("Cancel");
            ui.Get<TextBox>("Query").Clear();
            await Press("Batch");
            await Press("Accept");
            Assert(calls == 2 && batch[0].Result == "无法确认" && batch[1].Result == "有可用更新" &&
                batch[2].Result == null, "batch skips missing sources and survives failure");
            await Press("Cancel");
        }
        if (!live)
        {
            var only = ui.Get<CheckBox>("OnlyUpdates");
            only.IsChecked = true;
            only.RaiseEvent(new System.Windows.RoutedEventArgs(CheckBox.ClickEvent));
            Assert(list.Items.Count == 1 && ((ModRow)list.SelectedItem).Result == "有可用更新", "filter updates");
            ui.Get<TextBox>("Query").Text = "no-match-xyz";
            Assert(list.Items.Count == 0, "combine search and updates");
            ui.Get<TextBox>("Query").Clear();
            only.IsChecked = false;
            only.RaiseEvent(new System.Windows.RoutedEventArgs(CheckBox.ClickEvent));
        }
        if (!live)
        {
            ui.MockNexus = (url,key) => {
                if (key != "mock") throw new IOException();
                if (url.EndsWith("/users/validate.json")) return "{\"name\":\"MockUser\"}";
                if (url.EndsWith("/games/stardewvalley/mods/1063.json")) return "{\"version\":\"2.7.0\"}";
                throw new IOException();
            };
            await ui.BindNexus("mock");
            list.SelectedItem = list.Items.Cast<ModRow>().First(r => r.Mod.Sources.Length > 0);
            await ui.Upgrade();
            Assert(ui.Get<Button>("AutoZip").IsEnabled && ui.Get<Button>("WebZip").IsEnabled && ui.Get<Button>("LocalZip").IsEnabled,"upgrade three choices");
            await Press("CloseUpgrade");
            string credential = Path.Combine(root,"nexus.dat");
            Assert(!System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(credential)).Contains("mock"),"Nexus protected key");
            var restarted = new Manager(root,game);
            restarted.MockNexus = ui.MockNexus;
            Assert(restarted.Release("Nexus:1063") == "2.7.0" && restarted.Get<Button>("Account").Content.ToString().Contains("MockUser"),"Nexus restored after restart");
            restarted.Window.Close();
            Assert(ui.Release("Nexus:1063") == "2.7.0" && ui.Get<Button>("Account").Content.ToString().Contains("MockUser"), "Nexus account and Automate");
            await Press("Account");
            bool blocked = false;
            try { ui.Release("Nexus:1063"); } catch (InvalidOperationException) { blocked = true; }
            Assert(blocked && !File.Exists(credential), "Nexus logout clears saved key");
        }
        if (!live)
        {
            MultiZipTests();
            string sandbox=Directory.CreateDirectory(Path.Combine(root,"upgrade-test")).FullName;
            string old=Directory.CreateDirectory(Path.Combine(sandbox,"Old")).FullName;
            string fresh=Directory.CreateDirectory(Path.Combine(sandbox,"New")).FullName;
            string manifest="{\"Name\":\"Demo\",\"UniqueID\":\"Sample.Update\",\"Author\":\"Test\",\"Version\":\"1.0.0\",\"Description\":\"test\",\"EntryDll\":\"Demo.dll\"}";
            File.WriteAllText(Path.Combine(old,"manifest.json"),manifest);
            File.WriteAllText(Path.Combine(old,"config.json"),"custom");
            File.WriteAllText(Path.Combine(fresh,"manifest.json"),manifest.Replace("1.0.0","2.0.0"));
            string zip=Path.Combine(sandbox,"update.zip");
            System.IO.Compression.ZipFile.CreateFromDirectory(fresh,zip,System.IO.Compression.CompressionLevel.Fastest,true);
            var beforeUpgrade=ModScanner.Scan(old).Mods.Single();
            bool rejected = false;
            try { Manager.InstallZip(beforeUpgrade,zip,v=>true); }
            catch (InvalidDataException ex) { rejected=ex.Message.Contains("Demo.dll"); }
            Assert(rejected && ModScanner.Scan(old).Mods.Single().Version=="1.0.0" &&
                File.ReadAllText(Path.Combine(old,"config.json"))=="custom","missing DLL preserves original");
            File.WriteAllText(Path.Combine(fresh,"Demo.dll"),"mock");
            Directory.CreateDirectory(Path.Combine(fresh,"i18n"));
            File.WriteAllText(Path.Combine(fresh,"i18n","zh.json"),"{\"key\":\"新版自带中文\"}");
            zip=Path.Combine(sandbox,"complete.zip");
            System.IO.Compression.ZipFile.CreateFromDirectory(fresh,zip,System.IO.Compression.CompressionLevel.Fastest,true);
            Assert(Manager.InstallZip(beforeUpgrade,zip,v=>false)==null && Directory.Exists(old),"cancel upgrade");
            bool rolledBack=false;
            try { Manager.InstallZip(beforeUpgrade,zip,v=>true,(a,b)=>{ throw new IOException("locked"); }); }
            catch (IOException) { rolledBack=File.Exists(Path.Combine(old,"config.json")); }
            Assert(rolledBack,"restore after failed replacement");
            Manager.ApplyTranslations(new[]{Patch(beforeUpgrade,"测试")});
            string saved=Manager.InstallZip(beforeUpgrade,zip,v=>true);
            var nextMod=ModScanner.Scan(old).Mods.Single();
            Assert(Manager.ZhStatus(nextMod)=="汉化待核对" && File.ReadAllText(ZhPath(nextMod)).Contains("测试"),"zh single mod upgrade");
            Assert(ModScanner.Scan(old).Mods.Single().Version=="2.0.0" && File.ReadAllText(Path.Combine(old,"config.json"))=="custom" && ModScanner.Scan(saved).Mods.Single().Version=="1.0.0","upgrade backup config");
            Manager.ApplyTranslations(new[]{Patch(nextMod,"测试")},true);
            Assert(File.ReadAllText(ZhPath(nextMod)).Contains("新版自带中文"),"zh uninstall restores new native translation");
            string legacyPath = Path.Combine(sandbox,".smm-backup-"+Guid.NewGuid().ToString("N"));
            Directory.Move(saved,legacyPath);
            Directory.Move(fresh,Path.Combine(sandbox,".fixture"));
            var prior = Manager.ModBackups(sandbox,"测试").Single();
            Assert(prior.Time == DateTime.MinValue && ModScanner.Scan(sandbox).Skipped.Single().EndsWith(".fixture"),"legacy backup excluded from skipped");
            File.WriteAllText(Path.Combine(old,"config.json"),"after");
            prior.Apply(false);
            var newer = Manager.ModBackups(sandbox,"测试").Single();
            Assert(newer.Time != DateTime.MinValue && newer.Backup.Version=="2.0.0" && File.ReadAllText(Path.Combine(old,"config.json"))=="custom","backup rollback and timestamp");
            newer.Apply(false);
            Manager.ModBackups(sandbox,"测试").Single().Apply(true);
            Assert(!Manager.ModBackups(sandbox,"测试").Any() && File.ReadAllText(Path.Combine(old,"config.json"))=="after","backup undo and purge");
            Directory.Move(Path.Combine(sandbox,".fixture"),fresh);
        }
        if (!live)
        {
            File.Copy(Path.Combine(game,"StardewModdingAPI.exe"), Path.Combine(game,"Stardew Valley.exe"),true);
            await Press("StartGame");
            await Press("Accept");
            Assert(File.Exists(Path.Combine(game,"vanilla.txt")), "vanilla launch without arguments");

        }
        if (!live)
        {
            var sample = new ModScanner();
            var first = ((ModRow)list.Items[0]).Mod;
            sample.Mods.Add(first);
            sample.Mods.Add(new LocalMod { Id = first.Id });
            sample.Duplicates.Add(first.Id);
            sample.MissingMods.Add(first);
            sample.Missing.Add("missing");
            sample.Errors.Add("invalid manifest");
            sample.Skipped.Add(".hidden");
            ui.SetSummary(sample);
            Action<int> clickStat = i => ui.Get<TextBlock>("Summary").Inlines.OfType<System.Windows.Documents.Hyperlink>().ElementAt(i)
                .RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Documents.Hyperlink.ClickEvent));
            clickStat(1);
            Assert(list.Items.Count == 1 && ((ModRow)list.Items[0]).Mod == first, "summary duplicate");
            clickStat(2);
            Assert(list.Items.Count == 1, "summary dependencies");
            clickStat(3);
            Assert(ui.Get<TextBox>("ScanIssues").Text.Contains("invalid manifest"), "summary errors");
            clickStat(4);
            Assert(ui.Get<TextBox>("ScanIssues").Text.Contains(".hidden"), "summary skipped");
            clickStat(0);
            Assert(list.Items.Count == 3, "summary reset");
            await Press("Refresh");
        }
        if (!live)
        {
            var update = ui.Get<Button>("AppUpdate");
            await ui.CheckAppVersion(false, () => Manager.DisplayAppVersion);
            Assert(update.Content.ToString()=="检查更新","app current version");
            await ui.CheckAppVersion(false, () => { throw new IOException(); });
            Assert(update.IsEnabled && update.Content.ToString()=="检查更新","app offline retry");
            await ui.CheckAppVersion(true, () => "v99.1");
            Assert(update.Content.ToString()=="下载新版 v99.1","app newer release");
            await ui.CheckAppVersion(false, () => Manager.DisplayAppVersion);
            ui.ShowFailure(new IOException("mock private detail"));
            Assert(ui.Get<Button>("Feedback").IsVisible && ui.Get<Button>("DismissError").IsVisible,"error modal buttons");
            await Press("DismissError");
            Assert(!ui.Get<Button>("Feedback").IsVisible && ui.Get<Grid>("Shell").IsEnabled,"error close restores shell");
            string feedback=Uri.UnescapeDataString(Manager.FeedbackUrl("IOException"));
            Assert(feedback.Contains("/issues/new?") && feedback.Contains(Manager.DisplayAppVersion) && feedback.Contains("复现步骤"),"feedback template");
        }
        Snapshot("library");
        Assert(ui.Get<Button>("ImportMods").IsVisible, "import available in library");
        string name = live ? "桌面验证" : "模拟 休闲";
        string id = live ? "spacechase0.GenericModConfigMenu" : "Sample.Core";
        if (live) await MakePack(name, "SMAPI.ConsoleCommands", id);
        else await MakePack(name, "Sample.Farm");
        await Press("Switch");
        Assert(ui.Get<TextBlock>("DefaultPack").Text.Contains(name), "default selection");
        if (!live) Assert(list.Items.Cast<ModRow>().Any(m => m.Title.Contains("核心框架")), "shared alias in pack");
        Snapshot("pack");
        list.SelectedItem = list.Items.Cast<ModRow>().Single(r => r.Mod.Id == id);
        await Press("Edit");
        var editor = ui.Get<TextBox>("Editor");
        string original = editor.Text;
        string config = live ? original.Replace("120", "121") : "{\r\n  \"speed\": 1\r\n}";
        Assert(config != original, "read existing config");
        editor.Text = "{";
        await Press("Accept");
        Assert(editor.IsVisible && ui.Get<TextBlock>("Warning").Text.Length > 0, "reject invalid config");
            await Press("DismissError");
        editor.Text = config;
        await Press("Accept");
        Assert(!editor.IsVisible, "save config");
        await Press("Edit");
        Assert(editor.Text == config, "reopen saved config");
        Snapshot("editor");
        await Press("Cancel");
        if (!live)
        {
            await Press("Edit");
            string file = Path.Combine(((ModRow)list.SelectedItem).Mod.Folder, "config.json");
            File.WriteAllText(file, "{\"speed\":8}");
            editor.Text = "{\"speed\":9}";
            await Press("Accept");
            Assert(editor.IsVisible && ui.Get<TextBlock>("Warning").Text.Contains("外部") &&
                File.ReadAllText(file).Contains(":8"), "external edit protected");
            await Press("DismissError");
            await Press("Cancel");
            await Press("Library");
            var toggle = ui.Get<CheckBox>("Unassigned");
            toggle.IsChecked = true;
            Assert(list.Items.Count == 1 && ((ModRow)list.Items[0]).Mod.Id == "Sample.Fishing", "unassigned excludes required dependencies");
            ui.Get<TextBox>("Query").Text = "Sample.Core";
            Assert(list.Items.Count == 0, "unassigned intersects search");
            ui.Get<TextBox>("Query").Clear();
            toggle.IsChecked = false;
            await MakePack("模拟 联机", "Sample.Fishing");
            await Pencil(list, "Sample.Fishing");
            await Press("EditOwners");
            var ownerList = ui.Get<StackPanel>("OwnerItems");
            var first = ownerList.Children.Cast<CheckBox>().Single(b => (string)b.Tag == name);
            Assert(first.IsChecked == false && ownerList.Children.Cast<CheckBox>().Count(b => b.IsChecked == true) == 1, "membership checkmarks");
            first.IsChecked = true;
            Assert(ownerList.IsVisible && !ui.Get<StackPanel>("Membership").IsVisible, "inline membership editing");
            await Press("EditOwners");
            Assert(!ownerList.IsVisible && ui.Get<StackPanel>("Membership").Children.OfType<DockPanel>().Select(d => (string)d.Tag).ToArray().Contains(name), "collapse retains changes");
            await Press("SaveLabels");
            await Pencil(list, "Sample.Fishing");
            Assert(ownerList.Children.Cast<CheckBox>().All(b => b.IsChecked == true), "membership added and reloaded");
            ownerList.Children.Cast<CheckBox>().Single(b => (string)b.Tag == name).IsChecked = false;
            await Press("SaveLabels");
            await Pencil(list, "Sample.Fishing");
            Assert(!ui.Get<StackPanel>("Membership").Children.OfType<DockPanel>().Select(d => (string)d.Tag).ToArray().Contains(name), "membership removed");
            await Press("DismissLabels");
            await Pencil(list, id);
            var membership = ui.Get<StackPanel>("Membership").Children.OfType<DockPanel>().Select(d => (string)d.Tag).ToArray();
            Assert(membership.Contains(name) && membership.Contains("模拟 联机"), "both owning packs");
            await Press("EditOwners");
            var required = ownerList.Children.Cast<CheckBox>().Single(b => (string)b.Tag == name);
            required.IsChecked = false;
            Assert(!ui.Get<Button>("SaveLabels").IsEnabled && ui.Get<TextBlock>("OwnerWarning").Text.Contains("Sample.Farm"), "dependent identified before save");
            required.IsChecked = true;
            Assert(ui.Get<Button>("SaveLabels").IsEnabled, "undo restores save");
            await Press("EditOwners");
            Snapshot("tags");
            var chips = ui.Get<WrapPanel>("Chips");
            ((Button)chips.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Press("SaveLabels");
            Assert(Manager.ReadLabels(Path.Combine(root, "labels.json"))[id].SequenceEqual(new[] {"核心框架", "框架"}), "remove single tag");
            list.SelectedItem = list.Items.Cast<ModRow>().Single(r => r.Mod.Id == id);
            await Press("Edit");
            Assert(editor.Text.Contains(":0"), "second pack isolated");
            await Press("Cancel");
            ui.Get<ListBox>("Packs").SelectedItem = name;
            await WaitReady();
            Assert(ui.Get<TextBlock>("Heading").Text == name, "return to first pack");
            await Press("Manage");
            var choices = ui.Get<ListBox>("Choices");
            Func<string,CheckBox> pick = key => choices.Items.Cast<CheckBox>().Single(c => (string)c.Tag == key);
            Assert(pick("Sample.Core").IsChecked == true && pick("Sample.Farm").IsChecked == true, "preselect existing mods");
            Snapshot("manage");
            pick("Sample.Core").IsChecked = false;
            await Press("Apply");
            Assert(ui.Get<TextBlock>("ManageError").Text.Contains("前置"), "required removal blocked");
            await Press("DismissError");
            pick("Sample.Core").IsChecked = true;
            pick("Sample.Farm").IsChecked = false;
            pick("Sample.Fishing").IsChecked = true;
            await Press("Apply");
            var core = list.Items.Cast<ModRow>().Single(r => r.Mod.Id == id);
            var preserved = Path.Combine(core.Mod.Folder, "config.json");
            Assert(list.Items.Count == 2 && list.Items.Cast<ModRow>().Any(r => r.Mod.Id == "Sample.Fishing")
                && File.ReadAllText(preserved).Contains(":8"), "replace mods with retained config");
            await Press("Manage");
            var target = ui.Get<TextBox>("Target");
            target.Text = "副本";
            await Press("Duplicate");
            Assert(ui.Get<TextBlock>("Heading").Text == "副本", "copy selected pack");
            var clone = list.Items.Cast<ModRow>().Single(r => r.Mod.Id == id);
            File.WriteAllText(Path.Combine(clone.Mod.Folder, "config.json"), "{}");
            Assert(File.ReadAllText(preserved).Contains(":8"), "copy independent");
            await Press("Switch");
            await Press("Manage");
            target.Text = "改名";
            await Press("Rename");
            Assert(ui.Get<TextBlock>("DefaultPack").Text.Contains("改名"), "rename default");
            await Press("Manage");
            await Press("Archive");
            Assert(!ui.Get<ListBox>("Packs").Items.Contains("改名") &&
                ui.Get<TextBlock>("DefaultPack").Text.Contains("未设置"), "archive clears default");
            await Press("Trash");
            var deleted = ui.Get<StackPanel>("BinRows").Children;
            Assert(deleted.Count == 4, "backup and removed pack available");
            var conflict = deleted.Cast<DockPanel>().First(i => ((string)i.Tag).Substring(40) == name);
            ((Button)conflict.Children[0]).RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
            await WaitReady();
            Assert(ui.Get<TextBlock>("ManageError").Text.Contains("占用"), "restore collision blocked");
            await Press("DismissError");
            target.Text = "已恢复";
            await Press("Restore");
            Assert(ui.Get<TextBlock>("Heading").Text == "已恢复", "restore as new name");
            ui.Get<ListBox>("Packs").SelectedItem = name;
            await WaitReady();
            var sidebar = ui.Get<ListBox>("Packs");
            var other = "模拟 联机";
            sidebar.ScrollIntoView(other);
            sidebar.UpdateLayout();
            var otherRow = (ListBoxItem)sidebar.ItemContainerGenerator.ContainerFromItem(other);
            var tools = (Button)((StackPanel)Child<Button>(otherRow).Parent).Children[2];
            tools.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitReady();
            Assert((string)sidebar.Items[0] == other && (string)sidebar.SelectedItem == name, "pin other row without switching");
            sidebar.UpdateLayout();
            otherRow = (ListBoxItem)sidebar.ItemContainerGenerator.ContainerFromItem(other);
            var actions = (StackPanel)Child<Button>(otherRow).Parent;
            var more = (Button)actions.Children[1];
            more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var menu = more.ContextMenu;
            menu.IsOpen = false;
            ((MenuItem)menu.Items[1]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await WaitReady();
            Assert(target.Text == other && (string)sidebar.SelectedItem == name, "rename targets unselected row");
            await Press("Back");
            ((Button)actions.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Press("Accept");
            Assert(!sidebar.Items.Contains(other) && (string)sidebar.SelectedItem == name, "delete targets unselected row");
        }
        await Press("Launch");
        Assert(ui.Get<System.Windows.Controls.Grid>("Shade").IsVisible, "launch needs confirmation");
        await Press("Cancel");
        await Press("Launch");
        Click("Accept");
        if (live)
        {
            Assert(ui.LastPid > 0, "started real SMAPI");
            Console.WriteLine("PID " + ui.LastPid);
            using (var p = Process.GetProcessById(ui.LastPid))
            {
                var log = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "StardewValley", "ErrorLogs", "SMAPI-latest.txt");
                for (int i = 0; i < 90; ++i)
                {
                    await Task.Delay(1000);
                    if (p.HasExited) throw new Exception("SMAPI exited before title");
                    if (!File.Exists(log)) continue;
                    string text; try { text = ReadLog(log); } catch (IOException) { continue; }
                    if (text.Contains(Path.GetFileName(root)) && text.Contains(@"桌面验证\Mods") && text.Contains("titleScreenGameMode")) break;
                }
                await Task.Delay(3500);
                p.Refresh();
                string record = ReadLog(log);
                File.WriteAllText(Path.Combine(root, "launch.txt"), record);
                if (!record.Contains("titleScreenGameMode") || !record.Contains(@"桌面验证\Mods"))
                    throw new Exception("Check title manually");
                if (!p.CloseMainWindow()) throw new Exception("Close request failed");
                await WaitReady();
                Assert(record.Contains("Using custom --mods-path") && record.Contains("Loaded 2 mods:") &&
                    record.Contains("ID: SMAPI.ConsoleCommands,") && record.Contains("ID: spacechase0.GenericModConfigMenu,") &&
                    record.Contains("Mods loaded and ready!") && !record.Contains(" ERROR "), "actual SMAPI list and title screen");
            }
        }
        else
        {
            await WaitReady();
            Assert(File.ReadAllLines(Path.Combine(game, "received.txt"))[2].EndsWith(name + @"\Mods"), "fake SMAPI path");
        }
        Assert(ui.Get<TextBlock>("Status").Text.Contains("退出码 0"), "game exit and UI restored");
        if (!live)
        {
            await Press("Library");
            await ZhUiTests(list);
            string sourceZip = Path.Combine(root,"upgrade-test","complete.zip");
            await ui.ImportArchives(new[] { sourceZip });
            Assert(((ModRow)list.Items[0]).IsNew && ui.Get<System.Windows.Controls.Grid>("LabelLayer").IsVisible, "single import opens editor");
            await Press("DismissLabels");
            string otherZip = Path.Combine(root,"more.zip");
            string freshDir = Path.Combine(root,"upgrade-test","New");
            string manifestPath = Path.Combine(freshDir,"manifest.json");
            File.WriteAllText(manifestPath,File.ReadAllText(manifestPath).Replace("Sample.Update","Sample.More"));
            System.IO.Compression.ZipFile.CreateFromDirectory(freshDir,otherZip);
            await ui.ImportArchives(new[] { sourceZip,otherZip });
            Assert(((ModRow)list.Items[0]).Mod.Id=="Sample.More" && !ui.Get<System.Windows.Controls.Grid>("LabelLayer").IsVisible &&
                ui.Get<TextBox>("Editor").Text.Contains("已存在"), "batch import skips duplicate and pins new rows");
            await Press("Cancel");
            var priorRow = list.Items.Cast<ModRow>().Single(r=>r.Mod.Id=="Sample.Update");
            string changedDir=Directory.CreateDirectory(Path.Combine(root,"renamed-upgrade")).FullName;
            File.Copy(Path.Combine(freshDir,"Demo.dll"),Path.Combine(changedDir,"Demo.dll"));
            File.WriteAllText(Path.Combine(changedDir,"manifest.json"),File.ReadAllText(manifestPath).Replace("Sample.More","Sample.Update").Replace("2.0.0","3.0.0"));
            string changedZip=Path.Combine(root,"renamed-upgrade.zip");
            System.IO.Compression.ZipFile.CreateFromDirectory(changedDir,changedZip,System.IO.Compression.CompressionLevel.Fastest,true);
            Manager.InstallZip(priorRow.Mod,changedZip,v=>true);
            ui.Get<CheckBox>("OnlyUpdates").IsChecked=true;
            await ui.RefreshUpdatedMod(priorRow.Mod);
            var afterRow=(ModRow)list.SelectedItem;
            Assert(afterRow.Mod.Id=="Sample.Update" && afterRow.Mod.Version=="3.0.0" &&
                Manager.ResolveFolder(afterRow.Mod)==priorRow.Mod.Folder &&
                ui.Get<TextBlock>("Details").Text.Contains(priorRow.Mod.Folder),"folder selected after filtered update");
            var isolated = new PackStore(Path.Combine(game,"Mods"),Path.Combine(root,"folder-launch-test"));
            isolated.Create("FolderTest",new[]{"Sample.Update"});
            var packCopy=isolated.Inspect("FolderTest").Mods.Single();
            string cfg=Path.Combine(packCopy.Folder,"config.json");
            File.WriteAllText(cfg,"{\"value\":42}");
            File.WriteAllText(Path.Combine(changedDir,"manifest.json"),File.ReadAllText(Path.Combine(changedDir,"manifest.json")).Replace("3.0.0","4.0.0"));
            string packZip=Path.Combine(root,"pack-update.zip");
            System.IO.Compression.ZipFile.CreateFromDirectory(changedDir,packZip,System.IO.Compression.CompressionLevel.Fastest,true);
            Manager.InstallZip(packCopy,packZip,v=>true);
            var reloaded=isolated.Inspect("FolderTest").Mods.Single();
            Assert(Manager.ResolveFolder(reloaded)==packCopy.Folder && reloaded.Version=="4.0.0" &&
                isolated.ConfigPath("FolderTest","Sample.Update")==cfg && File.ReadAllText(cfg)=="{\"value\":42}" &&
                isolated.Library().Mods.Single(m=>m.Id=="Sample.Update").Version=="3.0.0","folder pack config stays isolated");
            using (var proc=GameLauncher.Start(isolated,"FolderTest"))
            {
                Assert(proc.WaitForExit(10000) && proc.ExitCode==0 &&
                    File.ReadAllLines(Path.Combine(game,"received.txt"))[2]==isolated.ModsPath("FolderTest"),"folder launch after upgrade");
            }
            string sharedCode = ui.EncodePack(name);
            var decoded = Manager.DecodePack(sharedCode);
            Assert(decoded.Mods.Any(m=>m.Id=="Sample.Core") && sharedCode.StartsWith("SMM1-"),"share roundtrip");
            bool badCode=false;
            try { Manager.DecodePack("SMM1-???"); } catch (InvalidDataException) { badCode=true; }
            Assert(badCode,"share malformed");
            bool wrongId=false;
            try { ui.InstallShared(decoded.Mods.First(),sourceZip); } catch (InvalidDataException) { wrongId=true; }
            Assert(wrongId,"share wrong archive blocked");
            var sharedCore=decoded.Mods.First(m=>m.Id=="Sample.Core");
            sharedCore.Tags=new[]{"来自分享"};
            sharedCore.Alias="外部备注";
            await Press("ImportPack");
            ui.Get<TextBox>("ShareCode").Text=Manager.EncodeData(decoded);
            await Press("SharePreview");
            Assert(ui.Get<Button>("ShareFinish").IsEnabled,"share ready");
            ui.Get<TextBox>("ShareName").Text="收到的整合包";
            await Press("ShareFinish");
            var meta = Manager.ReadLabels(Path.Combine(root,"labels.json"))["Sample.Core"];
            Assert(ui.Get<TextBlock>("Heading").Text=="收到的整合包" && meta.Contains("来自分享") && meta[0]!="外部备注","share merge labels and keep alias");
            await Press("ImportPack");
            sharedCore.Id="Missing.Mod";
            sharedCore.Nexus="1063";
            ui.Get<TextBox>("ShareCode").Text=Manager.EncodeData(decoded);
            await Press("SharePreview");
            Assert(!ui.Get<Button>("ShareFinish").IsEnabled && ui.Get<Button>("ShareAuto").IsVisible,"share missing gated");
            await Press("ShareClose");
            bool premium=false;
            ui.MockNexus=(url,key)=>premium ? "{\"name\":\"Mock\",\"is_premium\":true}" : "{\"name\":\"Mock\",\"is_premium\":false}";
            await ui.BindNexus("mock");
            int downloaded=0;
            ui.MockShareDownload=(number,version)=>{
                downloaded++;
                string demo=Path.Combine(root,"share-file.zip");
                File.WriteAllText(manifestPath,File.ReadAllText(manifestPath).Replace("Sample.More","Missing.Mod"));
                System.IO.Compression.ZipFile.CreateFromDirectory(freshDir,demo);
                return demo;
            };
            await Press("ImportPack");
            ui.Get<TextBox>("ShareCode").Text=Manager.EncodeData(decoded);
            await Press("SharePreview");
            await Press("ShareAuto");
            Assert(downloaded==0 && ui.Get<TextBlock>("ShareHint").Text.Contains("普通账号"),"share free manual route");
            premium=true;
            await Press("ShareAuto");
            Assert(downloaded==1 && ui.Get<Button>("ShareFinish").IsEnabled,"share premium fills missing");
            await Press("ShareClose");
            await Press("Account");
            await BulkTests(list,game);
            await EmptyPackTests(list,game);
            await RealTranslationTest(list);
        }
    }

    static async Task EmptyPackTests(ListBox list,string game)
    {
        var store=new PackStore(Path.Combine(game,"Mods"),Path.Combine(root,"Modpacks"));
        var sidebar=ui.Get<ListBox>("Packs");
        string previous=store.Current();
        await Press("Library");
        await Press("NewPack");
        ui.Get<TextBox>("PackName").Text="待添加";
        await Press("Create");
        Assert(list.Items.Count==0 && ui.Get<Button>("FillPack").IsVisible &&
            !ui.Get<Button>("Upgrade").IsEnabled && !ui.Get<Button>("Edit").IsEnabled &&
            (string)sidebar.SelectedItem=="待添加" && store.Current()==previous,"empty pack creation without changing default");
        Snapshot("empty-pack");
        await Press("Library");
        sidebar.SelectedItem="待添加";
        await WaitReady();
        Assert(ui.Get<StackPanel>("EmptyPack").IsVisible && ui.EncodePack("待添加")==null,"empty pack reopens and has no share code");
        await Press("Launch");
        Assert(ui.Get<TextBox>("Editor").Text.Contains("此包为空"),"empty pack launch notice");
        await Press("Accept");
        Assert(File.ReadAllLines(Path.Combine(game,"received.txt"))[2]==store.ModsPath("待添加"),"empty pack passes own directory to fake SMAPI");
        await Press("FillPack");
        var choices=ui.Get<ListBox>("Choices").Items.Cast<CheckBox>();
        choices.Single(c=>(string)c.Tag=="Sample.Farm").IsChecked=true;
        await Press("Apply");
        Assert(list.Items.Count==2 && store.Inspect("待添加").Mods.Any(m=>m.Id=="Sample.Core") &&
            !ui.Get<StackPanel>("EmptyPack").IsVisible && ui.Get<Button>("Edit").IsEnabled &&
            ui.EncodePack("待添加").StartsWith("SMM1-"),"empty pack filled from manager with required dependency");
        await Press("NewPack");
        ui.Get<TextBox>("PackName").Text="稍后批量添加";
        await Press("Create");
        await Press("Library");
        await Press("BulkManage");
        await Press("BulkNone");
        ui.Get<StackPanel>("BulkItems").Children.Cast<CheckBox>().Single(c=>((LocalMod)c.Tag).Id=="Sample.Fishing").IsChecked=true;
        await Press("BulkAdd");
        ui.Get<ComboBox>("BulkDestination").SelectedItem="稍后批量添加";
        await Press("BulkConfirm");
        Assert(store.Inspect("稍后批量添加").Mods.Count==2,"empty pack accepts batch additions");
        string blank=Path.Combine(root,"BlankGame");
        Mock(blank);
        Directory.Move(Path.Combine(blank,"Mods"),Path.Combine(blank,"Unused"));
        Directory.CreateDirectory(Path.Combine(blank,"Mods"));
        await ui.Manual(blank);
        await Press("NewPack");
        ui.Get<TextBox>("PackName").Text="从零开始";
        await Press("Create");
        Assert(ui.Get<StackPanel>("EmptyPack").IsVisible && (string)ui.Get<Button>("FillPack").Content=="前往本地模组库",
            "empty library allows empty creation");
        await Press("FillPack");
        Assert(ui.Get<Button>("ImportMods").IsVisible && !ui.Get<StackPanel>("EmptyPack").IsVisible,"empty library import link");
        await ui.Manual(game);
    }

    static async Task BulkTests(ListBox list,string game)
    {
        string lib=Path.Combine(game,"Mods");
        var store=new PackStore(lib,Path.Combine(root,"Modpacks"));
        string labelPath=Path.Combine(root,"labels.json");
        await Press("Library");
        var core=list.Items.Cast<ModRow>().Single(m=>m.Mod.Id=="Sample.Core").Mod;
        var selected=list.Items.Cast<ModRow>().Where(r=>r.Mod.Id=="Sample.More" || r.Mod.Id=="Sample.Update").Select(r=>r.Mod).ToArray();
        Assert(selected.Length==2,"bulk sample targets");
        var plan=Manager.PlanRemoval(lib,selected);
        int moves=0;
        try { Manager.MoveToBin(lib,plan,(a,b)=>{ if (++moves==2) throw new IOException("mock"); Directory.Move(a,b); }); }
        catch(IOException) {}
        Assert(moves==2 && selected.All(m=>Directory.Exists(m.Folder)) && store.Library().Removed.Count==0,"bulk failure rolls back earlier moves");
        await Pencil(list,"Sample.Core");
        await Press("RemoveMod");
        Assert(ui.Get<TextBlock>("LabelError").Text.Contains("需要") && Directory.Exists(core.Folder),"bulk required dependency guard");
        await Press("DismissLabels");
        var tags=Manager.ReadLabels(labelPath)["Sample.Core"];
        var query=ui.Get<TextBox>("Query");
        query.Text="Sample.Core";
        await Press("BulkManage");
        var checks=ui.Get<StackPanel>("BulkItems");
        Assert(checks.Children.Count==1,"bulk respects filtered rows");
        await Press("BulkAll");
        await Press("BulkTag");
        ui.Get<ComboBox>("BulkTags").Text="批量测试，#批量测试、实用";
        await Press("BulkConfirm");
        var meta=Manager.ReadLabels(labelPath)["Sample.Core"];
        Assert(tags[0]==meta[0] && tags.Skip(1).All(t=>meta.Contains(t)) && meta.Count(t=>t=="批量测试")==1 &&
            meta.Contains("实用") && query.Text=="Sample.Core","bulk merges tags and preserves alias and filter");
        query.Clear();
        store.Create("批量目标",new[]{"Sample.Update"});
        var config=store.ConfigPath("批量目标","Sample.Update");
        File.WriteAllText(config,"{\"speed\":77}");
        await Press("BulkManage");
        await Press("BulkNone");
        Assert(!ui.Get<Button>("BulkAdd").IsEnabled,"bulk actions disabled for empty choice");
        foreach (CheckBox b in checks.Children)
            b.IsChecked=new[]{"Sample.Farm","Sample.Update","Sample.More"}.Contains(((LocalMod)b.Tag).Id);
        await Press("BulkTag");
        ui.Get<ComboBox>("BulkTags").Text="多选测试";
        await Press("BulkConfirm");
        var applied=Manager.ReadLabels(labelPath);
        Assert(selected.All(m=>applied[m.Id].Contains("多选测试")) && applied["Sample.Farm"].Contains("多选测试") &&
            !applied["Sample.Core"].Contains("多选测试"),"bulk tags only on selected mods");
        await Press("BulkManage");
        foreach (CheckBox b in checks.Children)
            b.IsChecked=new[]{"Sample.Farm","Sample.Update","Sample.More"}.Contains(((LocalMod)b.Tag).Id);
        Snapshot("bulk-list");
        await Press("BulkAdd");
        ui.Get<ComboBox>("BulkDestination").SelectedItem="批量目标";
        await Press("BulkConfirm");
        Assert(store.Inspect("批量目标").Mods.Count==4 && File.ReadAllText(config).Contains("77"),"bulk add dependencies and preserve config");
        await Press("BulkManage");
        foreach (CheckBox b in checks.Children) b.IsChecked=selected.Any(m=>m.Id==((LocalMod)b.Tag).Id);
        await Press("BulkDelete");
        await Press("BulkCancel");
        Assert(checks.Children.Cast<CheckBox>().Count(b=>b.IsChecked==true)==2 && selected.All(m=>Directory.Exists(m.Folder)),"bulk back keeps selection without deletion");
        await Press("BulkDelete");
        await Press("BulkConfirm");
        Assert(selected.All(m=>!Directory.Exists(m.Folder)) && store.Inspect("批量目标").Mods.Count==4,"bulk library removal keeps pack intact");
        var deleted=Manager.ModBackups(lib,"本地库").Where(e=>e.Removed!=null).ToArray();
        Assert(deleted.Length==2 && deleted.All(e=>e.Time!=DateTime.MinValue) && store.Library().Skipped.All(s=>!s.Contains(".smm-removed-")),"bulk deleted entries with time");
        await Press("Trash");
        Assert(ui.Get<StackPanel>("BinRows").Children.OfType<DockPanel>().Count(p=>deleted.Any(d=>d.Key==(string)p.Tag))==2,"bulk trash rows");
        await Press("Back");
        foreach (var e in deleted) e.Apply(false);
        Assert(selected.All(m=>Manager.ResolveFolder(m)==m.Folder),"bulk restore to exact original paths");
        await Press("Library");
        await Pencil(list,"Sample.More");
        Snapshot("single-remove");
        await Press("RemoveMod");
        await Press("BulkCancel");
        Assert(ui.Get<Grid>("LabelLayer").IsVisible,"bulk single cancel returns to editor");
        await Press("RemoveMod");
        await Press("BulkConfirm");
        var entry=Manager.ModBackups(lib,"本地库").Single(e=>e.Removed!=null);
        string path=selected.Single(m=>m.Id=="Sample.More").Folder;
        Directory.CreateDirectory(path);
        bool blocked=false;
        try { entry.Apply(false); } catch(IOException) { blocked=true; }
        Assert(blocked && Directory.Exists(entry.Key),"bulk restore refuses occupied directory");
        Directory.Delete(path,false);
        entry.Apply(false);
        store.Create("另一个目标",new[]{"Sample.Core"});
        await Press("Library");
        ui.Get<ListBox>("Packs").SelectedItem="批量目标";
        await WaitReady();
        for(int pass=0;pass<2;pass++)
        {
            var count=store.Trash().Length;
            await Press("BulkManage");
            await Press("BulkAll");
            await Press("BulkAdd");
            ui.Get<ComboBox>("BulkDestination").SelectedItem="另一个目标";
            await Press("BulkConfirm");
            Assert(store.Inspect("另一个目标").Mods.Count==4 && File.ReadAllText(store.ConfigPath("另一个目标","Sample.Update")).Contains("77")
                && store.Trash().Length==count+(pass==0?1:0),"bulk cross-pack copy and repeat "+pass);
        }
        await Press("BulkManage");
        await Press("BulkAll");
        await Press("BulkDelete");
        Assert(ui.Get<TextBlock>("BulkWarning").Text.Contains("至少保留"),"bulk pack cannot be emptied");
        await Press("BulkCancel");
        await Pencil(list,"Sample.More");
        await Press("RemoveMod");
        await Press("BulkConfirm");
        Assert(store.Inspect("批量目标").Mods.Count==3 && Directory.Exists(path) && store.Trash().Any(n=>n.EndsWith("批量目标")),"bulk pack removal backs up only pack");
        await Press("Library");
        var more=selected.Single(m=>m.Id=="Sample.More");
        Manager.MoveToBin(lib,Manager.PlanRemoval(lib,new[]{more}));
        var bin=Manager.ModBackups(lib,"本地库").Single(e=>e.Removed!=null);
        bin.Apply(true);
        Assert(!Directory.Exists(bin.Key) && !Directory.Exists(path) && File.Exists(config) &&
            store.Inspect("另一个目标").Mods.Count==4,"bulk purge scoped to removed local item");
    }

    // Opt-in, isolated end-to-end check using only locally supplied archives.
    static async Task RealTranslationTest(ListBox list)
    {
        string baseZip=Environment.GetEnvironmentVariable("SMM_TEST_SVE_ZIP");
        string zhZip=Environment.GetEnvironmentVariable("SMM_TEST_SVE_ZH_ZIP");
        if (String.IsNullOrEmpty(zhZip) || String.IsNullOrEmpty(baseZip)) return;
        await Press("Library");
        await ui.ImportArchives(new[]{baseZip});
        var installed=list.Items.Cast<ModRow>().Where(r=>r.Mod.Id.StartsWith("FlashShifter.")).ToList();
        Assert(installed.Count==3 && installed.All(r=>r.Mod.Version=="1.15.11"),"SVE original desktop import");
        await ui.PreviewTranslation(zhZip,null);
        Assert(ui.Window.Title.EndsWith("汉化预览") && installed.All(r=>!File.Exists(ZhPath(r.Mod))),"SVE 10342 preview makes no changes");
        await Press("ZhClose");
        await ui.ImportArchives(new[]{zhZip});
        var panel=ui.Get<StackPanel>("ZhRows");
        var boxes=panel.Children.OfType<ComboBox>().ToArray();
        Assert(ui.Get<Grid>("ZhLayer").IsVisible && boxes.Length==2 && boxes.All(x=>x.SelectedIndex>0)
            && boxes[0].SelectedIndex!=boxes[1].SelectedIndex && ui.Get<Button>("ZhApply").IsEnabled,
            "SVE original Chinese preview with two targets");
        for(int i=0;i<200 && panel.Children.OfType<TextBlock>().Any(b=>b.Text=="正在核对原文…");i++) await Task.Delay(50);
        ui.Window.UpdateLayout();
        Snapshot("sve-translation");
        await Press("ZhApply");
        var parts=Manager.ReadTranslations(zhZip);
        foreach(var part in parts)
        {
            var target=installed.Single(r=>Path.GetFileName(r.Mod.Folder)==part.Folder);
            Assert(target.Chinese=="已汉化" && File.ReadAllBytes(ZhPath(target.Mod)).SequenceEqual(part.Data),
                "SVE original Chinese installed "+target.Mod.Id+" "+Manager.CheckCoverage(target.Mod,part.Data));
        }
        Assert(!File.Exists(ZhPath(installed.Single(r=>r.Mod.Id=="FlashShifter.SVE-FTM").Mod)),"SVE FTM unchanged");
        var mod=installed[0].Mod;
        string library=Directory.GetParent(Path.GetDirectoryName(mod.Folder)).FullName;
        var plan=Manager.PlanRemoval(library,new[]{mod});
        Assert(plan.Mods.Length==3 && plan.Folders.Length==1,"SVE grouped removal preview");
        Manager.MoveToBin(library,plan);
        var entry=Manager.ModBackups(library,"test").Single(e=>e.Removed!=null);
        entry.Apply(false);
        Assert(installed.All(r=>Manager.ResolveFolder(r.Mod)==r.Mod.Folder) && installed.Count(r=>Manager.ZhStatus(r.Mod)=="已汉化")==2,"SVE group restore with Chinese intact");
    }

    static void GeneralArchiveTests(string dir)
    {
        string home=Directory.CreateDirectory(Path.Combine(dir,"Generic")).FullName;
        string library=Directory.CreateDirectory(Path.Combine(home,"Mods")).FullName;
        string content=Directory.CreateDirectory(Path.Combine(home,"source")).FullName;
        var ids=new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Action<string,string,string> write=(folder,id,extra)=>{
            string path=Directory.CreateDirectory(Path.Combine(content,folder)).FullName;
            File.WriteAllText(Path.Combine(path,"manifest.json"),
                "{\"Name\":\"Demo\",\"Version\":\"1.0\",\"UniqueID\":\""+id+"\""+extra+"}");
        };
        Func<string,string> zip=name=>{
            string path=Path.Combine(home,name+".zip");
            System.IO.Compression.ZipFile.CreateFromDirectory(content,path);
            return path;
        };
        string cp=",\"ContentPackFor\":{\"UniqueID\":\"External.Host\"}";
        write(@"Mods\A\Example","One.Content",cp);
        write(@"Mods\B\Example","Two.Content",cp+",\"Dependencies\":[{\"UniqueID\":\"One.Content\",\"IsRequired\":false}]");
        write(@"Mods\C\Lib","Internal.Framework","");
        write(@"Mods\C\Assets","Internal.Content",",\"ContentPackFor\":{\"UniqueID\":\"Internal.Framework\"}");
        write(@"Mods\C\Patch","Internal.Patch",",\"Dependencies\":[{\"UniqueID\":\"internal.content\"}]");
        string mixed=zip("collection");
        int moves=0;
        bool failed=false;
        try
        {
            Manager.AddArchive(library,mixed,ids,null,null,(fromPath,toPath)=>{
                if (++moves==2) throw new IOException("locked");
                Directory.Move(fromPath,toPath);
            });
        }
        catch (IOException) { failed=true; }
        Assert(failed && moves==2 && !Directory.EnumerateDirectories(library).Any() && ids.Count==0,"generic rollback across groups");
        var imported=Manager.AddArchive(library,mixed,ids);
        var scan=ModScanner.Scan(library);
        Assert(imported.Length==5 && scan.Mods.Count==5 && Directory.GetDirectories(library).Length==3,"generic host transitive and optional grouping");
        Assert(scan.Mods.Where(m=>m.Id.EndsWith(".Content") && !m.Id.StartsWith("Internal")).All(m=>Path.GetDirectoryName(m.Folder)==library),
            "generic external host and same folder names independent");
        var selected=scan.Mods.Single(m=>m.Id=="One.Content");
        var manifest=Path.Combine(content,@"Mods\A\Example\manifest.json");
        File.WriteAllText(manifest,File.ReadAllText(manifest).Replace("1.0","1.1"));
        Manager.InstallZip(selected,zip("changed"),v=>true);
        Assert(ModScanner.Scan(library).Mods.Single(m=>m.Version=="1.1").Id=="One.Content","generic update isolates independent mod");
        string second=Directory.CreateDirectory(Path.Combine(home,"second")).FullName;
        var known=new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Manager.AddArchive(second,mixed,known,"Internal.Patch");
        Assert(known.Count==3 && known.Contains("Internal.Framework"),"generic shared archive excludes unrelated mods");
        int warnings=0;
        var rest=Manager.AddArchive(second,mixed,known,null,msg=>warnings++);
        Assert(rest.Length==2 && warnings==1 && known.Count==5,"generic partial duplicate keeps existing group");
        content=Directory.CreateDirectory(Path.Combine(home,"with-host")).FullName;
        write("framework","Internal.Framework","");
        write("content","Another.Addon",",\"ContentPackFor\":{\"UniqueID\":\"Internal.Framework\",\"MinimumVersion\":\"1.0.0\"}");
        var existingHost=ModScanner.Scan(library).Mods.Single(m=>m.Id=="Internal.Framework");
        File.WriteAllText(Path.Combine(existingHost.Folder,"config.json"),"custom");
        var supplement=Manager.AddArchive(library,zip("with-host-release"),ids);
        Assert(supplement.Length==1 && ids.Contains("Another.Addon") &&
            File.ReadAllText(Path.Combine(existingHost.Folder,"config.json"))=="custom","generic reuse installed host preserves config");
        var addon=ModScanner.Scan(library).Mods.Single(m=>m.Id=="Another.Addon");
        string addonJson=Path.Combine(content,"content","manifest.json");
        File.WriteAllText(addonJson,File.ReadAllText(addonJson).Replace("\"1.0\"","\"1.1\""));
        Manager.InstallZip(addon,zip("addon-update"),v=>true);
        Assert(ModScanner.Scan(library).Mods.Single(m=>m.Id=="Another.Addon").Version=="1.1" &&
            File.ReadAllText(Path.Combine(existingHost.Folder,"config.json"))=="custom","generic update reuses existing host");
        write("content","Higher.Addon",",\"ContentPackFor\":{\"UniqueID\":\"Internal.Framework\",\"MinimumVersion\":\"2.0.0\"}");
        bool outdated=false;
        try { Manager.AddArchive(library,zip("host-too-old"),ids); } catch(IOException) { outdated=true; }
        Assert(outdated && !ids.Contains("Higher.Addon"),"generic outdated bundled host blocked");
        content=Directory.CreateDirectory(Path.Combine(home,"nested")).FullName;
        write("","Root.Mod","");
        write(@"extras\child","Nested.Mod",",\"ContentPackFor\":{\"UniqueID\":\"Root.Mod\"}");
        var nested=Manager.AddArchive(library,zip("nested-release"),ids);
        Assert(nested.Length==2 && nested.All(path=>ModScanner.Scan(path).Mods.Count==1),"generic nested manifests separated");
        write("alternative","ROOT.MOD","");
        bool conflict=false;
        try { Manager.AddArchive(second,zip("variants"),known); }
        catch (InvalidDataException) { conflict=true; }
        Assert(conflict && known.Count==5,"generic duplicate variants blocked");
    }

    static string ZhZip(string dir,params string[] files)
    {
        string path=Path.Combine(dir,Guid.NewGuid().ToString("N")+".zip");
        using (var z=System.IO.Compression.ZipFile.Open(path,System.IO.Compression.ZipArchiveMode.Create))
        {
            for(int i=0;i<files.Length;i+=2)
                using(var writer=new StreamWriter(z.CreateEntry(files[i]).Open())) writer.Write(files[i+1]);
        }
        return path;
    }

    static Manager.Translation Patch(LocalMod target,string text)
    {
        return new Manager.Translation { Target=target,Data=System.Text.Encoding.UTF8.GetBytes("{\"key\":\""+text+"\"}") };
    }

    static string ZhPath(LocalMod m) { return Path.Combine(m.Folder,"i18n","zh.json"); }

    static async Task ZhUiTests(ListBox list)
    {
        var core=list.Items.Cast<ModRow>().Single(r=>r.Mod.Id=="Sample.Core");
        string zip=ZhZip(root,"patch/Sample.Core/i18n/zh.json","{//说明\n\"a\":\"你好\",}","patch/Sample.Core/no.dll","ignore");
        string zh=ZhPath(core.Mod);
        await ui.ImportArchives(new[]{zip});
        var selectors=ui.Get<StackPanel>("ZhRows");
        Assert(ui.Get<Grid>("ZhLayer").IsVisible && Child<ComboBox>(selectors).SelectedIndex>0 &&
            !File.Exists(zh),"zh import preview matches folder");
        Snapshot("translation");
        await Press("ZhClose");
        Assert(!File.Exists(zh),"zh cancellation");
        await ui.ImportArchives(new[]{zip});
        await Press("ZhApply");
        Assert(core.Chinese=="已汉化" && File.ReadAllText(zh).Contains("你好") &&
            !File.Exists(Path.Combine(core.Mod.Folder,"no.dll")),"zh install ignores unrelated files");
        list.SelectedItem=core;
        await Press("ZhManage");
        await Press("ZhRemove");
        Assert(!File.Exists(zh) && core.Chinese=="","zh uninstall via UI");
        await ui.ImportArchives(new[]{ZhZip(root,"i18n/zh.json","{\"a\":\"手动\"}")});
        var select=Child<ComboBox>(selectors);
        Assert(select.SelectedIndex==0 && !ui.Get<Button>("ZhApply").IsEnabled,"zh no silent fallback");
        select.SelectedIndex=1;
        await Press("ZhApply");
        Assert(core.Chinese=="已汉化" && File.ReadAllText(zh).Contains("手动"),"zh explicit mapping");
        list.SelectedItem=core;
        await Press("ZhManage");
        await Press("ZhRemove");
    }

    static void ZhTests(string dir,LocalMod[] targets)
    {
        var a=targets[0];
        var b=targets[1];
        foreach (var bad in new[]{new[]{"../i18n/zh.json","{}"},new[]{"i18n/zh.json","invalid"},
            new[]{"i18n/zh.json","{\"k\":\"1\"}","i18n/ZH.json","{\"k\":\"2\"}"}})
        {
            bool refused=false;
            try { Manager.ReadTranslations(ZhZip(dir,bad)); } catch(InvalidDataException) { refused=true; }
            Assert(refused,"zh rejects malformed or duplicate archive");
        }
        Assert(Manager.ReadTranslations(ZhZip(dir,"m/manifest.json","{}","m/i18n/zh.json","{}")).Length==0,"zh manifest routed to mod validation");
        Assert(Manager.MatchTranslation(new Manager.Translation{Folder="Demo"},targets)==null,"zh ambiguous name needs choice");
        bool collision=false;
        try { Manager.ApplyTranslations(new[]{Patch(a,"旧"),Patch(a,"新")}); } catch(IOException) { collision=true; }
        Assert(collision && !File.Exists(ZhPath(a)),"zh duplicate target writes nothing");
        Directory.CreateDirectory(Path.GetDirectoryName(ZhPath(b)));
        File.WriteAllText(ZhPath(b),"{\"key\":\"原文\"}");
        File.WriteAllText(Path.Combine(b.Folder,"i18n","default.json"),"{\"key\":\"hello\",\"missing\":\"new\"}");
        Assert(Manager.CheckCoverage(b,Patch(b,"你好").Data).Contains("缺少 1 条"),"zh coverage flags missing keys");
        var both=targets.Select(x=>Patch(x,x.Id)).ToArray();
        using (File.Open(ZhPath(b),FileMode.Open,FileAccess.Read,FileShare.Read))
        {
            bool failed=false;
            try { Manager.ApplyTranslations(both); } catch(IOException) { failed=true; }
            Assert(failed && !File.Exists(ZhPath(a)) && Manager.ZhStatus(a)=="","zh rollback on locked second file");
        }
        Manager.ApplyTranslations(both);
        Manager.ApplyTranslations(new[]{Patch(b,"修订")});
        Assert(File.ReadAllText(ZhPath(b)).Contains("修订"),"zh independent patch update");
        File.WriteAllText(ZhPath(b),"manual edit");
        bool modified=false;
        try { Manager.ApplyTranslations(both,true); } catch(IOException) { modified=true; }
        Assert(modified && File.Exists(ZhPath(a)) && File.ReadAllText(ZhPath(b))=="manual edit","zh protects manual changes");
        File.WriteAllBytes(ZhPath(b),Patch(b,"修订").Data);
        Manager.ApplyTranslations(both,true);
        Assert(File.ReadAllText(ZhPath(b)).Contains("原文") && Manager.ZhStatus(b)=="有中文","zh restore original after two installs");
        Manager.ApplyTranslations(both);
    }

    static void MultiZipTests()
    {
        string dir=Directory.CreateDirectory(Path.Combine(root,"MultiTest")).FullName;
        string library=Directory.CreateDirectory(Path.Combine(dir,"Mods")).FullName;
        string src=Directory.CreateDirectory(Path.Combine(dir,"Bundle")).FullName;
        var ids=new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string zip=Path.Combine(dir,"first.zip");
        Action<string,string> make=(version,file)=>{
            foreach (string id in new[]{"A","B"})
            {
                string leaf=version=="1.0" ? id : (id=="A" ? "B" : "nested/Renamed");
                string path=Directory.CreateDirectory(Path.Combine(src,leaf)).FullName;
                File.WriteAllText(Path.Combine(path,"manifest.json"),"{\"Name\":\"Demo\",\"UniqueID\":\"Demo."+id+"\",\"Version\":\""+version+"\",\"UpdateKeys\":[\"Nexus:12345\"],\"EntryDll\":\"demo.dll\"}");
                File.WriteAllText(Path.Combine(path,"demo.dll"),"stub");
            }
            System.IO.Compression.ZipFile.CreateFromDirectory(src,file,System.IO.Compression.CompressionLevel.Fastest,true);
        };
        make("1.0",zip);
        File.Delete(Path.Combine(src,"B","demo.dll"));
        string broken=Path.Combine(dir,"broken.zip");
        System.IO.Compression.ZipFile.CreateFromDirectory(src,broken);
        bool invalidBundle=false;
        try { Manager.AddArchive(library,broken,ids); } catch (InvalidDataException) { invalidBundle=true; }
        Assert(invalidBundle && Directory.GetDirectories(library).Length==0 && ids.Count==0,"bundle missing DLL leaves no files");
        ids.Add("Demo.B");
        bool rejected=false;
        try { Manager.AddArchive(library,zip,ids); } catch (IOException) { rejected=true; }
        Assert(rejected && Directory.GetDirectories(library).Length==0,"bundle duplicate atomic");
        ids.Clear();
        var paths=Manager.AddArchive(library,zip,ids);
        Assert(paths.Length==2 && paths.All(Directory.Exists),"bundle import");
        foreach (var path in paths) File.WriteAllText(Path.Combine(path,"config.json"),path);
        var old=ModScanner.Scan(library).Mods.First();
        string newer=Path.Combine(dir,"new.zip");
        src=Directory.CreateDirectory(Path.Combine(dir,"RenamedRoot")).FullName;
        make("2.0",newer);
        bool rolled=false;
        try { Manager.InstallZip(old,newer,v=>true,(a,b)=>{throw new IOException("mock");}); }
        catch (IOException) { rolled=true; }
        Assert(rolled && ModScanner.Scan(library).Mods.Count(m=>m.Version=="1.0")==2,"bundle replacement rollback");
        var before=ModScanner.Scan(library).Mods;
        ZhTests(dir,before.ToArray());
        bool wrongPath=false;
        try
        {
            Manager.InstallZip(old,newer,v=>true,(fromPath,toPath)=>{
                Directory.Move(fromPath,toPath);
                Directory.Move(Path.Combine(toPath,"A"),Path.Combine(toPath,"Wrong"));
            });
        }
        catch (IOException) { wrongPath=true; }
        Assert(wrongPath && before.All(m=>Manager.ResolveFolder(m)==m.Folder) && ModScanner.Scan(library).Mods.All(m=>m.Version=="1.0"),"folder mismatch rolls back");
        Manager.InstallZip(old,newer,v=>true);
        Assert(before.All(m=>Manager.ResolveFolder(m)==m.Folder),"folder binding follows ID despite renamed components");
        Assert(ModScanner.Scan(library).Mods.Count(m=>m.Version=="2.0")==2 && paths.All(path=>File.ReadAllText(Path.Combine(path,"config.json"))==path),"bundle upgrade preserves configs");
        Assert(ModScanner.Scan(library).Mods.All(m=>Manager.ZhStatus(m)=="汉化待核对" && File.ReadAllText(ZhPath(m)).Contains(m.Id)),"zh follows renamed components by ID");
        Manager.ModBackups(library,"mock").Single().Apply(false);
        Assert(ModScanner.Scan(library).Mods.All(m=>Manager.ZhStatus(m)=="已汉化"),"zh bundle restore with matching version");
        Assert(ModScanner.Scan(library).Mods.Count(m=>m.Version=="1.0")==2,"bundle restore");
        Assert(before.All(m=>Manager.ResolveFolder(m)==m.Folder),"folder binding after restore");
        GeneralArchiveTests(dir);
        string sve=Environment.GetEnvironmentVariable("SMM_TEST_SVE_ZIP");
        if (String.IsNullOrEmpty(sve)) return;
        var added=Manager.AddArchive(library,sve,ids);
        var report=ModScanner.Scan(library);
        Assert(added.Length==3 && report.Mods.Count(m=>m.Id.StartsWith("FlashShifter.") && m.Version=="1.15.11")==3 && report.Errors.Count==0,"SVE 1.15.11 original ZIP");
        var translations=Manager.ReadTranslations(ZhZip(dir,
            "Stardew Valley Expanded/[CP] Stardew Valley Expanded/i18n/zh.json","{\"Config.SeasonalEdits.name\":\"季节变化\"}",
            "Stardew Valley Expanded/Stardew Valley Expanded Code/i18n/zh.json","{\"installationchecker.installation.incorrect\":\"安装有误\"}"));
        foreach (var t in translations) t.Target=Manager.MatchTranslation(t,report.Mods);
        Assert(translations.Length==2 && translations.All(t=>t.Target!=null && t.Target.Id.StartsWith("FlashShifter.")) &&
            translations[0].Target!=translations[1].Target,"SVE mock Chinese matches CP and code");
        foreach (var part in translations)
        {
            var coverage=Manager.CheckCoverage(part.Target,part.Data);
            Assert(coverage.StartsWith("匹配原文 1 / "),"SVE coverage "+coverage);
        }
        Manager.ApplyTranslations(translations);
        Assert(translations.All(t=>Manager.ZhStatus(t.Target)=="已汉化"),"SVE mock patch applied");
        foreach (var host in new[]{"Pathoschild.ContentPatcher","Esca.FarmTypeManager"})
        {
            string folder=Directory.CreateDirectory(Path.Combine(library,host)).FullName;
            File.WriteAllText(Path.Combine(folder,"manifest.json"),"{\"Name\":\"Stub\",\"UniqueID\":\""+host+"\",\"Version\":\"2.9.1\"}");
        }
        var packs=new PackStore(library,Path.Combine(dir,"Packs"));
        packs.Create("SVE",new[]{"FlashShifter.StardewValleyExpandedCP"});
        var check=packs.Inspect("SVE");
        Assert(check.Mods.Count==5 && check.Missing.Count==0,"SVE transitive dependencies");
        Manager.ApplyTranslations(translations,true);
        Assert(check.Mods.Count(m=>Manager.ZhStatus(m)=="已汉化")==2 && translations.All(t=>!File.Exists(ZhPath(t.Target))),"SVE pack translation isolation");
        Directory.Delete(PackStore.LongPath(dir),true);
    }

    static async Task ReadOnlyCheck()
    {
        await WaitReady();
        var list = ui.Get<ListBox>("Mods");
        var toggle = ui.Get<CheckBox>("Unassigned");
        Assert(list.Items.Count == 12 && toggle.IsEnabled, "local library and membership available");
        toggle.IsChecked = true;
        Assert(list.Items.Count == 1 && ((ModRow)list.Items[0]).Mod.Id == "Pathoschild.Automate", "only Automate unassigned");
        await Pencil(list, "Pathoschild.Automate");
        Assert(ui.Get<StackPanel>("OwnerItems").Children.OfType<CheckBox>().Single(b => (string)b.Tag == "1").IsChecked == false, "Automate unchecked in pack 1");
        await Press("DismissLabels");
        toggle.IsChecked = false;
        await Pencil(list, "SMAPI.ConsoleCommands");
        Assert(ui.Get<StackPanel>("OwnerItems").Children.OfType<CheckBox>().Single(b => (string)b.Tag == "1").IsChecked == true, "Console Commands checked in pack 1");
        await Press("DismissLabels");
    }

    [STAThread]
    static int Main(string[] args)
    {
        AppContext.SetSwitch("Switch.System.IO.UseLegacyPathHandling", false);
        AppContext.SetSwitch("Switch.System.IO.BlockLongPaths", false);
        PackStore.LongPathsEnabled = true;
        bool readOnly = args.Length == 1 && args[0] == "--check-local-membership";
        live = args.Length == 1 && args[0] == "--live";
        root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, (live ? "live-" : "mock-") + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
        Directory.CreateDirectory(root);
        Console.WriteLine(root);
        string game = Path.Combine(root, "模拟游戏");
        if (!live && !readOnly) Mock(game);
        if (!live && !readOnly)
        {
            string log = Path.Combine(root, "sample.log");
            var sample = new LocalMod { Id = "Demo", Name = "Demo", Version = "1.2.0", Sources = new[] { "Nexus:42" } };
            File.WriteAllText(log, "[12:00:00 ALERT SMAPI]    Demo 1.10.0: https://www.nexusmods.com/stardewvalley/mods/42");
            if (!Manager.UpdatesFor(new[] { sample }, log).Contains("→ 1.10.0")) throw new Exception("version ordering");
            sample.Sources = new[] { "Nexus:43" };
            if (Manager.UpdatesFor(new[] { sample }, log).Contains("→")) throw new Exception("source mismatch");
            if (!Manager.OnlineResult("[{\"id\":\"Demo\",\"errors\":[]}]", sample).Contains("未返回")) throw new Exception("empty suggestion");
            if (!Manager.OnlineResult("[{\"id\":\"Demo\",\"suggestedUpdate\":{\"version\":\"1.9.0\"}}]", sample).Contains("1.9.0")) throw new Exception("version");
            if (!Manager.OnlineResult("[{\"id\":\"Else\"}]", sample).Contains("未收到")) throw new Exception("wrong id");
            if (Manager.CompareRelease("1.2.0", "v1.10.0") != "有可用更新" ||
                Manager.CompareRelease("1.2.0", "1.2.0") != "已是最新" ||
                Manager.CompareRelease("1.2.0", "1.3-beta") != "无法确认") throw new Exception("release comparison");
            Console.WriteLine("PASS release comparison");
            Console.WriteLine("PASS online response classification");
            Console.WriteLine("PASS update ordering and source identity");
        }
        var app = new Application();
        ui = readOnly ? new Manager(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StardewModManager"), null) : new Manager(root, live ? null : game);
        ui.Window.ShowInTaskbar = false;
        ui.Window.ShowActivated = false;
        ui.Window.WindowStartupLocation = WindowStartupLocation.Manual;
        ui.Window.Left = -15000;
        ui.Window.Top = -15000;
        ui.Window.ContentRendered += async delegate {
            try { if (readOnly) await ReadOnlyCheck(); else await Exercise(); Console.WriteLine("Desktop checks: " + count); result = 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); }
            finally { app.Shutdown(); }
        };
        app.Run(ui.Window);
        return result;
    }
}
