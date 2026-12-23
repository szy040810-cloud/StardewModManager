using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

partial class Manager
{
    // All destinations are fixed relative to a freshly checked mod, never supplied by a ZIP or a marker.
    const string ZhMarker=".smm-zh.json";
    const int MaxZhBytes=16*1024*1024;
    static string ZhFile(string folder) { return Path.Combine(folder,"i18n","zh.json"); }
    static string ZhMeta(string folder) { return Path.Combine(folder,ZhMarker); }

    internal class Translation
    {
        public string Source, Folder;
        public byte[] Data;
        public LocalMod Target;
    }

    class PatchRecord
    {
        public string Id, Version, Original, Digest;
    }

    static JavaScriptSerializer JsonReader()
    {
        return new JavaScriptSerializer { MaxJsonLength=MaxZhBytes*2, RecursionLimit=12 };
    }

    internal static HashSet<string> TranslationKeys(byte[] data)
    {
        try
        {
            string json=new UTF8Encoding(false,true).GetString(data).TrimStart('\uFEFF');
            var map=JsonReader().DeserializeObject(ModScanner.Clean(json)) as Dictionary<string,object>;
            if (map==null || map.Count==0 || map.Values.Any(v=>!(v is string))) throw new FormatException();
            return new HashSet<string>(map.Keys,StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception e) { throw new InvalidDataException("汉化文件应为 UTF-8 编码的非空 JSON 文本词典。",e); }
    }

    // A package containing a manifest always goes through normal mod validation.
    internal static Translation[] ReadTranslations(string zip)
    {
        using (var archive=ZipFile.OpenRead(zip))
        {
            if (archive.Entries.Count>10000) throw new InvalidDataException("ZIP 文件过多。");
            if (archive.Entries.Any(e=>String.Equals(e.FullName.Replace('\\','/').Split('/').Last(),"manifest.json",StringComparison.OrdinalIgnoreCase)))
                return new Translation[0];
            var parts=new List<Translation>();
            var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long total=0;
            foreach (var e in archive.Entries)
            {
                string path=e.FullName.Replace('\\','/');
                string[] p=path.Split('/');
                if (p.Length<2 || !p[p.Length-2].Equals("i18n",StringComparison.OrdinalIgnoreCase) ||
                    !p.Last().Equals("zh.json",StringComparison.OrdinalIgnoreCase) || p[0]=="__MACOSX") continue;
                if (p.Any(x=>x=="" || x.EndsWith(".") || x.EndsWith(" ") || x.IndexOfAny(Path.GetInvalidFileNameChars())>=0)
                    || !paths.Add(path)) throw new InvalidDataException("汉化文件路径无效或重复。");
                total+=e.Length;
                if (e.Length>MaxZhBytes || total>MaxZhBytes*2 || parts.Count>=64) throw new InvalidDataException("汉化包过大。");
                var data=new byte[(int)e.Length];
                using (var stream=e.Open())
                {
                    int pos=0,n;
                    while (pos<data.Length && (n=stream.Read(data,pos,data.Length-pos))>0) pos+=n;
                    if (pos!=data.Length || stream.ReadByte()!=-1) throw new InvalidDataException("汉化文件大小异常。");
                }
                TranslationKeys(data);
                parts.Add(new Translation { Source=Path.GetFileName(zip)+"  ·  "+path, Folder=p.Length>=3?p[p.Length-3]:"", Data=data });
            }
            return parts.ToArray();
        }
    }

    internal static LocalMod MatchTranslation(Translation part,IEnumerable<LocalMod> library)
    {
        if (String.IsNullOrEmpty(part.Folder)) return null;
        var matches=library.Where(m=>new[]{Path.GetFileName(m.Folder),m.Id}
            .Contains(part.Folder,StringComparer.OrdinalIgnoreCase)).ToArray();
        if (matches.Length==0) matches=library.Where(m=>String.Equals(m.Name,part.Folder,StringComparison.OrdinalIgnoreCase)).ToArray();
        return matches.Length==1 ? matches[0] : null;
    }

    static string Digest(byte[] data)
    {
        using (var sha=System.Security.Cryptography.SHA256.Create()) return Convert.ToBase64String(sha.ComputeHash(data));
    }

    static void CheckZhPaths(string folder)
    {
        for (var d=new DirectoryInfo(folder);d!=null;d=d.Parent)
            if ((d.Attributes & FileAttributes.ReparsePoint)!=0) throw new IOException("汉化不支持链接目录。");
        foreach (var path in new[]{Path.Combine(folder,"i18n"),ZhFile(folder),ZhMeta(folder)})
        {
            try
            {
                if ((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0) throw new IOException("汉化不支持链接文件或目录。");
            }
            catch (FileNotFoundException) {}
            catch (DirectoryNotFoundException) {}
        }
    }

    static byte[] ReadPatchFile(string path,int limit)
    {
        var file=new FileInfo(path);
        if (!file.Exists) return null;
        if (file.Length>limit) throw new IOException("汉化文件过大，请手动核对。");
        return File.ReadAllBytes(path);
    }

    static PatchRecord ReadRecord(LocalMod mod,byte[] metadata,byte[] current)
    {
        if (metadata==null) return null;
        var info=JsonReader().Deserialize<PatchRecord>(Encoding.UTF8.GetString(metadata));
        if (info==null || !String.Equals(info.Id,mod.Id,StringComparison.OrdinalIgnoreCase) ||
            String.IsNullOrEmpty(info.Version) || current==null || info.Digest!=Digest(current))
            throw new IOException("汉化文件已被修改或丢失，请先备份并检查 "+mod.Folder);
        return info;
    }

    internal static string ZhStatus(LocalMod mod)
    {
        try
        {
            CheckZhPaths(mod.Folder);
            if (!File.Exists(ZhMeta(mod.Folder))) return File.Exists(ZhFile(mod.Folder))?"有中文":"";
            var info=ReadRecord(mod,ReadPatchFile(ZhMeta(mod.Folder),MaxZhBytes*2),ReadPatchFile(ZhFile(mod.Folder),MaxZhBytes));
            if (info==null) return "汉化异常";
            return info.Version==mod.Version ? "已汉化" : "汉化待核对";
        }
        catch { return "汉化异常"; }
    }

    static byte[] EncodeRecord(LocalMod mod,byte[] data,byte[] original,string version)
    {
        return Encoding.UTF8.GetBytes(JsonReader().Serialize(new PatchRecord {
            Id=mod.Id, Version=version, Digest=Digest(data), Original=original==null ? null : Convert.ToBase64String(original) }));
    }

    static void WritePatchFile(string path,byte[] data)
    {
        if (data==null) { File.Delete(path); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllBytes(tmp,data);
            if (File.Exists(path)) File.Replace(tmp,path,null);
            else File.Move(tmp,path);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    // Validate all components first, then restore each completed write if a later one fails.
    internal static void ApplyTranslations(Translation[] parts,bool remove=false)
    {
        if (System.Diagnostics.Process.GetProcessesByName("StardewModdingAPI").Length>0) throw new IOException("请先退出 SMAPI。");
        if (parts.Length==0 || parts.Any(t=>t.Target==null)) throw new IOException("请为每份汉化选择对应的模组。");
        var changes=new List<Action>();
        var undo=new Stack<Action>();
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Action<string,byte[],byte[]> stage=(path,before,after)=>changes.Add(()=>{
            WritePatchFile(path,after);
            undo.Push(()=>WritePatchFile(path,before));
        });
        foreach (var part in parts)
        {
            var m=part.Target;
            if (!seen.Add(m.Folder)) throw new IOException("多份汉化指向同一目录，请检查选择。");
            CheckZhPaths(m.Folder);
            if (!ModScanner.Scan(m.Folder).Mods.Any(x=>SameLocation(m,x) && m.Version==x.Version))
                throw new IOException("模组已变化，请重新扫描。");
            var current=ReadPatchFile(ZhFile(m.Folder),MaxZhBytes);
            var meta=ReadPatchFile(ZhMeta(m.Folder),MaxZhBytes*2);
            var previous=ReadRecord(m,meta,current);
            if (remove && previous==null) throw new IOException("仅可卸载通过管理器安装的汉化。");
            var original=previous==null ? current : previous.Original==null ? null : Convert.FromBase64String(previous.Original);
            if (!remove) TranslationKeys(part.Data);
            stage(ZhFile(m.Folder),current,remove ? original : part.Data);
            stage(ZhMeta(m.Folder),meta,remove ? null : EncodeRecord(m,part.Data,original,m.Version));
        }
        try { foreach (var write in changes) write(); }
        catch
        {
            bool failed=false;
            while (undo.Count!=0) { try { undo.Pop()(); } catch { failed=true; } }
            if (failed) throw new IOException("部分汉化未能还原，请检查对应的 i18n 目录。");
            throw;
        }
    }

    // Stage the old translation over the new version's own Chinese file, never its old backup.
    static void CarryTranslation(LocalMod prior,string target)
    {
        var current=ReadPatchFile(ZhFile(prior.Folder),MaxZhBytes);
        var info=ReadRecord(prior,ReadPatchFile(ZhMeta(prior.Folder),MaxZhBytes*2),current);
        if (current==null) return;
        var native=ReadPatchFile(ZhFile(target),MaxZhBytes);
        if (info==null && native!=null) return;
        WritePatchFile(ZhFile(target),current);
        if (info!=null) WritePatchFile(ZhMeta(target),EncodeRecord(prior,current,native,info.Version));
    }

    readonly List<ComboBox> zhSelectors=new List<ComboBox>();
    Translation[] pendingZh;
    LocalMod selectedZh;
    LocalMod[] zhChoices;

    void CloseZh()
    {
        Window.Title=Window.Title.Replace(" · 汉化预览","");
        Visible("ZhLayer",false);
        Get<Grid>("Shell").IsEnabled=true;
        Get<StackPanel>("ZhRows").Children.Clear();
        zhSelectors.Clear();
        pendingZh=null;
        selectedZh=null;
        zhChoices=null;
        Text("Status","就绪");
    }

    internal static string CheckCoverage(LocalMod mod,byte[] data)
    {
        try
        {
            CheckZhPaths(mod.Folder);
            string path=Path.Combine(mod.Folder,"i18n","default.json");
            if ((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0) throw new IOException();
            var keys=TranslationKeys(ReadPatchFile(path,MaxZhBytes));
            int total=keys.Count;
            keys.IntersectWith(TranslationKeys(data));
            if (keys.Count==0) return "没有匹配的原文条目，请检查是否选错模组。";
            return "匹配原文 "+keys.Count+" / "+total+" 条"+(total==keys.Count?"":"，缺少 "+(total-keys.Count)+" 条，请核对版本。");
        }
        catch { return "无法核对原文条目，请手动确认版本。"; }
    }

    async void UpdateZhPreview(ComboBox picker,TextBlock message,Translation part)
    {
        int n=picker.SelectedIndex-1;
        message.Text=n<0 ? "请选择目标后再安装。" : "正在核对原文…";
        if (n<0) return;
        var target=zhChoices[n];
        string result=await Task.Run(()=>CheckCoverage(target,part.Data));
        if (picker.SelectedIndex==n+1 && zhSelectors.Contains(picker)) message.Text=result;
    }

    void ShowZh(Translation[] parts,LocalMod selected,string notice="")
    {
        var panel=Get<StackPanel>("ZhRows");
        panel.Children.Clear();
        zhSelectors.Clear();
        pendingZh=parts;
        selectedZh=selected;
        zhChoices=rows.Select(r=>r.Mod).OrderBy(m=>m.Name).ToArray();
        if (zhChoices.Length==0) throw new IOException("请先安装模组本体，再导入汉化。");
        bool preview=parts!=null;
        string scope=pack==null ? "本地模组库" : "整合包「"+pack+"」";
        Text("ZhTitle",preview ? "确认汉化目标" : "汉化管理");
        Text("ZhHint",scope+"  ·  仅修改当前库中的模组，其他整合包不受影响。\n"+
            (preview ? "只安装 i18n/zh.json，忽略其他文件。请核对目标与版本，已有中文将备份。" :
             selected.Name+"  ·  "+selected.Version+"\n"+selected.Folder+"\n"+
             (File.Exists(ZhMeta(selected.Folder)) ? "卸载会恢复安装汉化前的中文文件。更新本体后，请核对汉化版本。" :
             "选择含 i18n/zh.json 的汉化 ZIP。安装后可在这里更新或卸载。"))+
            (notice==""?"":"\n"+notice));
        if (preview)
        {
            foreach (var t in parts)
            {
                var target=MatchTranslation(t,zhChoices);
                if (target==null && parts.Length==1 && t.Folder=="") target=selected;
                panel.Children.Add(new TextBlock { Text=t.Source,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,4) });
                var style=Get<ComboBox>("Filter");
                var picker=new ComboBox { Height=34,MaxDropDownHeight=220,Template=style.Template,ItemContainerStyle=style.ItemContainerStyle };
                picker.Items.Add("未唯一匹配，请选择对应模组…");
                foreach(var m in zhChoices)
                {
                    var label=Path.GetFileName(m.Folder)+"  ·  "+m.Version+"  ·  "+m.Id;
                    picker.Items.Add(new ComboBoxItem { Content=label,ToolTip=m.Folder });
                }
                picker.SelectedIndex=Array.IndexOf(zhChoices,target)+1;
                panel.Children.Add(picker);
                zhSelectors.Add(picker);
                var message=new TextBlock { FontSize=12,Margin=new Thickness(0,4,0,4),TextWrapping=TextWrapping.Wrap };
                panel.Children.Add(message);
                picker.SelectionChanged+=delegate {
                    Btn("ZhApply").IsEnabled=zhSelectors.All(x=>x.SelectedIndex>0);
                    UpdateZhPreview(picker,message,t);
                };
                UpdateZhPreview(picker,message,t);
            }
        }
        Btn("ZhApply").IsEnabled=zhSelectors.All(x=>x.SelectedIndex>0);
        Visible("ZhApply",preview);
        Visible("ZhPick",!preview);
        Visible("ZhRemove",!preview && File.Exists(ZhMeta(selected.Folder)));
        Get<Grid>("Shell").IsEnabled=false;
        Visible("ZhLayer",true);
        Text("Status",preview?"请确认汉化对应的模组":"汉化管理");
    }

    async Task CommitZh(bool uninstall)
    {
        Translation[] work=pendingZh;
        if (uninstall) work=new[]{new Translation{ Target=selectedZh }};
        else
        {
            for(int i=0;i<work.Length;i++)
            {
                int n=zhSelectors[i].SelectedIndex-1;
                work[i].Target=n<0 ? null : zhChoices[n];
            }
        }
        await Task.Run(()=>ApplyTranslations(work,uninstall));
        CloseZh();
        var changed=rows.Where(r=>work.Any(t=>SameLocation(t.Target,r.Mod))).ToArray();
        var statuses=await Task.Run(()=>changed.Select(r=>ZhStatus(r.Mod)).ToArray());
        for(int i=0;i<changed.Length;i++) changed[i].Chinese=statuses[i];
        mods.Items.Refresh();
        Describe();
        Text("Status",uninstall?"已卸载汉化并还原原有中文文件。":"已安装汉化，共 "+work.Length+" 个组件。");
    }

    internal async Task PreviewTranslation(string path,LocalMod selected)
    {
        var parts=await Task.Run(()=>ReadTranslations(path));
        if (parts.Length==0) throw new InvalidDataException("请使用「导入模组」安装本体。汉化预览只接受不含 manifest.json、包含 i18n/zh.json 的 ZIP。");
        ShowZh(parts,selected);
        Window.Title=Window.Title+" · 汉化预览";
    }

    void WireZh()
    {
        Btn("ZhManage").Click+=delegate {
            var row=mods.SelectedItem as ModRow;
            if (row==null) { Text("Status","请先选择模组"); return; }
            ShowZh(null,row.Mod);
        };
        Btn("ZhClose").Click+=delegate { CloseZh(); };
        Btn("ZhPick").Click+=delegate { Run(async delegate {
            string path=PickArchives(false,"选择汉化 ZIP").FirstOrDefault();
            if (path==null) { Text("Status","汉化管理"); return; }
            await PreviewTranslation(path,selectedZh);
        }); };
        Btn("ZhApply").Click+=delegate { Run(()=>CommitZh(false)); };
        Btn("ZhRemove").Click+=delegate { Run(()=>CommitZh(true)); };
    }
}