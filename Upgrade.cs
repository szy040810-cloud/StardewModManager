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
        req.UserAgent = "StardewModManager/" + DisplayAppVersion.Substring(1);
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

    static LocalMod[] ExtractMods(string zip,string stage)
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
                dest=PackStore.LongPath(dest);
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
        if (Directory.GetFiles(PackStore.LongPath(stage),BundleMarker,SearchOption.AllDirectories).Length != 0 ||
            Directory.GetFiles(PackStore.LongPath(stage),ZhMarker,SearchOption.AllDirectories).Length != 0)
            throw new InvalidDataException("压缩包包含保留的管理器文件。");
        var scan = ModScanner.Scan(stage);
        if (scan.Errors.Count != 0) throw new InvalidDataException(scan.Errors[0]);
        if (scan.Duplicates.Count != 0) throw new InvalidDataException("压缩包内存在重复 ID：" + scan.Duplicates[0]);
        if (scan.Mods.Count == 0 || scan.Mods.Count != Directory.GetFiles(PackStore.LongPath(stage),"manifest.json",SearchOption.AllDirectories).Length)
            throw new InvalidDataException("压缩包缺少可用清单或包含隐藏模组。");
        foreach (var mod in scan.Mods)
        {
            if (mod.EntryDll == null) continue;
            string entry = mod.EntryDll;
            if (entry.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || !entry.EndsWith(".dll",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("主 DLL 文件名无效，请检查更新包。");
            var dll = new FileInfo(Path.Combine(mod.Folder,entry));
            if (!dll.Exists || dll.Length == 0)
                throw new InvalidDataException("更新包缺少主文件或文件为空：" + entry);
        }
        return scan.Mods.ToArray();
    }

    const string BundleMarker = ".smm-components.json";

    static string PrepareBundle(string stage,LocalMod[] parts)
    {
        string[] dirs = Directory.GetDirectories(stage);
        string source = dirs.Length == 1 && Directory.GetFiles(stage).Length == 0 ? dirs[0] : stage;
        if (Directory.GetFiles(source,BundleMarker,SearchOption.AllDirectories).Length != 0)
            throw new InvalidDataException("压缩包包含保留的管理器文件。");
        File.WriteAllText(Path.Combine(source,BundleMarker),new JavaScriptSerializer().Serialize(parts.Select(m=>m.Id).ToArray()));
        return source;
    }

    readonly List<string> recentFolders = new List<string>();
    string[] PickArchives(bool multiple,string title=null)
    {
        string state = Path.Combine(Path.GetDirectoryName(labelFile),"archive-directory.txt");
        string location = File.Exists(state) ? File.ReadAllText(state) : "";
        if (!Directory.Exists(location)) location = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads");
        var picker = new Microsoft.Win32.OpenFileDialog {
            Filter="模组 ZIP|*.zip", Multiselect=multiple, InitialDirectory=location,
            Title=title ?? (multiple ? "导入模组或汉化（可多选 ZIP）" : "选择可信来源的新版模组")
        };
        if (picker.ShowDialog(Window) != true) return new string[0];
        Directory.CreateDirectory(Path.GetDirectoryName(state));
        File.WriteAllText(state,Path.GetDirectoryName(picker.FileNames[0]));
        return picker.FileNames;
    }

    internal async Task ImportArchives(string[] paths)
    {
        if (paths.Length == 0 || pack != null || game == null) return;
        if (System.Diagnostics.Process.GetProcessesByName("StardewModdingAPI").Length > 0)
            throw new IOException("请先退出 SMAPI");
        var patches = new List<Translation>();
        var added = new List<string>();
        var errors = new List<string>();
        string root = Path.Combine(game.Root,"Mods");
        await Task.Run(() => {
            Directory.CreateDirectory(root);
            var ids = new HashSet<string>(ModScanner.Scan(root).Mods.Select(m => m.Id),StringComparer.OrdinalIgnoreCase);
            foreach (var file in paths)
            {
                try
                {
                    var zh=ReadTranslations(file);
                    if (zh.Length>0) patches.AddRange(zh);
                    else added.AddRange(AddArchive(root,file,ids,null,reason => errors.Add(Path.GetFileName(file)+" · "+reason)));
                }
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
            if (errors.Count == 0 && paths.Length == 1 && added.Count == 1 && mods.SelectedItem != null && ((ModRow)mods.SelectedItem).Mod.Folder == added[0])
                await OpenLabels();
        }
        string status = "已导入 " + added.Count + " 个模组";
        if (patches.Count>0)
        {
            if (rows.Count==0) errors.Add("请先安装模组本体，再导入汉化。");
            else
            {
                ShowZh(patches.ToArray(),null,(added.Count>0?status+"。":"")+String.Join("\n",errors));
                return;
            }
        }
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
                MessageBox.Show(Window,mod.Name+"   "+mod.Version+" → "+v+"\n更新所选模组及关联组件，保留 config.json，其他旧文件移入备份。请先退出游戏。\n"+mod.Folder,"确认安装可信模组",MessageBoxButton.OKCancel)==MessageBoxResult.OK)));
            if (backup == null) return;
            await RefreshUpdatedMod(mod);
            bool checkZh=ModScanner.Scan(backup).Mods.Any(m=>File.Exists(ZhFile(m.Folder)));
            Dialog("更新完成","旧版已加入回收站，可随时恢复。\n"+
                (checkZh?"请核对汉化是否兼容新版本，必要时点「汉化」更新补丁。\n":"")+backup,null,null);
        }
        finally { if (temporary) File.Delete(zip); }
    }

    static LocalMod[] ReadBundle(string path)
    {
        var marker = new FileInfo(Path.Combine(path,BundleMarker));
        if (!marker.Exists || marker.Length>2097152) throw new IOException("未找到组件关联，请从本地库更新原始多组件包。");
        for (var p=marker.Directory;p!=null;p=p.Parent)
            if ((p.Attributes & FileAttributes.ReparsePoint)!=0) throw new IOException("不支持链接目录");
        CheckTree(marker.Directory,false,true);
        var ids = new JavaScriptSerializer().Deserialize<string[]>(File.ReadAllText(marker.FullName));
        var scan = ModScanner.Scan(path);
        if (ids==null || ids.Length<2 || scan.Errors.Count!=0 || scan.Duplicates.Count!=0 || scan.Skipped.Count!=0 ||
            scan.Backups.Count!=0 || scan.BundleBackups.Count!=0 || scan.Removed.Count!=0 || !new HashSet<string>(ids,StringComparer.OrdinalIgnoreCase).SetEquals(scan.Mods.Select(m=>m.Id)))
            throw new InvalidDataException("组件目录有变化，请检查后重试。"+(scan.Errors.Count>0 ? "\n"+scan.Errors[0] : ""));
        return scan.Mods.ToArray();
    }

    internal async Task RefreshUpdatedMod(LocalMod prior)
    {
        Get<CheckBox>("OnlyUpdates").IsChecked=false;
        await ShowMods(pack);
        var match=rows.SingleOrDefault(r => SameLocation(r.Mod,prior));
        if (match==null) throw new IOException("未能在原目录重新定位模组，请重新扫描："+prior.Folder);
        if (!mods.Items.Contains(match))
        {
            Get<CheckBox>("Unassigned").IsChecked=false;
            FilterRows();
        }
        mods.SelectedItem=match;
        mods.ScrollIntoView(match);
        Describe();
    }

    static bool SameLocation(LocalMod a,LocalMod b)
    {
        return String.Equals(a.Id,b.Id,StringComparison.OrdinalIgnoreCase) &&
            String.Equals(a.Folder,b.Folder,StringComparison.OrdinalIgnoreCase);
    }

    static void VerifyInstalled(string root,LocalMod[] previous,LocalMod[] incoming)
    {
        var scan=ModScanner.Scan(root);
        var expected=incoming.ToDictionary(m=>m.Id,StringComparer.OrdinalIgnoreCase);
        if (scan.Errors.Count!=0 || scan.Mods.Count!=previous.Length ||
            previous.Any(old=>!scan.Mods.Any(m=>SameLocation(old,m) && m.Version==expected[old.Id].Version)))
            throw new IOException("更新后模组 ID、版本或目录不匹配，已取消替换。");
    }

    static void AlignComponents(string original,string incoming,string prepared,LocalMod[] old,
        Dictionary<string,LocalMod> byId)
    {
        // Stage all moves first: a release may exchange two component directory names.
        string hold=Path.Combine(incoming,".smm-layout-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(hold);
        for (int i=0;i<old.Length;i++)
        {
            string path=incoming+byId[old[i].Id].Folder.Substring(prepared.Length);
            Directory.Move(path,Path.Combine(hold,i.ToString()));
        }
        for (int i=0;i<old.Length;i++)
        {
            string target=incoming+old[i].Folder.Substring(original.Length);
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            if (Directory.Exists(target)) Directory.Delete(target,false);
            Directory.Move(Path.Combine(hold,i.ToString()),target);
            CarryTranslation(old[i],target);
            string config=Path.Combine(old[i].Folder,"config.json");
            if (File.Exists(config)) File.Copy(config,Path.Combine(target,"config.json"),true);
        }
        Directory.Delete(hold,false);
    }

    static void SwapBundle(string current,string incoming,string backup,Action<string,string> replace,Action verify=null)
    {
        Directory.Move(current,backup);
        bool moved=false;
        try
        {
            if (replace==null) Directory.Move(incoming,current); else replace(incoming,current);
            moved=true;
            if (verify!=null) verify();
        }
        catch
        {
            try {
                if (moved && Directory.Exists(current)) Directory.Move(current,incoming);
                Directory.Move(backup,current);
            }
            catch { throw new IOException("请从此目录恢复旧版："+backup); }
            throw;
        }
    }

    static string UpdateBundle(LocalMod mod,string stage,string preparedGroup,LocalMod[] parts,Func<string,bool> confirm,Action<string,string> replace)
    {
        var group = new DirectoryInfo(mod.Folder).Parent;
        while (group!=null && !group.Name.Equals("Mods",StringComparison.OrdinalIgnoreCase) && !File.Exists(Path.Combine(group.FullName,BundleMarker)))
            group=group.Parent;
        if (group==null || group.Parent==null || group.Name.Equals("Mods",StringComparison.OrdinalIgnoreCase))
            throw new IOException("请在本地模组库中更新原始多组件包。");
        string prepared=preparedGroup;
        string incoming=Path.Combine(group.Parent.FullName,".smm-stage-"+Guid.NewGuid().ToString("N"));
        Directory.Move(prepared,incoming);
        try
        {
            if (Directory.Exists(stage)) Directory.Delete(PackStore.LongPath(stage),true);
            var old=ReadBundle(group.FullName);
            var byId=parts.ToDictionary(m=>m.Id,StringComparer.OrdinalIgnoreCase);
            if (old.Length!=parts.Length || old.Any(m=>!byId.ContainsKey(m.Id)) ||
                !old.Any(m=>m.Folder==mod.Folder && m.Id==mod.Id && m.Version==mod.Version))
                throw new InvalidDataException("组件清单不匹配，未更新。");
            bool changed=false;
            foreach (var prior in old)
            {
                var next=byId[prior.Id];
                if (prior.Version!=next.Version)
                {
                    if (CompareRelease(prior.Version,next.Version)!="有可用更新") throw new InvalidDataException("无法确认组件版本或发生降级。");
                    changed=true;
                }
            }
            if (!changed) throw new InvalidDataException("组件版本未提高。");
            if (!confirm(byId[mod.Id].Version+"\n将一起更新 "+old.Length+" 个组件："+String.Join("、",old.Select(m=>m.Id)))) return null;
            if (System.Diagnostics.Process.GetProcessesByName("StardewModdingAPI").Length>0) throw new IOException("请先退出 SMAPI");
            AlignComponents(group.FullName,incoming,prepared,old,byId);
            string backup=BackupPath(group.Parent.FullName);
            SwapBundle(group.FullName,incoming,backup,replace,()=>VerifyInstalled(group.FullName,old,parts));
            return backup;
        }
        finally { if (Directory.Exists(incoming)) Directory.Delete(PackStore.LongPath(incoming),true); }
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
        public LocalMod[] Removed;

        public void Apply(bool purge)
        {
            var scan = ModScanner.Scan(Root);
            if (Removed!=null) { RestoreRemoved(this,scan,purge); return; }
            if (scan.BundleBackups.Contains(Key))
            {
                var bundle=ReadBundle(Key);
                if (!bundle.Any(m=>m.Id==Backup.Id && m.Version==Backup.Version)) throw new IOException("备份已变化。");
                if (purge) { Directory.Delete(PackStore.LongPath(Key),true); return; }
                if (System.Diagnostics.Process.GetProcessesByName("StardewModdingAPI").Length>0) throw new IOException("请先退出 SMAPI");
                var ids=new HashSet<string>(bundle.Select(m=>m.Id),StringComparer.OrdinalIgnoreCase);
                var matches=scan.Mods.Where(m=>ids.Contains(m.Id)).ToArray();
                var baseDir=Path.GetDirectoryName(Key);
                var groups=Directory.GetDirectories(baseDir).Where(d=>!Path.GetFileName(d).StartsWith(".") &&
                    File.Exists(Path.Combine(d,BundleMarker)) && matches.All(m=>m.Folder.StartsWith(d+"\\",StringComparison.OrdinalIgnoreCase))).ToArray();
                if (groups.Length!=1 || matches.Length!=ids.Count || !ids.SetEquals(ReadBundle(groups[0]).Select(m=>m.Id)))
                    throw new IOException("未找到唯一匹配的组件包，未恢复。");
                SwapBundle(groups[0],Key,BackupPath(baseDir),null);
                return;
            }
            var saved = scan.Backups.SingleOrDefault(m => m.Folder == Key && m.Id == Backup.Id && m.Version == Backup.Version);
            if (saved == null) throw new IOException("备份已变化，请重新打开回收站。");
            var dir = new DirectoryInfo(Key);
            for (var parent=dir; parent!=null; parent=parent.Parent)
                if ((parent.Attributes & FileAttributes.ReparsePoint)!=0) throw new IOException("不支持链接目录");
            CheckTree(dir);
            if (purge) { Directory.Delete(PackStore.LongPath(Key),true); return; }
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
        var scan=ModScanner.Scan(root);
        foreach (var entry in RemovedEntries(root,scan,source)) yield return entry;
        foreach (var key in scan.BundleBackups)
        {
            var group=ModScanner.Scan(key).Mods;
            if (group.Count==0) continue;
            long ticks;
            DateTime when=DateTime.MinValue;
            if (long.TryParse(Path.GetFileName(key).Substring(".smm-backup-".Length).Split('-')[0],out ticks) &&
                ticks>0 && ticks<=DateTime.MaxValue.Ticks) when=new DateTime(ticks,DateTimeKind.Utc);
            yield return new BinEntry { Key=key, Root=root, Backup=group[0], Time=when,
                Title=group[0].Name+" v"+group[0].Version+" · "+group.Count+" 个组件 · "+source };
        }
        foreach (var mod in scan.Backups)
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

    static void CheckTree(DirectoryInfo d,bool nested=false,bool bundle=false)
    {
        foreach (var item in d.GetFileSystemInfos())
        {
            if ((item.Attributes & FileAttributes.ReparsePoint)!=0) throw new InvalidDataException("不支持链接目录");
            if (item is DirectoryInfo) CheckTree((DirectoryInfo)item,true,bundle);
            else if (item.Name.Equals("manifest.json",StringComparison.OrdinalIgnoreCase) && nested && !bundle)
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
            var parent=BundleRoot(dir);
            var scope=parent==null ? dir.Parent : parent.Parent;
            var scan=ModScanner.Scan(scope.FullName);
            var outside=new HashSet<string>(scan.Mods.Where(m=>parent==null
                ? !String.Equals(m.Id,mod.Id,StringComparison.OrdinalIgnoreCase)
                : !m.Folder.StartsWith(parent.FullName+"\\",StringComparison.OrdinalIgnoreCase)).Select(m=>m.Id),StringComparer.OrdinalIgnoreCase);
            var plan=PlanArchive(zip,stage,parent==null ? null : Path.Combine(parent.FullName,BundleMarker),scope.FullName,outside);
            var selected=plan.SingleOrDefault(g=>g.Parts.Any(m=>String.Equals(m.Id,mod.Id,StringComparison.OrdinalIgnoreCase)));
            if (selected==null) throw new InvalidDataException("ZIP 中没有所选模组。");
            var parts=selected.Parts;
            if (parts.Length>1) return UpdateBundle(mod,stage,selected.Source,parts,confirm,replace);
            if (parent!=null) throw new IOException("请使用包含全部关联组件的 ZIP 更新。");
            var next = parts[0];
            string folder = next.Folder;
            if (!String.Equals(next.Id,mod.Id,StringComparison.OrdinalIgnoreCase) || CompareRelease(mod.Version,next.Version)!="有可用更新")
                throw new InvalidDataException("模组 ID 不匹配或版本未提高");
            if (!confirm(next.Version)) return null;
            if (System.Diagnostics.Process.GetProcessesByName("StardewModdingAPI").Length>0) throw new IOException("请先退出 SMAPI");
            var current=ModScanner.Scan(mod.Folder).Mods.Single();
            if (current.Id!=mod.Id || current.Version!=mod.Version) throw new IOException("原模组已变化，请刷新");
            CarryTranslation(current,folder);
            string config=Path.Combine(mod.Folder,"config.json");
            if (File.Exists(config)) File.Copy(config,Path.Combine(folder,"config.json"),true);
            SwapBundle(mod.Folder,folder,backup,replace,()=>VerifyInstalled(mod.Folder,new[]{current},parts));
            return backup;
        }
        finally { if (Directory.Exists(stage)) Directory.Delete(PackStore.LongPath(stage),true); }
    }
}