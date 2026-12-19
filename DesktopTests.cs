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
            zip=Path.Combine(sandbox,"complete.zip");
            System.IO.Compression.ZipFile.CreateFromDirectory(fresh,zip,System.IO.Compression.CompressionLevel.Fastest,true);
            Assert(Manager.InstallZip(beforeUpgrade,zip,v=>false)==null && Directory.Exists(old),"cancel upgrade");
            bool rolledBack=false;
            try { Manager.InstallZip(beforeUpgrade,zip,v=>true,(a,b)=>{ throw new IOException("locked"); }); }
            catch (IOException) { rolledBack=File.Exists(Path.Combine(old,"config.json")); }
            Assert(rolledBack,"restore after failed replacement");
            string saved=Manager.InstallZip(beforeUpgrade,zip,v=>true);
            Assert(ModScanner.Scan(old).Mods.Single().Version=="2.0.0" && File.ReadAllText(Path.Combine(old,"config.json"))=="custom" && ModScanner.Scan(saved).Mods.Single().Version=="1.0.0","upgrade backup config");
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
        }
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
