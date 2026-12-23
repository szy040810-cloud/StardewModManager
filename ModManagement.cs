using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

partial class Manager
{
    internal class Removal
    {
        public string[] Folders;
        public LocalMod[] Mods;
    }

    static void RequireStopped()
    {
        if (System.Diagnostics.Process.GetProcessesByName("StardewModdingAPI").Length!=0)
            throw new IOException("请先退出 SMAPI，再修改模组。");
    }

    static void VerifyBranch(DirectoryInfo dir)
    {
        for (var p=dir;p!=null;p=p.Parent)
            if (!p.Exists || (p.Attributes & FileAttributes.ReparsePoint)!=0)
                throw new IOException("目录已变化或是链接，请重新扫描。");
    }

    static void VerifySelection(ModScanner scan,LocalMod[] selected)
    {
        if (selected.Length==0 || selected.Any(m=>!scan.Mods.Any(n=>SameLocation(m,n) && m.Version==n.Version)))
            throw new IOException("选择的模组已变化，请重新扫描。");
    }

    // The container preserves the original folder name without trusting a path from metadata.
    internal static Removal PlanRemoval(string root,LocalMod[] selected)
    {
        VerifyBranch(new DirectoryInfo(root));
        var scan=ModScanner.Scan(root);
        if (scan.Errors.Count>0) throw new IOException("请先处理模组库中的读取异常，再移入回收站。");
        VerifySelection(scan,selected);
        var folders=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var removed=new List<LocalMod>();
        foreach (var mod in selected)
        {
            var dir=new DirectoryInfo(mod.Folder);
            var bundle=BundleRoot(dir);
            var unit=bundle??dir;
            if (!unit.FullName.StartsWith(Path.GetFullPath(root).TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase))
                throw new IOException("不能移除模组库根目录或库外目录。");
            if (!folders.Add(unit.FullName)) continue;
            VerifyBranch(unit);
            if (bundle!=null) removed.AddRange(ReadBundle(unit.FullName));
            else
            {
                CheckTree(unit);
                var one=ModScanner.Scan(unit.FullName);
                if (one.Backups.Count+one.BundleBackups.Count+one.Removed.Count!=0)
                    throw new IOException("目录中包含其他备份，请先处理。");
                removed.Add(one.Mods.Single());
            }
        }
        VerifySelection(scan,removed.ToArray());
        var outside=scan.Mods.Where(m=>!removed.Any(r=>SameLocation(r,m))).ToArray();
        var removedIds=new HashSet<string>(removed.Select(m=>m.Id),StringComparer.OrdinalIgnoreCase);
        removedIds.ExceptWith(outside.Select(m=>m.Id));
        var blocked=outside.SelectMany(m=>m.Dependencies.Where(d=>d.Required && removedIds.Contains(d.Id))
            .Select(d=>m.Name+" 需要 "+d.Id)).Distinct().ToArray();
        if (blocked.Length>0) throw new IOException("请保留前置，或同时选择依赖它的模组。\n"+String.Join("\n",blocked));
        return new Removal { Folders=folders.ToArray(), Mods=removed.ToArray() };
    }

    internal static void MoveToBin(string root,Removal approved,Action<string,string> move=null)
    {
        RequireStopped();
        var plan=PlanRemoval(root,approved.Mods);
        if (plan.Mods.Length!=approved.Mods.Length ||
            !new HashSet<string>(plan.Folders,StringComparer.OrdinalIgnoreCase).SetEquals(approved.Folders))
            throw new IOException("关联组件已变化，请重新确认。");
        var rollback=new Stack<Action>();
        try
        {
            foreach (string folder in plan.Folders)
            {
                var parent=Path.GetDirectoryName(folder);
                var bin=Path.Combine(parent,".smm-removed-"+DateTime.UtcNow.Ticks+"-"+Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(bin);
                rollback.Push(()=>Directory.Delete(bin,false));
                var dest=Path.Combine(bin,Path.GetFileName(folder));
                if (move==null) Directory.Move(folder,dest); else move(folder,dest);
                rollback.Push(()=>Directory.Move(dest,folder));
                DirectoryInfo moved;
                var restored=RemovedMods(bin,out moved);
                var expected=plan.Mods.Where(m=>m.Folder==folder || m.Folder.StartsWith(folder+"\\",StringComparison.OrdinalIgnoreCase)).ToArray();
                if (restored.Length!=expected.Length || expected.Any(m=>!restored.Any(n=>n.Id==m.Id && n.Version==m.Version)))
                    throw new IOException("回收站校验未通过，已取消移除。");
            }
        }
        catch
        {
            bool failed=false;
            while (rollback.Count>0)
                try { rollback.Pop()(); } catch { failed=true; }
            if (failed) throw new IOException("部分模组未能移回，请检查回收站与原目录。");
            throw;
        }
    }

    static LocalMod[] RemovedMods(string key,out DirectoryInfo saved)
    {
        var bin=new DirectoryInfo(key);
        VerifyBranch(bin);
        var items=bin.GetFileSystemInfos();
        if (items.Length!=1 || !(items[0] is DirectoryInfo)) throw new IOException("回收站目录已变化。");
        saved=(DirectoryInfo)items[0];
        VerifyBranch(saved);
        if (saved.Name.StartsWith(".")) throw new IOException("回收站内目录名异常。");
        string path=PackStore.LongPath(saved.FullName);
        if (File.Exists(Path.Combine(path,BundleMarker))) return ReadBundle(path);
        CheckTree(new DirectoryInfo(path));
        var scan=ModScanner.Scan(path);
        if (scan.Errors.Count!=0 || scan.Mods.Count!=1 || scan.Mods[0].Folder!=path ||
            scan.Backups.Count+scan.BundleBackups.Count+scan.Removed.Count!=0)
            throw new IOException("无法核对回收站中的模组。");
        return scan.Mods.ToArray();
    }

    static IEnumerable<BinEntry> RemovedEntries(string root,ModScanner scan,string source)
    {
        foreach (string key in scan.Removed)
        {
            DirectoryInfo saved;
            LocalMod[] parts;
            try { parts=RemovedMods(key,out saved); }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }
            catch (InvalidDataException) { continue; }
            long ticks;
            string raw=Path.GetFileName(key).Substring(".smm-removed-".Length).Split('-')[0];
            if (!long.TryParse(raw,out ticks) || ticks>DateTime.MaxValue.Ticks) continue;
            yield return new BinEntry { Root=root, Key=key, Backup=parts[0], Removed=parts,
                Time=new DateTime(ticks,DateTimeKind.Utc),
                Title="已移除 · "+(parts.Length==1?parts[0].Name:saved.Name+"（"+parts.Length+" 个组件）")+" v"+parts[0].Version+" · "+source };
        }
    }

    static void RestoreRemoved(BinEntry entry,ModScanner scan,bool purge)
    {
        if (!scan.Removed.Contains(entry.Key)) throw new IOException("回收站记录已变化。");
        DirectoryInfo saved;
        var parts=RemovedMods(entry.Key,out saved);
        if (parts.Length!=entry.Removed.Length || parts.Any(m=>!entry.Removed.Any(n=>SameLocation(m,n) && m.Version==n.Version)))
            throw new IOException("回收站内容已变化，请重新打开。");
        if (purge) { Directory.Delete(PackStore.LongPath(entry.Key),true); return; }
        RequireStopped();
        string target=Path.Combine(Path.GetDirectoryName(entry.Key),saved.Name);
        if (Directory.Exists(target) || File.Exists(target) || scan.Errors.Count!=0 ||
            scan.Mods.Any(m=>parts.Any(p=>String.Equals(m.Id,p.Id,StringComparison.OrdinalIgnoreCase))))
            throw new IOException("原路径已占用、存在相同 ID 或读取异常，未覆盖任何文件。");
        Directory.Move(saved.FullName,target);
        Directory.Delete(entry.Key,false);
    }

    enum BulkAction { Select, Delete, Add, Tag }
    BulkAction bulkAction;
    bool fromEditor;
    LocalMod[] bulkSelection;
    Removal removal;
    IEnumerable<CheckBox> BulkBoxes { get { return Get<StackPanel>("BulkItems").Children.OfType<CheckBox>(); } }

    bool changingBulkSelection;
    void SetBulkSelection(bool value)
    {
        changingBulkSelection=true;
        try { foreach (var box in BulkBoxes) box.IsChecked=value; }
        finally { changingBulkSelection=false; CountBulk(); }
    }

    void CountBulk()
    {
        if (changingBulkSelection) return;
        int count=BulkBoxes.Count(x=>x.IsChecked==true);
        Text("BulkCount","已选 "+count+" / "+BulkBoxes.Count());
        Get<StackPanel>("BulkCommands").IsEnabled=count>0;
    }

    void BulkPage(BulkAction action)
    {
        bulkAction=action;
        bool selecting=action==BulkAction.Select;
        Visible("BulkSelect",selecting);
        Visible("BulkCommands",selecting);
        Visible("BulkConfirm",!selecting);
        Visible("BulkDestination",action==BulkAction.Add);
        Visible("BulkTags",action==BulkAction.Tag);
        Btn("BulkCancel").Content=selecting || fromEditor ? "取消" : "上一步";
        Text("BulkWarning","");
        Text("BulkHeading",selecting?"批量管理":action==BulkAction.Add?"添加到整合包":action==BulkAction.Tag?"添加标签":
            pack==null?"确认移入回收站":"确认从整合包移除");
        var confirm=Btn("BulkConfirm");
        confirm.Content=action==BulkAction.Add?"确认添加":action==BulkAction.Tag?"添加标签":pack==null?"确认移入回收站":"确认移除";
        if (action==BulkAction.Delete) confirm.Background=System.Windows.Media.Brushes.Firebrick;
        else confirm.ClearValue(Control.BackgroundProperty);
        if (selecting)
        {
            Text("BulkHelp","只列出当前筛选结果。勾选模组后选择下方操作。");
            Text("BulkSource",pack==null?"本地模组库":"整合包 · "+pack);
            Btn("BulkDelete").Content=pack==null?"移入回收站":"从当前包移除";
            CountBulk();
        }
    }

    void OpenBulk()
    {
        fromEditor=false;
        var panel=Get<StackPanel>("BulkItems");
        panel.Children.Clear();
        foreach(var row in mods.Items.Cast<ModRow>())
        {
            var box=new CheckBox { Tag=row.Mod, IsChecked=row.Chosen, Margin=new Thickness(5,6,6,6),
                ToolTip=row.Mod.Folder, VerticalContentAlignment=VerticalAlignment.Center,
                Content=new TextBlock { Text=row.Title+"  ·  "+row.Mod.Version+"  ·  "+row.Mod.Id, Width=482,TextTrimming=TextTrimming.CharacterEllipsis } };
            box.Checked+=delegate { CountBulk(); };
            box.Unchecked+=delegate { CountBulk(); };
            panel.Children.Add(box);
        }
        BulkPage(BulkAction.Select);
        Text("Status","批量管理");
        Get<Grid>("Shell").IsEnabled=false;
        Visible("BulkLayer",true);
    }

    void CloseBulk(bool completed)
    {
        Visible("BulkLayer",false);
        Get<StackPanel>("BulkItems").Children.Clear();
        if (fromEditor && !completed) Visible("LabelLayer",true);
        else Get<Grid>("Shell").IsEnabled=true;
        removal=null;
        bulkSelection=null;
        Text("Status","就绪");
    }

    void ShowSelection(LocalMod[] chosen)
    {
        var panel=Get<StackPanel>("BulkItems");
        foreach (var box in BulkBoxes) box.Visibility=Visibility.Collapsed;
        foreach (var m in chosen) panel.Children.Add(new TextBlock { Text=m.Name+"  ·  "+m.Version+"  ·  "+m.Id,
            ToolTip=m.Folder, TextTrimming=TextTrimming.CharacterEllipsis, Margin=new Thickness(6,5,6,5) });
        Text("BulkCount","共 "+chosen.Length+" 个模组");
    }

    async Task PreviewBulk(BulkAction action,bool single=false)
    {
        fromEditor=single;
        if (single) Get<StackPanel>("BulkItems").Children.Clear();
        bulkSelection=single ? new[]{((ModRow)mods.SelectedItem).Mod} :
            BulkBoxes.Where(c=>c.IsChecked==true).Select(c=>(LocalMod)c.Tag).ToArray();
        if (bulkSelection.Length==0) return;
        var shown=bulkSelection;
        string hint;
        try
        {
            if (action==BulkAction.Delete && pack==null)
            {
                removal=await Task.Run(()=>PlanRemoval(Path.Combine(game.Root,"Mods"),bulkSelection));
                shown=removal.Mods;
                hint="从本地库移除，配置和汉化一起进入回收站。已有整合包副本不受影响。";
                if (shown.Length>bulkSelection.Length) hint+="\n包含 "+(shown.Length-bulkSelection.Length)+" 个关联组件，将整组移除。";
            }
            else if (action==BulkAction.Delete)
            {
                await Task.Run(()=>CheckPackRemoval(store.Inspect(pack),bulkSelection));
                hint="仅从「"+pack+"」移除。操作前的整个包将放入回收站，本地库和其他包不变。";
            }
            else if (action==BulkAction.Add)
            {
                var names=store.Names().Where(n=>n!=pack).ToArray();
                if (names.Length==0) throw new InvalidOperationException("请先创建目标整合包。");
                var picker=Get<ComboBox>("BulkDestination");
                picker.ItemsSource=names;
                picker.SelectedIndex=0;
                hint="选择目标整合包。自动补齐必需前置，已在目标包中的模组和配置保持不变。";
            }
            else
            {
                var picker=Get<ComboBox>("BulkTags");
                picker.ItemsSource=labels.Values.SelectMany(v=>v.Skip(1)).Where(v=>v!="").Distinct().OrderBy(v=>v).ToArray();
                picker.SelectedIndex=-1;
                picker.Text="";
                hint="输入或选择标签，多个标签用逗号分隔。保留原备注与标签，所有整合包共用。";
            }
        }
        catch (Exception ex)
        {
            Text(single?"LabelError":"BulkWarning",ex.Message);
            Text("Status","未修改模组");
            return;
        }
        if (single) { Visible("LabelLayer",false); Visible("BulkLayer",true); }
        BulkPage(action);
        Text("BulkHelp",hint);
        ShowSelection(shown);
        Text("Status","请核对所选模组");
    }

    static string[] CheckPackRemoval(ModScanner scan,LocalMod[] chosen)
    {
        VerifySelection(scan,chosen);
        var removed=new HashSet<string>(chosen.Select(m=>m.Id),StringComparer.OrdinalIgnoreCase);
        var keep=scan.Mods.Where(m=>!removed.Contains(m.Id)).ToArray();
        if (keep.Length==0) throw new InvalidOperationException("整合包至少保留一个模组。如需移除整个包，请使用整合包菜单。");
        foreach (var mod in keep)
            foreach (var d in mod.Dependencies.Where(d=>d.Required && removed.Contains(d.Id)))
                throw new InvalidOperationException(mod.Name+" 仍需要 "+d.Id+"，请保留前置或同时移除依赖它的模组。");
        return keep.Select(m=>m.Id).ToArray();
    }

    async Task ApplyBulk()
    {
        var ids=bulkSelection.Select(m=>m.Id).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        string status;
        if (bulkAction==BulkAction.Tag)
        {
            var added=ParseTags(Get<ComboBox>("BulkTags").Text);
            if (added.Length==0 || added.Any(s=>s.Length>30))
            { Text("BulkWarning","请输入标签，每个标签最多 30 个字符。"); Text("Status","请检查标签"); return; }
            labels=await Task.Run(()=>{
                var data=ReadLabels(labelFile);
                foreach (var id in ids)
                {
                    string[] old;
                    if (!data.TryGetValue(id,out old)) old=new[]{""};
                    data[id]=old.Take(1).Concat(old.Skip(1).Where(t=>t!="").Concat(added).Distinct(StringComparer.OrdinalIgnoreCase)).ToArray();
                }
                Directory.CreateDirectory(Path.GetDirectoryName(labelFile));
                WriteLabels(data);
                return data;
            });
            status="已为 "+ids.Length+" 个模组添加标签。";
        }
        else if (bulkAction==BulkAction.Add)
        {
            var target=Get<ComboBox>("BulkDestination").SelectedItem as string;
            if (target==null) { Text("BulkWarning","请选择目标整合包。"); return; }
            int count=await Task.Run(()=>{
                RequireStopped();
                var source=pack==null?store.Library():store.Inspect(pack);
                VerifySelection(source,bulkSelection);
                var existing=store.Inspect(target).Mods.Select(m=>m.Id).ToArray();
                var extra=ids.Except(existing,StringComparer.OrdinalIgnoreCase).ToArray();
                if (extra.Length>0) store.Revise(target,null,existing.Concat(extra).ToArray(),pack);
                return extra.Length;
            });
            status="已向「"+target+"」添加 "+count+" 个所选模组，跳过 "+(ids.Length-count)+" 个已有模组。";
        }
        else if (bulkAction==BulkAction.Delete)
        {
            await Task.Run(()=>{
                if (pack==null) MoveToBin(Path.Combine(game.Root,"Mods"),removal);
                else
                {
                    RequireStopped();
                    store.Revise(pack,null,CheckPackRemoval(store.Inspect(pack),bulkSelection));
                }
            });
            status=pack==null?"已将 "+removal.Mods.Length+" 个模组移入回收站。":"已从「"+pack+"」移除 "+ids.Length+" 个模组，原包已备份。";
        }
        else return;
        CloseBulk(true);
        if (bulkAction==BulkAction.Delete) await ShowMods(pack);
        else if (bulkAction==BulkAction.Add) await UpdateMembershipFilter();
        else
        {
            var group=Get<ComboBox>("Filter").SelectedItem;
            string query=Get<TextBox>("Query").Text;
            RefreshLabels();
            if (Get<ComboBox>("Filter").Items.Contains(group)) Get<ComboBox>("Filter").SelectedItem=group;
            Get<TextBox>("Query").Text=query;
        }
        FilterRows();
        Describe();
        Text("Status",status);
    }

    void WireBulk()
    {
        var target=Get<ComboBox>("BulkDestination");
        target.Template=Get<ComboBox>("Filter").Template;
        target.ItemContainerStyle=Get<ComboBox>("Filter").ItemContainerStyle;
        Btn("BulkManage").Click+=delegate { OpenBulk(); };
        Btn("RemoveMod").Click+=delegate { Run(()=>PreviewBulk(BulkAction.Delete,true)); };
        Btn("BulkAll").Click+=delegate { SetBulkSelection(true); };
        Btn("BulkNone").Click+=delegate { SetBulkSelection(false); };
        Btn("BulkAdd").Click+=delegate { Run(()=>PreviewBulk(BulkAction.Add)); };
        Btn("BulkTag").Click+=delegate { Run(()=>PreviewBulk(BulkAction.Tag)); };
        Btn("BulkDelete").Click+=delegate { Run(()=>PreviewBulk(BulkAction.Delete)); };
        Btn("BulkConfirm").Click+=delegate { Run(ApplyBulk); };
        Btn("BulkCancel").Click+=delegate {
            if (fromEditor || bulkAction==BulkAction.Select) CloseBulk(false);
            else
            {
                var panel=Get<StackPanel>("BulkItems");
                while (panel.Children.Count>0 && panel.Children[panel.Children.Count-1] is TextBlock)
                    panel.Children.RemoveAt(panel.Children.Count-1);
                foreach (var b in BulkBoxes) b.Visibility=Visibility.Visible;
                BulkPage(BulkAction.Select);
                Text("Status","批量管理");
            }
        };
    }
}