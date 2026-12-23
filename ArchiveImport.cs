using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

partial class Manager
{
    // Only edges within this archive can connect two components.
    internal static LocalMod[][] ArchiveGroups(LocalMod[] mods)
    {
        var ids = mods.ToDictionary(m => m.Id, StringComparer.OrdinalIgnoreCase);
        var links = mods.ToDictionary(m => m, m => new List<LocalMod>());
        var origins = new Dictionary<string, LocalMod>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in mods)
        {
            foreach (var dep in mod.Dependencies.Where(d => d.Required))
            {
                LocalMod other;
                if (!ids.TryGetValue(dep.Id, out other)) continue;
                links[mod].Add(other);
                links[other].Add(mod);
            }
            foreach (string key in mod.Sources.Select(s => s.Trim()))
            {
                if (!Regex.IsMatch(key, @"(?i)^(Nexus:[1-9][0-9]*|GitHub:[\w.-]+/[\w.-]+)\z")) continue;
                LocalMod other;
                if (!origins.TryGetValue(key, out other)) origins.Add(key, mod);
                else { links[mod].Add(other); links[other].Add(mod); }
            }
        }
        var groups = new List<LocalMod[]>();
        var seen = new HashSet<LocalMod>();
        foreach (var first in mods)
        {
            if (!seen.Add(first)) continue;
            var group = new List<LocalMod> { first };
            for (int i = 0; i < group.Count; ++i)
                foreach (var other in links[group[i]])
                    if (seen.Add(other)) group.Add(other);
            groups.Add(group.ToArray());
        }
        return groups.ToArray();
    }

    static string FolderLabel(string text)
    {
        if (String.IsNullOrWhiteSpace(text) || text.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            text.StartsWith(".") || text.EndsWith(".") || text != text.Trim() || text.Length > 100 ||
            Regex.IsMatch(text, @"(?i)^(con|prn|aux|nul|com\d|lpt\d)(\.|$)"))
            return "Mod";
        return text;
    }

    static string FreeFolder(string parent, string label, HashSet<string> reserved)
    {
        string path = Path.Combine(parent, FolderLabel(label));
        for (int i = 2; Directory.Exists(path) || File.Exists(path) || !reserved.Add(path); i++)
            path = Path.Combine(parent, FolderLabel(label) + "-" + i);
        return path;
    }

    sealed class ImportGroup
    {
        internal LocalMod[] Parts;
        internal string Source, Label, Destination;
    }

    static bool MeetsMinimum(string actual,string minimum)
    {
        if (String.IsNullOrEmpty(minimum) || String.Equals(actual,minimum,StringComparison.OrdinalIgnoreCase)) return true;
        Version have, need;
        if (!Version.TryParse(actual.TrimStart('v','V'),out have) ||
            !Version.TryParse(minimum.TrimStart('v','V'),out need)) return false;
        return new Version(have.Major,have.Minor,Math.Max(0,have.Build),Math.Max(0,have.Revision)) >=
               new Version(need.Major,need.Minor,Math.Max(0,need.Build),Math.Max(0,need.Revision));
    }

    // Reuse verified, already installed dependencies. Never take an ID alone as proof of installation.
    static HashSet<string> ExistingDependencies(string root,HashSet<string> ids,LocalMod[] mods)
    {
        var result=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!mods.Any(m=>ids.Contains(m.Id)) || mods.All(m=>ids.Contains(m.Id))) return result;
        var edges=mods.Where(m=>!ids.Contains(m.Id)).SelectMany(m=>m.Dependencies)
            .Where(d=>d.Required).ToLookup(d=>d.Id,StringComparer.OrdinalIgnoreCase);
        var local=ModScanner.Scan(root).Mods.ToLookup(m=>m.Id,StringComparer.OrdinalIgnoreCase);
        foreach (var part in mods.Where(m=>ids.Contains(m.Id) && edges.Contains(m.Id)))
        {
            var matches=local[part.Id].ToArray();
            if (matches.Length!=1) throw new IOException("无法唯一确定本地前置："+part.Id);
            foreach (var dep in edges[part.Id])
                if (!MeetsMinimum(matches[0].Version,dep.Minimum))
                    throw new IOException("请先检查或更新前置 "+part.Id+"，需要 "+dep.Minimum+"，本地 "+matches[0].Version);
            result.Add(part.Id);
        }
        return result;
    }

    static ImportGroup[] PlanArchive(string zip, string stage, string updateMarker = null,
        string root=null, HashSet<string> ids=null)
    {
        string raw = Directory.CreateDirectory(Path.Combine(stage,"raw")).FullName;
        var mods = ExtractMods(zip,raw);
        var groups = ArchiveGroups(mods);
        bool reused=false;
        var previous=updateMarker!=null && File.Exists(updateMarker)
            ? new HashSet<string>(new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<string[]>(File.ReadAllText(updateMarker)),StringComparer.OrdinalIgnoreCase)
            : null;
        bool exact=previous!=null && previous.SetEquals(mods.Select(m=>m.Id));
        if (ids!=null && !exact)
        {
            var existing=ExistingDependencies(root,ids,mods);
            if (existing.Count>0)
            {
                reused=true;
                groups=ArchiveGroups(mods.Where(m=>!existing.Contains(m.Id)).ToArray());
            }
        }
        // Keep legacy installations together when replacing exactly the recorded set.
        if (exact) groups = new[] { mods };
        var plan = new List<ImportGroup>();
        bool nested = mods.Any(m => mods.Any(parent => m.Folder.StartsWith(parent.Folder+"\\",StringComparison.OrdinalIgnoreCase)));
        if (groups.Length == 1 && !nested && !reused)
        {
            string source = mods.Length == 1 ? mods[0].Folder : PrepareBundle(raw,mods);
            string label = source != raw ? Path.GetFileName(source) :
                (mods.Length == 1 ? mods[0].Id : Path.GetFileNameWithoutExtension(zip));
            if (label.Equals("Mods",StringComparison.OrdinalIgnoreCase)) label = mods[0].Id;
            return new[] { new ImportGroup { Source=source, Parts=mods, Label=label } };
        }

        // Move deeper manifests first so a child cannot also be copied as part of its parent.
        var targets = new Dictionary<LocalMod,string>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
        {
            string home = Directory.CreateDirectory(Path.Combine(stage,"set-"+plan.Count)).FullName;
            foreach (var mod in group)
                targets.Add(mod,FreeFolder(home,mod.Folder==raw ? mod.Id : Path.GetFileName(mod.Folder),used));
            plan.Add(new ImportGroup { Parts=group, Source=home, Label=group[0].Id });
        }
        foreach (var part in mods.OrderByDescending(m=>m.Folder.Length))
        {
            if (!targets.ContainsKey(part))
            {
                Directory.Move(part.Folder,Path.Combine(stage,"reuse-"+Guid.NewGuid().ToString("N")));
                continue;
            }
            Directory.Move(part.Folder,targets[part]);
            part.Folder=targets[part];
        }
        foreach (var item in plan)
        {
            if (item.Parts.Length==1)
            {
                item.Source=item.Parts[0].Folder;
                item.Label=Path.GetFileName(item.Source);
            }
            else item.Source=PrepareBundle(item.Source,item.Parts);
        }
        return plan.ToArray();
    }

    internal static string[] AddArchive(string root,string zip,HashSet<string> ids,string expected=null,
        Action<string> skipped=null, Action<string,string> move=null)
    {
        string stage=Directory.CreateDirectory(Path.Combine(root,".smm-import-"+Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var plan=PlanArchive(zip,stage,null,root,ids);
            if (expected!=null)
            {
                plan=plan.Where(g=>g.Parts.Any(m=>String.Equals(m.Id,expected,StringComparison.OrdinalIgnoreCase))).ToArray();
                if (plan.Length==0) throw new InvalidDataException("ZIP 中的模组 ID 不匹配，未安装。");
            }
            var selected=new List<ImportGroup>();
            var reserved=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var conflicts=new List<string>();
            foreach (var group in plan)
            {
                var exists=group.Parts.Where(m=>ids.Contains(m.Id)).Select(m=>m.Id).ToArray();
                if (exists.Length!=0)
                {
                    conflicts.Add("已存在 "+String.Join("、",exists)+"，跳过关联组（"+group.Parts.Length+" 项），未覆盖");
                    continue;
                }
                group.Destination=FreeFolder(root,group.Label,reserved);
                selected.Add(group);
            }
            if (selected.Count==0) throw new IOException(String.Join("\n",conflicts));
            if (skipped!=null) foreach (var conflict in conflicts) skipped(conflict);
            var paths=selected.SelectMany(g=>g.Parts.Select(m=>g.Destination+m.Folder.Substring(g.Source.Length))).ToArray();
            var done=new Stack<ImportGroup>();
            try
            {
                foreach (var group in selected)
                {
                    if (move==null) Directory.Move(group.Source,group.Destination);
                    else move(group.Source,group.Destination);
                    done.Push(group);
                }
            }
            catch
            {
                var leftover=new List<string>();
                foreach (var group in done)
                {
                    try { Directory.Move(group.Destination,group.Source); }
                    catch (IOException) { leftover.Add(group.Destination); }
                    catch (UnauthorizedAccessException) { leftover.Add(group.Destination); }
                }
                if (leftover.Count>0) throw new IOException("以下目录无法回滚，请检查："+String.Join("、",leftover));
                throw;
            }
            foreach (var mod in selected.SelectMany(g=>g.Parts)) ids.Add(mod.Id);
            return paths;
        }
        finally { if (Directory.Exists(stage)) Directory.Delete(PackStore.LongPath(stage),true); }
    }

    static DirectoryInfo BundleRoot(DirectoryInfo dir)
    {
        for (var p=dir.Parent; p!=null && !p.Name.Equals("Mods",StringComparison.OrdinalIgnoreCase); p=p.Parent)
            if (File.Exists(Path.Combine(p.FullName,BundleMarker))) return p;
        return null;
    }
}
