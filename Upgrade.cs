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

    string DownloadMod(string id, LocalMod mod)
    {
        string api = "https://api.nexusmods.com/v1/games/stardewvalley/mods/" + id + "/files";
        var js = new JavaScriptSerializer();
        var files = js.Deserialize<Catalog>(FetchJson(api + ".json", nexusKey)).files
            .Where(f => f.category_name == "MAIN" && f.file_id > 0 && CompareRelease(mod.Version,f.version) == "有可用更新").ToArray();
        if (files.Length != 1) throw new InvalidDataException();
        string url = js.Deserialize<Mirror[]>(FetchJson(api + "/" + files[0].file_id + "/download_link.json", nexusKey))[0].URI;
        var uri = new Uri(url);
        if (uri.Scheme != "https" || !uri.Host.EndsWith(".nexusmods.com",StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
        var req = (System.Net.HttpWebRequest)System.Net.WebRequest.Create(uri);
        req.AllowAutoRedirect = false;
        req.Timeout = req.ReadWriteTimeout = 30000;
        req.UserAgent = "StardewModManager/0.1";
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

    async Task Upgrade()
    {
        var row = mods.SelectedItem as ModRow;
        if (row == null) throw new InvalidOperationException("请先选择模组");
        var mod = row.Mod;
        var source = mod.Sources.FirstOrDefault(s => System.Text.RegularExpressions.Regex.IsMatch(s,@"(?i)^Nexus:[0-9]+\z"));
        string zip = null;
        string id = source == null ? null : source.Substring(6);
        if (id != null && nexusKey != null && MessageBox.Show(Window,"从 Nexus 下载新版主文件？\nPremium 可直接下载，选「否」使用本地 ZIP。","更新 " + mod.Name,MessageBoxButton.YesNo)==MessageBoxResult.Yes)
        {
            Text("Status","正在获取更新…");
            try { zip = await Task.Run(()=> DownloadMod(id,mod)); }
            catch (Exception)
            {
                if (MessageBox.Show(Window,"无法直接下载或主文件不唯一。打开 N 网文件页下载后选择 ZIP？","手动下载",MessageBoxButton.YesNo)!=MessageBoxResult.Yes) return;
                System.Diagnostics.Process.Start("https://www.nexusmods.com/stardewvalley/mods/"+id+"?tab=files");
            }
        }
        bool temporary = zip != null;
        try
        {
            if (zip == null)
            {
                var picker = new Microsoft.Win32.OpenFileDialog { Filter="模组 ZIP|*.zip", Title="选择可信来源的新版模组" };
                if (picker.ShowDialog(Window)!=true) return;
                zip=picker.FileName;
            }
            string backup = await Task.Run(()=> InstallZip(mod,zip,v => Window.Dispatcher.Invoke<bool>(() =>
                MessageBox.Show(Window,mod.Name+"   "+mod.Version+" → "+v+"\n仅更新以下目录，保留 config.json，其他旧文件移入备份。请先退出游戏。\n"+mod.Folder,"确认安装可信模组",MessageBoxButton.OKCancel)==MessageBoxResult.OK)));
            if (backup == null) return;
            await ShowMods(pack);
            Dialog("更新完成","旧版备份位于\n"+backup,null,null);
        }
        finally { if (temporary) File.Delete(zip); }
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
        string backup=Path.Combine(dir.Parent.FullName,".smm-backup-"+token);
        try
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
            if (!String.Equals(next.Id,mod.Id,StringComparison.OrdinalIgnoreCase) || CompareRelease(mod.Version,next.Version)!="有可用更新")
                throw new InvalidDataException("模组 ID 不匹配或版本未提高");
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