using System.Windows.Controls;
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Windows;
using System.Web.Script.Serialization;

partial class Manager
{
    internal class Listing { public int file_id {get;set;} public string category_name {get;set;} public string version {get;set;} }
    internal class Catalog { public Listing[] files {get;set;} }
    internal class Mirror { public string URI {get;set;} }

    string DownloadMod(string id, LocalMod mod, string preferred = null)
    {
        string api = "https://api.nexusmods.com/v1/games/stardewvalley/mods/" + id + "/files";
        var js = new JavaScriptSerializer();
        var files = js.Deserialize<Catalog>(FetchJson(api + ".json", nexusKey)).files
            .Where(f => f.category_name == "MAIN" && f.file_id > 0 && (mod == null || CompareRelease(mod.Version,f.version) == "有可用更新")).ToArray();
        var exact = files.Where(f => f.version == preferred).ToArray();
        if (preferred != null && exact.Length == 1) files = exact;
        if (files.Length != 1) throw new InvalidDataException();
        string url = js.Deserialize<Mirror[]>(FetchJson(api + "/" + files[0].file_id + "/download_link.json", nexusKey))[0].URI;
        var uri = new Uri(url);
        if (uri.Scheme != "https" || !uri.Host.EndsWith(".nexusmods.com",StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
        var req = (System.Net.HttpWebRequest)System.Net.WebRequest.Create(uri);
        req.AllowAutoRedirect = false;
        req.Timeout = req.ReadWriteTimeout = 30000;
        req.UserAgent = "StardewModManager/0.2";
        string tmp = Path.GetTempFileName();
        try
        {
            using (var res = (System.Net.HttpWebResponse)req.GetResponse())
            using (var output = File.Create(tmp))
            using (var stream = res.GetResponseStream())
            {
                if ((int)res.StatusCode != 200) throw new InvalidDataException();
                CopyLimited(stream,output);
            }
            return tmp;
        }
        catch { File.Delete(tmp); throw; }
    }

    static void CopyLimited(Stream input,Stream output)
    {
        byte[] buffer = new byte[65536];
        int n;
        while ((n=input.Read(buffer,0,buffer.Length))>0)
        {
            if (output.Length+n>268435456) throw new InvalidDataException("文件超过 256 MB");
            output.Write(buffer,0,n);
        }
    }

    static LocalMod ExtractMod(string zip,string stage)
    {
        using (var archive=ZipFile.OpenRead(zip))
        {
            long total=0;
            if (archive.Entries.Count>10000) throw new InvalidDataException("文件过多");
            foreach (var entry in archive.Entries)
            {
                string path=entry.FullName.Replace('/','\\').TrimEnd('\\');
                if (path.Split('\\').Any(s=>s.Length==0 || s.EndsWith(".") || s.EndsWith(" ") || s.IndexOfAny(Path.GetInvalidFileNameChars())>=0 ||
                    System.Text.RegularExpressions.Regex.IsMatch(s,@"(?i)^(con|prn|aux|nul|com\d|lpt\d)(\.|$)")))
                    throw new InvalidDataException("ZIP 路径无效");
                string dest=Path.GetFullPath(Path.Combine(stage,path));
                if (!dest.StartsWith(stage+"\\",StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
                if (entry.Name.Length==0) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                using (var output=new FileStream(dest,FileMode.CreateNew))
                using (var input=entry.Open())
                {
                    CopyLimited(input,output);
                    total+=output.Length;
                    if (total>536870912) throw new InvalidDataException("压缩包过大");
                }
            }
        }
        var manifests=Directory.GetFiles(stage,"manifest.json",SearchOption.AllDirectories);
        if (manifests.Length!=1) throw new InvalidDataException("请选择只包含一个模组的 ZIP");
        string folder=Path.GetDirectoryName(manifests[0]);
        var next=ModScanner.Scan(folder).Mods.Single();
        var manifest = new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(File.ReadAllText(manifests[0]));
        var fields = new Dictionary<string,object>(manifest,StringComparer.OrdinalIgnoreCase);
        object raw;
        if (fields.TryGetValue("EntryDll",out raw))
        {
            var entry = raw as string;
            if (String.IsNullOrWhiteSpace(entry) || entry.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                !entry.EndsWith(".dll",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("主 DLL 文件名无效，请检查更新包。");
            var dll = new FileInfo(Path.Combine(folder,entry));
            if (!dll.Exists || dll.Length == 0)
                throw new InvalidDataException("更新包缺少主文件或文件为空：" + entry);
        }
        return next;
    }

    readonly List<string> recentFolders = new List<string>();
    string[] PickArchives(bool multiple)
    {
        string state = Path.Combine(Path.GetDirectoryName(labelFile),"archive-directory.txt");
        string location = File.Exists(state) ? File.ReadAllText(state) : "";
        if (!Directory.Exists(location)) location = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads");
        var picker = new Microsoft.Win32.OpenFileDialog {
            Filter="模组 ZIP|*.zip", Multiselect=multiple, InitialDirectory=location,
            Title=multiple ? "导入可信模组（可多选 ZIP）" : "选择可信来源的新版模组"
        };
        if (picker.ShowDialog(Window) != true) return new string[0];
        Directory.CreateDirectory(Path.GetDirectoryName(state));
        File.WriteAllText(state,Path.GetDirectoryName(picker.FileNames[0]));
        return picker.FileNames;
    }

    static string AddArchive(string root,string zip,HashSet<string> ids,string expected = null)
    {
        string stage = Directory.CreateDirectory(Path.Combine(root,".smm-import-"+Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var next = ExtractMod(zip,stage);
            if (expected != null && !String.Equals(expected,next.Id,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("ZIP 中的模组 ID 不匹配，未安装。");
            if (ids.Contains(next.Id)) throw new IOException("已存在 " + next.Id + "，请使用更新功能");
            string leaf = next.Folder == stage ? next.Id : Path.GetFileName(next.Folder);
            if (String.IsNullOrWhiteSpace(leaf) || leaf.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || leaf.StartsWith(".") || leaf.Trim() != leaf || leaf.EndsWith("."))
                throw new InvalidDataException("模组目录名无效");
            string dest = Path.Combine(root,leaf);
            if (Directory.Exists(dest) || File.Exists(dest)) throw new IOException("已存在同名文件夹或文件");
            Directory.Move(next.Folder,dest);
            ids.Add(next.Id);
            return dest;
        }
        finally { if (Directory.Exists(stage)) Directory.Delete(stage,true); }
    }

    internal async Task ImportArchives(string[] paths)
    {
        if (paths.Length == 0 || pack != null || game == null) return;
        if (System.Diagnostics.Process.GetProcessesByName("StardewModdingAPI").Length > 0)
            throw new IOException("请先退出 SMAPI");
        var added = new List<string>();
        var errors = new List<string>();
        string root = Path.Combine(game.Root,"Mods");
        await Task.Run(() => {
            Directory.CreateDirectory(root);
            var ids = new HashSet<string>(ModScanner.Scan(root).Mods.Select(m => m.Id),StringComparer.OrdinalIgnoreCase);
            foreach (var file in paths)
            {
                try { added.Add(AddArchive(root,file,ids)); }
                catch (Exception ex) { errors.Add(Path.GetFileName(file)+"  ·  "+ex.Message); }
            }
        });
        if (added.Count > 0)
        {
            recentFolders.InsertRange(0,added);
            Get<TextBox>("Query").Clear();
            Get<ComboBox>("Filter").SelectedIndex = 0;
            Get<CheckBox>("OnlyUpdates").IsChecked = false;
            Get<CheckBox>("Unassigned").IsChecked = false;
            await ShowMods(null);
            mods.SelectedIndex = 0;
            if (mods.SelectedItem != null) mods.ScrollIntoView(mods.SelectedItem);
            if (paths.Length == 1 && mods.SelectedItem != null && ((ModRow)mods.SelectedItem).Mod.Folder == added[0])
                await OpenLabels();
        }
        string status = "已导入 " + added.Count + " 个模组";
        if (errors.Count > 0) Dialog(status + "，跳过 " + errors.Count + " 个",String.Join("\n",errors),null,null);
        Text("Status",status);
    }

    LocalMod upgradeTarget;
    string upgradeId;

    internal Task Upgrade()
    {
        var row = mods.SelectedItem as ModRow;
        if (row == null) throw new InvalidOperationException("请先选择模组");
        upgradeTarget = row.Mod;
        var source = upgradeTarget.Sources.FirstOrDefault(s => System.Text.RegularExpressions.Regex.IsMatch(s,@"(?i)^Nexus:[0-9]+\z"));
        upgradeId = source == null ? null : source.Substring(6);
        Text("UpgradeTitle","更新 " + upgradeTarget.Name + "  ·  " + upgradeTarget.Version);
        Btn("LocalZip").Content = "手动导入";
        Btn("AutoZip").IsEnabled = upgradeId != null && nexusKey != null;
        Btn("WebZip").IsEnabled = upgradeId != null;
        Text("UpgradeHint",upgradeId == null ? "此模组没有 N 网来源，请手动导入新版 ZIP。" :
            nexusKey == null ? "自动下载需要先登录 Nexus Mods。也可以从 N 网下载后导入，或直接选择本地 ZIP。" :
            "自动下载需要 N 网直链权限和唯一的新版主文件。普通账号可从 N 网下载后导入。");
        Get<Grid>("Shell").IsEnabled = false;
        Visible("UpgradeLayer",true);
        return Task.FromResult(0);
    }

    void CloseUpgrade()
    {
        Visible("UpgradeLayer",false);
        Get<Grid>("Shell").IsEnabled = true;
        upgradeTarget = null;
        upgradeId = null;
        Text("Status","就绪");
    }

    async Task ApplyUpgrade(bool automatic)
    {
        var mod = upgradeTarget;
        string zip = null;
        if (automatic)
        {
            Text("Status","正在获取更新…");
            try { zip = await Task.Run(()=> DownloadMod(upgradeId,mod)); }
            catch (Exception)
            {
                Text("Status","自动下载未完成");
                Text("UpgradeHint","自动下载失败，请检查网络、账号权限及主文件版本，或选择其他导入方式。");
                return;
            }
        }
        bool temporary = zip != null;
        try
        {
            if (zip == null)
            {
                zip = PickArchives(false).FirstOrDefault();
                if (zip == null) return;
            }
            CloseUpgrade();
            string backup = await Task.Run(()=> InstallZip(mod,zip,v => Window.Dispatcher.Invoke<bool>(() =>
                MessageBox.Show(Window,mod.Name+"   "+mod.Version+" → "+v+"\n仅更新以下目录，保留 config.json，其他旧文件移入备份。请先退出游戏。\n"+mod.Folder,"确认安装可信模组",MessageBoxButton.OKCancel)==MessageBoxResult.OK)));
            if (backup == null) return;
            await ShowMods(pack);
            Dialog("更新完成","旧版已加入回收站，可随时恢复。\n"+backup,null,null);
        }
        finally { if (temporary) File.Delete(zip); }
    }

    static string BackupPath(string parent)
    {
        return Path.Combine(parent,".smm-backup-"+DateTime.UtcNow.Ticks+"-"+Guid.NewGuid().ToString("N"));
    }

    internal class BinEntry
    {
        public string Key, Title, Root;
        public DateTime Time;
        public LocalMod Backup;

        public void Apply(bool purge)
        {
            var scan = ModScanner.Scan(Root);
            var saved = scan.Backups.SingleOrDefault(m => m.Folder == Key && m.Id == Backup.Id && m.Version == Backup.Version);
            if (saved == null) throw new IOException("备份已变化，请重新打开回收站。");
            var dir = new DirectoryInfo(Key);
            for (var parent=dir; parent!=null; parent=parent.Parent)
                if ((parent.Attributes & FileAttributes.ReparsePoint)!=0) throw new IOException("不支持链接目录");
            CheckTree(dir);
            if (purge) { Directory.Delete(Key,true); return; }
            if (System.Diagnostics.Process.GetProcessesByName("StardewModdingAPI").Length>0)
                throw new IOException("请先退出 SMAPI");
            var live = scan.Mods.Where(m => String.Equals(m.Id,saved.Id,StringComparison.OrdinalIgnoreCase)).ToArray();
            if (live.Length > 1) throw new IOException("存在重复 ID，请先处理冲突。");
            string destination = Path.Combine(dir.Parent.FullName,"Restored-"+Guid.NewGuid().ToString("N"));
            if (live.Length == 0)
            {
                if (scan.Errors.Count != 0) throw new IOException("存在读取异常，请先检查模组目录。");
                Directory.Move(Key,destination);
                return;
            }
            destination = live[0].Folder;
            if (!String.Equals(Path.GetDirectoryName(destination),dir.Parent.FullName,StringComparison.OrdinalIgnoreCase))
                throw new IOException("当前模组目录已变化，请先核对位置。");
            CheckTree(new DirectoryInfo(destination));
            string fallback = BackupPath(dir.Parent.FullName);
            Directory.Move(destination,fallback);
            try { Directory.Move(Key,destination); }
            catch
            {
                try { Directory.Move(fallback,destination); }
                catch { throw new IOException("请从此目录恢复原版："+fallback); }
                throw;
            }
        }
    }

    internal static IEnumerable<BinEntry> ModBackups(string root,string source)
    {
        foreach (var mod in ModScanner.Scan(root).Backups)
        {
            string leaf = Path.GetFileName(mod.Folder);
            long ticks;
            var time = DateTime.MinValue;
            if (Int64.TryParse(leaf.Substring(".smm-backup-".Length).Split('-')[0],out ticks) &&
                ticks > 0 && ticks <= DateTime.MaxValue.Ticks) time = new DateTime(ticks,DateTimeKind.Utc);
            yield return new BinEntry { Key=mod.Folder, Root=root, Backup=mod, Time=time,
                Title=mod.Name+"  v"+mod.Version+" · "+source };
        }
    }

    List<BinEntry> ReadBin()
    {
        var items = store.Trash().Select(k => new BinEntry { Key=k, Title=k.Substring(40), Time=PackStore.TrashTime(k) }).ToList();
        items.AddRange(ModBackups(Path.Combine(game.Root,"Mods"),"本地库"));
        foreach (var name in store.Names()) items.AddRange(ModBackups(store.ModsPath(name),"整合包 "+name));
        return items.OrderByDescending(i => i.Time).ToList();
    }

    static void CheckTree(DirectoryInfo d,bool nested=false)
    {
        foreach (var item in d.GetFileSystemInfos())
        {
            if ((item.Attributes & FileAttributes.ReparsePoint)!=0) throw new InvalidDataException("不支持链接目录");
            if (item is DirectoryInfo) CheckTree((DirectoryInfo)item,true);
            else if (item.Name.Equals("manifest.json",StringComparison.OrdinalIgnoreCase) && nested)
                throw new InvalidDataException("包含子模组，已取消");
        }
    }

    internal static string InstallZip(LocalMod mod,string zip,Func<string,bool> confirm,Action<string,string> replace=null)
    {
        var dir = new DirectoryInfo(mod.Folder);
        for (var p=dir;p!=null;p=p.Parent)
            if ((p.Attributes & FileAttributes.ReparsePoint)!=0) throw new InvalidDataException("不支持链接目录");
        if (dir.Parent==null || dir.Name.Equals("Mods",StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("请选择独立模组目录");
        CheckTree(dir);
        string token=Guid.NewGuid().ToString("N");
        string stage=Directory.CreateDirectory(Path.Combine(dir.Parent.FullName,".smm-stage-"+token)).FullName;
        string backup=BackupPath(dir.Parent.FullName);
        try
        {
            var next = ExtractMod(zip,stage);
            string folder = next.Folder;
            if (!String.Equals(next.Id,mod.Id,StringComparison.OrdinalIgnoreCase) || CompareRelease(mod.Version,next.Version)!="有可用更新")
                throw new InvalidDataException("模组 ID 不匹配或版本未提高");
            if (!confirm(next.Version)) return null;
            if (System.Diagnostics.Process.GetProcessesByName("StardewModdingAPI").Length>0) throw new IOException("请先退出 SMAPI");
            var current=ModScanner.Scan(mod.Folder).Mods.Single();
            if (current.Id!=mod.Id || current.Version!=mod.Version) throw new IOException("原模组已变化，请刷新");
            string config=Path.Combine(mod.Folder,"config.json");
            if (File.Exists(config)) File.Copy(config,Path.Combine(folder,"config.json"),true);
            Directory.Move(mod.Folder,backup);
            try { if (replace==null) Directory.Move(folder,mod.Folder); else replace(folder,mod.Folder); }
            catch
            {
                try { Directory.Move(backup,mod.Folder); }
                catch { throw new IOException("请从此目录恢复旧版："+backup); }
                throw;
            }
            return backup;
        }
        finally { if (Directory.Exists(stage)) Directory.Delete(stage,true); }
    }
}