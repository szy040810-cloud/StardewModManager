using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

class PackStore
{
    readonly string library, root, active;
    static readonly StringComparer Ids = StringComparer.OrdinalIgnoreCase;

    public string GameRoot { get { return Path.GetDirectoryName(library); } }

    public PackStore(string mods, string storage)
    {
        library = Path.GetFullPath(mods).TrimEnd('\\');
        using (var sha = SHA256.Create())
        {
            var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(library.ToUpperInvariant()));
            root = Path.Combine(Path.GetFullPath(storage), BitConverter.ToString(hash, 0, 12).Replace("-", ""));
        }
        if ((root + "\\").StartsWith(library + "\\", StringComparison.OrdinalIgnoreCase) ||
            (library + "\\").StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("整合包目录与原模组库不能重叠");
        active = Path.Combine(root, "active.txt");
    }

    static void CheckName(string name)
    {
        if (String.IsNullOrWhiteSpace(name) || name.Length > 48 || name != name.Trim() ||
            name.StartsWith(".") || name.EndsWith(".") || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            System.Text.RegularExpressions.Regex.IsMatch(name, @"^(CON|NUL|AUX|PRN|COM\d|LPT\d)(\.|$)",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            throw new ArgumentException("请输入有效的整合包名称（1 至 48 字符）");
    }

    static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("不支持链接或目录联接：" + path);
    }

    public string ModsPath(string name)
    {
        CheckName(name);
        return Path.Combine(root, name, "Mods");
    }

    public bool Pinned(string name)
    {
        return File.Exists(Path.Combine(Path.GetDirectoryName(ModsPath(name)), ".pinned"));
    }

    public void Pin(string name, bool on)
    {
        string dir = Path.GetDirectoryName(ModsPath(name));
        RejectLink(root);
        RejectLink(dir);
        string marker = Path.Combine(dir, ".pinned");
        if (!on && File.Exists(marker)) File.Delete(marker);
        if (on && !File.Exists(marker)) using (File.Open(marker, FileMode.CreateNew)) { }
    }

    public string[] Names()
    {
        if (!Directory.Exists(root)) return new string[0];
        RejectLink(root);
        return new DirectoryInfo(root).GetDirectories()
            .Where(d => !d.Name.StartsWith(".") && (d.Attributes & FileAttributes.ReparsePoint) == 0 &&
                Directory.Exists(Path.Combine(d.FullName, "Mods")))
            .Select(d => d.Name).OrderByDescending(Pinned).ThenBy(n => n, Ids).ToArray();
    }

    public string Current()
    {
        if (!File.Exists(active)) return null;
        RejectLink(active);
        string name = File.ReadAllText(active);
        return Names().FirstOrDefault(n => Ids.Equals(n, name));
    }

    public ModScanner Library() { return ModScanner.Scan(library); }

    // Resolve only the requested IDs and their required dependencies, including content pack hosts.
    static List<LocalMod> Resolve(IEnumerable<LocalMod> mods, IEnumerable<string> selected)
    {
        var catalog = mods.ToLookup(m => m.Id, Ids);
        var pending = new Queue<string>(selected);
        var seen = new HashSet<string>(Ids);
        var result = new List<LocalMod>();
        while (pending.Count != 0)
        {
            string id = pending.Dequeue();
            if (!seen.Add(id)) continue;
            var matches = catalog[id].ToArray();
            if (matches.Length == 0) throw new InvalidDataException("缺少模组或必需前置：" + id);
            if (matches.Length > 1) throw new InvalidDataException("模组 ID 重复：" + id);
            result.Add(matches[0]);
            foreach (var dep in matches[0].Dependencies.Where(d => d.Required)) pending.Enqueue(dep.Id);
        }
        return result;
    }

    internal static bool LongPathsEnabled { get; set; }
    internal static string LongPath(string path)
    {
        if (!LongPathsEnabled || path.StartsWith(@"\\?\") || !Path.IsPathRooted(path)) return path;
        if (path.StartsWith(@"\\")) return @"\\?\UNC\"+path.Substring(2);
        return path[1]==':' ? @"\\?\"+path : path;
    }

    static void CopyTree(string source, string target, bool top)
    {
        RejectLink(source);
        if (!top && File.Exists(Path.Combine(source, "manifest.json")))
            throw new InvalidDataException("模组内部还有独立清单，请先检查目录：" + source);
        Directory.CreateDirectory(LongPath(target));
        foreach (var file in Directory.GetFiles(source))
        {
            RejectLink(file);
            File.Copy(LongPath(file), LongPath(Path.Combine(target, Path.GetFileName(file))));
        }
        foreach (var child in Directory.GetDirectories(source))
            CopyTree(child, Path.Combine(target, Path.GetFileName(child)), false);
    }

    static ModScanner Validate(string path)
    {
        RejectLink(path);
        var scan = ModScanner.Scan(path);
        var problems = scan.Errors.Concat(scan.Duplicates).Concat(scan.Missing).ToArray();
        if (problems.Length != 0) throw new InvalidDataException(String.Join("\n", problems));
        return scan;
    }

    public ModScanner Inspect(string name)
    {
        string path = ModsPath(name);
        RejectLink(root);
        RejectLink(Path.GetDirectoryName(path));
        var scan = Validate(path);
        string roster = Path.Combine(Path.GetDirectoryName(path), "selection.json");
        RejectLink(roster);
        var expected = new System.Web.Script.Serialization.JavaScriptSerializer()
            .Deserialize<string[]>(File.ReadAllText(roster));
        if (expected == null || !new HashSet<string>(expected, Ids).SetEquals(scan.Mods.Select(m => m.Id)))
            throw new InvalidDataException("整合包内容与创建时的模组 ID 列表不一致，请检查目录");
        return scan;
    }

    public void Create(string name, IEnumerable<string> ids)
    {
        string destination = Path.GetDirectoryName(ModsPath(name));
        Directory.CreateDirectory(root);
        RejectLink(root);
        if (Directory.Exists(destination) || File.Exists(destination))
            throw new IOException("整合包已存在，请换一个名称");
        var requested = ids.ToArray();
        var selection = requested.Length == 0 ? new List<LocalMod>() : Resolve(Library().Mods, requested);
        var stage = Path.Combine(root, ".create-" + Guid.NewGuid().ToString("N"));
        var output = Path.Combine(stage, "Mods");
        try
        {
            Directory.CreateDirectory(output);
            int number = 0;
            foreach (var mod in selection)
            {
                if (Ids.Equals(mod.Folder, library)) throw new InvalidDataException("不能把整个模组库作为一个模组");
                var folder = (++number).ToString("D3") + "-" + Path.GetFileName(mod.Folder);
                CopyTree(mod.Folder, Path.Combine(output, folder), true);
            }
            var actual = Validate(LongPath(output));
            if (!new HashSet<string>(selection.Select(m => m.Id), Ids).SetEquals(actual.Mods.Select(m => m.Id)))
                throw new InvalidDataException("复制后的清单与选择不符");
            string roster = new System.Web.Script.Serialization.JavaScriptSerializer()
                .Serialize(actual.Mods.Select(m => m.Id).ToArray());
            File.WriteAllText(Path.Combine(stage, "selection.json"), roster);
            Directory.Move(stage, destination);
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(LongPath(stage), true);
        }
    }

    public string ConfigPath(string name, string id)
    {
        var mod = Inspect(name).Mods.Single(m => Ids.Equals(m.Id, id));
        string file = Path.Combine(mod.Folder, "config.json");
        if (File.Exists(file)) RejectLink(file);
        return file;
    }

    public void SaveConfig(string name, string id, string json)
    {
        var parser = new System.Web.Script.Serialization.JavaScriptSerializer { RecursionLimit = 48 };
        if (!(parser.DeserializeObject(json) is Dictionary<string, object>))
            throw new ArgumentException("配置应为 JSON 对象");
        string file = ConfigPath(name, id);
        string temp = file + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp, json);
            if (File.Exists(file)) File.Replace(temp, file, null);
            else File.Move(temp, file);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public void Switch(string name)
    {
        Inspect(name);
        string temp = Path.Combine(root, ".active-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllText(temp, name);
            if (File.Exists(active)) { RejectLink(active); File.Replace(temp, active, null); }
            else File.Move(temp, active);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    string Available(string name)
    {
        string path = Path.GetDirectoryName(ModsPath(name));
        if (Directory.Exists(path) || File.Exists(path)) throw new IOException("名称已占用，请换一个名称。");
        return path;
    }

    public void Rename(string name, string target)
    {
        Inspect(name);
        string source = Path.GetDirectoryName(ModsPath(name));
        string dest = Available(target);
        bool current = Ids.Equals(Current(), name);
        Directory.Move(source, dest);
        try { if (current) Switch(target); }
        catch { Directory.Move(dest, source); throw; }
    }

    public void Archive(string name)
    {
        Inspect(name);
        string source = Path.GetDirectoryName(ModsPath(name));
        string dest = Path.Combine(root, ".trash-" + TrashId() + "-" + name);
        bool current = Ids.Equals(Current(), name);
        Directory.Move(source, dest);
        try { if (current) File.Delete(active); }
        catch { Directory.Move(dest, source); throw; }
    }

    static string TrashId()
    {
        return DateTime.UtcNow.Ticks.ToString("x16") + Guid.NewGuid().ToString("N").Substring(16);
    }

    public static DateTime TrashTime(string token)
    {
        long ticks;
        if (token.Length >= 40 && long.TryParse(token.Substring(7,16), System.Globalization.NumberStyles.HexNumber,
            System.Globalization.CultureInfo.InvariantCulture, out ticks) &&
            ticks >= new DateTime(2026,1,1).Ticks && ticks < new DateTime(2100,1,1).Ticks)
            return new DateTime(ticks,DateTimeKind.Utc);
        return DateTime.MinValue;
    }

    public string[] Trash()
    {
        if (!Directory.Exists(root)) return new string[0];
        RejectLink(root);
        return Directory.GetDirectories(root, ".trash-*").Select(Path.GetFileName)
            .Where(n => System.Text.RegularExpressions.Regex.IsMatch(n, @"^\.trash-[a-f0-9]{32}-.+$"))
            .OrderByDescending(TrashTime).ThenBy(n => n.Substring(40)).ToArray();
    }

    public void Purge(string token)
    {
        if (!Trash().Contains(token)) throw new InvalidDataException("回收站记录已变化");
        var folder = new DirectoryInfo(Path.Combine(root, token));
        var queue = new Stack<DirectoryInfo>();
        queue.Push(folder);
        while (queue.Count > 0)
        {
            var node = queue.Pop();
            if ((node.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("不能删除链接目录");
            foreach (var child in node.GetDirectories()) queue.Push(child);
        }
        Directory.Delete(LongPath(folder.FullName), true);
    }

    public void Restore(string token, string name)
    {
        if (!Trash().Contains(token)) throw new InvalidDataException("回收站记录已变化");
        string source = Path.Combine(root, token);
        RejectLink(source);
        string dest = Available(name);
        Directory.Move(source, dest);
        try { Inspect(name); }
        catch { Directory.Move(dest, source); throw; }
    }

    public List<LocalMod> Choices(string name)
    {
        var existing = Inspect(name).Mods;
        var ids = new HashSet<string>(existing.Select(m => m.Id), Ids);
        return existing.Concat(Library().Mods.Where(m => !ids.Contains(m.Id))).ToList();
    }

    public void SetMembership(string id, Dictionary<string,bool> changes)
    {
        var plans = new Dictionary<string,string[]>();
        var libraryMods = Library().Mods;
        foreach (var change in changes)
        {
            var mods = Inspect(change.Key).Mods;
            var ids = new HashSet<string>(mods.Select(m => m.Id), Ids);
            if (ids.Contains(id) == change.Value) continue;
            if (change.Value)
            {
                Resolve(mods.Concat(libraryMods.Where(m => !ids.Contains(m.Id))), new[] { id });
                ids.Add(id);
            }
            else
            {
                if (ids.Count == 1) throw new InvalidDataException(change.Key + " 至少需要保留一个模组。");
                var parent = mods.FirstOrDefault(m => m.Dependencies.Any(d => d.Required && Ids.Equals(d.Id, id)));
                if (parent != null) throw new InvalidDataException(change.Key + " 中的 " + parent.Name + " 仍需要此前置。");
                ids.Remove(id);
            }
            plans.Add(change.Key, ids.ToArray());
        }
        var completed = new Stack<KeyValuePair<string,string>>();
        try
        {
            foreach (var plan in plans)
            {
                var backup = Revise(plan.Key, null, plan.Value);
                completed.Push(new KeyValuePair<string,string>(plan.Key, backup));
            }
        }
        catch
        {
            foreach (var done in completed)
            {
                var dest = Path.GetDirectoryName(ModsPath(done.Key));
                Directory.Move(dest, Path.Combine(root, ".trash-" + TrashId() + "-" + done.Key));
                Directory.Move(done.Value, dest);
            }
            throw;
        }
    }

    public string Revise(string name, string target, string[] ids, string sourcePack=null)
    {
        bool replace = target == null;
        var existing = Inspect(name).Mods;
        var retained = new HashSet<string>(existing.Select(m => m.Id), Ids);
        var available = sourcePack==null ? Library().Mods : Inspect(sourcePack).Mods;
        var selection = Resolve(existing.Concat(available.Where(m => !retained.Contains(m.Id))), ids);
        if (existing.Count > 0 && selection.Count == 0)
            throw new InvalidDataException("已有模组的整合包至少保留一个模组。");
        var implicitRemoval = selection.Where(m => retained.Contains(m.Id) && !ids.Contains(m.Id, Ids)).ToList();
        if (implicitRemoval.Count > 0)
            throw new InvalidDataException("其他模组仍依赖 " + String.Join(", ", implicitRemoval.Select(m => m.Name)) + "，请保留这些前置或移除依赖它们的模组。");
        var source = Path.GetDirectoryName(ModsPath(name));
        var dest = replace ? source : Available(target);
        var stage = Path.Combine(root, ".edit-" + Guid.NewGuid().ToString("N"));
        var output = Path.Combine(stage, "Mods");
        var backup = Path.Combine(root, ".trash-" + TrashId() + "-" + name);
        try
        {
            Directory.CreateDirectory(output);
            foreach (var mod in selection.OrderByDescending(m => retained.Contains(m.Id)))
            {
                if (Ids.Equals(mod.Folder, library)) throw new InvalidDataException("模组不能位于库根目录");
                string folder = Path.GetFileName(mod.Folder);
                if (!retained.Contains(mod.Id))
                {
                    if (sourcePack!=null) folder=System.Text.RegularExpressions.Regex.Replace(folder,@"^\d{3,}-","");
                    int number = 1;
                    while (Directory.Exists(Path.Combine(output, number.ToString("D3") + "-" + folder))) number++;
                    folder = number.ToString("D3") + "-" + folder;
                }
                var path = Path.Combine(output, folder);
                if (Directory.Exists(path)) throw new IOException("模组目录重名：" + folder);
                CopyTree(mod.Folder, path, true);
            }
            var actual = Validate(LongPath(output));
            if (!new HashSet<string>(selection.Select(m => m.Id), Ids).SetEquals(actual.Mods.Select(m => m.Id)))
                throw new InvalidDataException("模组清单已变化，请重新扫描");
            File.WriteAllText(Path.Combine(stage, "selection.json"),
                new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(actual.Mods.Select(m => m.Id).ToArray()));
            if (replace && Pinned(name)) File.WriteAllText(Path.Combine(stage, ".pinned"), "");
            if (replace) Directory.Move(source, backup);
            try { Directory.Move(stage, dest); }
            catch { if (replace) Directory.Move(backup, source); throw; }
        }
        finally { if (Directory.Exists(stage)) Directory.Delete(LongPath(stage), true); }
        return replace ? backup : null;
    }
}
