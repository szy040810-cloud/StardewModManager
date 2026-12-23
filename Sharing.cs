using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Web.Script.Serialization;

partial class Manager
{
    internal class ShareItem
    {
        public string Id, Name, Version, Nexus, Alias;
        public string[] Tags;
    }
    internal class ShareData
    {
        public string Name;
        public ShareItem[] Mods;
    }
    internal Func<string,string,string> MockShareDownload = null;
    bool addedShared;
    ShareData pendingPack;
    readonly List<ShareItem> needed = new List<ShareItem>();
    readonly Dictionary<string,string> shareErrors = new Dictionary<string,string>();

    void WriteLabels(Dictionary<string,string[]> updated)
    {
            string temp = labelFile + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(temp, new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(updated));
                if (File.Exists(labelFile)) File.Replace(temp, labelFile, null);
                else File.Move(temp, labelFile);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal string EncodePack(string name)
    {
        var data = new ShareData { Name=name, Mods=store.Inspect(name).Mods.Select(m => {
            var meta = LabelFor(m.Id);
            var key = m.Sources.FirstOrDefault(k => System.Text.RegularExpressions.Regex.IsMatch(k,@"(?i)^Nexus:[0-9]{1,10}\z"));
            return new ShareItem { Name=m.Name, Id=m.Id, Version=m.Version, Nexus=key == null ? "" : key.Substring(6),
                Alias=meta[0], Tags=meta.Skip(1).Where(v=>v!="").ToArray() };
        }).ToArray() };
        return data.Mods.Length == 0 ? null : EncodeData(data);
    }

    internal static string EncodeData(ShareData data)
    {
        byte[] raw = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(data));
        using (var buffer = new MemoryStream())
        {
            using (var gz = new GZipStream(buffer,CompressionMode.Compress,true)) gz.Write(raw,0,raw.Length);
            string code = "SMM1-" + Convert.ToBase64String(buffer.ToArray());
            DecodePack(code);
            return code;
        }
    }

    static bool CleanField(string value,int max)
    {
        return value != null && value.Length <= max && !value.Any(Char.IsControl);
    }

    internal static ShareData DecodePack(string code)
    {
        try
        {
            if (code.Length > 200000 || !code.StartsWith("SMM1-",StringComparison.Ordinal)) throw new InvalidDataException();
            using (var gz = new GZipStream(new MemoryStream(Convert.FromBase64String(code.Substring(5))),CompressionMode.Decompress))
            using (var raw = new MemoryStream())
            {
                var buf = new byte[8192];
                int n;
                while ((n=gz.Read(buf,0,buf.Length))>0)
                {
                    if (raw.Length+n > 1048576) throw new InvalidDataException();
                    raw.Write(buf,0,n);
                }
                var data = new JavaScriptSerializer { RecursionLimit=8 }.Deserialize<ShareData>(Encoding.UTF8.GetString(raw.ToArray()));
                if (!CleanField(data.Name,48) || data.Mods.Length==0 || data.Mods.Length>1000) throw new InvalidDataException();
                var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var m in data.Mods)
                    if (!CleanField(m.Id,200) || String.IsNullOrWhiteSpace(m.Id) || !ids.Add(m.Id) ||
                        !CleanField(m.Name,200) || !CleanField(m.Alias,128) || !CleanField(m.Version,64) ||
                        !System.Text.RegularExpressions.Regex.IsMatch(m.Nexus,@"^[0-9]{0,10}\z") ||
                        m.Tags.Length>100 || m.Tags.Any(tag=>!CleanField(tag,30))) throw new InvalidDataException();
                return data;
            }
        }
        catch (Exception ex)
        {
            if (ex is OutOfMemoryException) throw;
            throw new InvalidDataException("分享码无效、内容超限或版本不支持，请检查是否复制完整。");
        }
    }

    void OpenShare(string name)
    {
        bool exporting = name != null;
        string code = exporting ? EncodePack(name) : "";
        if (code == null)
        {
            Dialog("暂时无法分享","「"+name+"」还是空包。请先添加模组，再生成分享码。",null,null);
            return;
        }
        pendingPack = null;
        addedShared=false;
        shareErrors.Clear();
        Get<StackPanel>("ShareRows").Children.Clear();
        Text("ShareTitle", exporting ? "分享「"+name+"」" : "导入整合包");
        Text("ShareHelp",exporting ? "包含模组清单、版本、N 网编号、备注及标签。请检查私人备注后再分享。未包含模组文件、配置、存档或密钥。" :
            "粘贴 SMM1- 开头的分享码。仅导入可信来源，解析时不会下载或安装。");
        Text("ShareHint","");
        var input = Get<TextBox>("ShareCode");
        input.Text = code;
        input.IsReadOnly = exporting;
        Visible("ShareCopy",exporting);
        Visible("SharePreview",!exporting);
        foreach (var id in new[]{"ShareAuto","ShareFinish","ShareNameLine","ShareScroll"}) Visible(id,false);
        Get<Grid>("Shell").IsEnabled=false;
        Visible("ShareLayer",true);
        input.Focus();
        input.SelectAll();
    }

    void CloseShare()
    {
        pendingPack=null;
        Get<TextBox>("ShareCode").Clear();
        Visible("ShareLayer",false);
        Get<Grid>("Shell").IsEnabled=true;
    }

    void WireSharing()
    {
        Btn("ImportPack").Click += delegate { OpenShare(null); };
        Btn("ShareClose").Click += delegate {
            CloseShare();
            if (addedShared && pack == null) Run(() => ShowMods(null));
        };
        Btn("ShareCopy").Click += delegate {
            try { Clipboard.SetText(Get<TextBox>("ShareCode").Text); Text("ShareHint","分享码已复制"); }
            catch { Text("ShareHint","无法写入剪贴板，请选中分享码后按 Ctrl+C。"); }
        };
        Btn("SharePreview").Click += delegate { Run(async () => {
            var input=Get<TextBox>("ShareCode");
            pendingPack=DecodePack(input.Text.Trim());
            input.IsReadOnly=true;
            Get<TextBox>("ShareName").Text=pendingPack.Name;
            Visible("SharePreview",false);
            foreach (var id in new[]{"ShareFinish","ShareNameLine","ShareScroll"}) Visible(id,true);
            Text("ShareHelp","已有模组使用本机版本。缺失项可逐个打开 N 网后选择 ZIP，下载的模组会加入本地库，关闭窗口后仍保留。导入会合并全局标签，优先保留本机备注。");
            await RefreshShare();
        }); };
        Btn("ShareAuto").Click += delegate { Run(AutoShare); };
        Btn("ShareFinish").Click += delegate { Run(async () => {
            string target=Get<TextBox>("ShareName").Text.Trim();
            var data=pendingPack;
            await Task.Run(()=> {
                var updated=ReadLabels(labelFile);
                foreach (var item in data.Mods)
                {
                    string[] old;
                    if (!updated.TryGetValue(item.Id,out old)) old=new[]{"",""};
                    string alias=old[0]=="" ? item.Alias : old[0];
                    var tags=old.Skip(1).Concat(item.Tags).Where(v=>v!="").Distinct(StringComparer.OrdinalIgnoreCase);
                    if (alias!="" || tags.Any()) updated[item.Id]=new[]{alias}.Concat(tags.DefaultIfEmpty("")).ToArray();
                }
                store.Create(target,data.Mods.Select(m=>m.Id));
                try { WriteLabels(updated); }
                catch { store.Archive(target); throw; }
            });
            CloseShare();
            await ShowMods(target);
            Text("Status","已导入「"+target+"」，请在启动前核对模组版本。");
        }); };
    }

    async Task RefreshShare()
    {
        var local=await Task.Run(()=>store.Library().Mods.ToLookup(m=>m.Id,StringComparer.OrdinalIgnoreCase));
        var panel=Get<StackPanel>("ShareRows");
        panel.Children.Clear();
        needed.Clear();
        int conflicts=0;
        foreach (var item in pendingPack.Mods)
        {
            var matches=local[item.Id].ToArray();
            if (matches.Length>1) conflicts++;
            string state=matches.Length==0 ? "缺失" : matches.Length>1 ? "本地 ID 重复" : "本地 "+matches[0].Version;
            var line=new DockPanel { Margin=new Thickness(0,4,6,4) };
            if (matches.Length==0)
            {
                needed.Add(item);
                var pick=new Button {Content="选择 ZIP",Margin=new Thickness(5,0,0,0)};
                DockPanel.SetDock(pick,Dock.Right);
                line.Children.Add(pick);
                pick.Click+=delegate { Run(async ()=> {
                    var zip=PickArchives(false).FirstOrDefault();
                    if (zip==null) return;
                    await Task.Run(()=>InstallShared(item,zip));
                    await RefreshShare();
                }); };
                if (item.Nexus!="")
                {
                    var link=new Button {Content="N 网 "+item.Nexus};
                    DockPanel.SetDock(link,Dock.Right);
                    line.Children.Add(link);
                    link.Click+=delegate {
                        try { System.Diagnostics.Process.Start("https://www.nexusmods.com/stardewvalley/mods/"+item.Nexus+"?tab=files"); }
                        catch { Text("ShareHint","无法打开浏览器，请手动下载。"); }
                    };
                }
            }
            string error;
            if (shareErrors.TryGetValue(item.Id,out error) && matches.Length==0) state+=" · "+error;
            line.Children.Add(new TextBlock {Text=item.Name+" "+item.Version+"  ·  "+state+"\n"+item.Id+"  "+item.Alias+"  "+String.Join(" ",item.Tags.Select(v=>"#"+v)), TextWrapping=TextWrapping.Wrap});
            panel.Children.Add(line);
        }
        bool auto=needed.Any(m=>m.Nexus!="");
        Visible("ShareAuto",auto);
        Btn("ShareAuto").IsEnabled=nexusKey!=null;
        Btn("ShareFinish").IsEnabled=needed.Count==0 && conflicts==0;
        Text("ShareHint","共 "+pendingPack.Mods.Length+" 个，缺少 "+needed.Count+" 个，重复 "+conflicts+" 个。"+
            (auto && nexusKey==null ? "自动获取需要先登录 N 网 Premium 账号。" : "请确认版本，自动获取优先匹配分享版本，否则使用唯一主文件。"));
    }

    internal void InstallShared(ShareItem item,string zip)
    {
        if (System.Diagnostics.Process.GetProcessesByName("StardewModdingAPI").Length>0) throw new IOException("请先退出 SMAPI");
        string root=Path.Combine(game.Root,"Mods");
        Directory.CreateDirectory(root);
        AddArchive(root,zip,new HashSet<string>(store.Library().Mods.Select(m=>m.Id),StringComparer.OrdinalIgnoreCase),item.Id);
        addedShared=true;
    }

    async Task AutoShare()
    {
        bool premium=await Task.Run(()=> {
            var info=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(FetchJson("https://api.nexusmods.com/v1/users/validate.json",nexusKey));
            object flag;
            return info.TryGetValue("is_premium",out flag) && Object.Equals(flag,true);
        });
        if (!premium) { Text("ShareHint","普通账号请逐个点击 N 网按钮下载，然后选择对应 ZIP。"); return; }
        foreach (var item in needed.Where(m=>m.Nexus!=""))
        {
            Text("ShareHint","正在下载 "+item.Name);
            try
            {
                await Task.Run(()=> {
                    if (store.Library().Mods.Any(m=>String.Equals(m.Id,item.Id,StringComparison.OrdinalIgnoreCase))) return;
                    string zip=MockShareDownload == null ? DownloadMod(item.Nexus,null,item.Version) : MockShareDownload(item.Nexus,item.Version);
                    try { InstallShared(item,zip); }
                    finally { File.Delete(zip); }
                });
            }
            catch (Exception) { shareErrors[item.Id]="自动获取失败，请手动选择 ZIP"; }
        }
        await RefreshShare();
    }
}
