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

    public string[] Names()
    {
        if (!Directory.Exists(root)) return new string[0];
        RejectLink(root);
        return new DirectoryInfo(root).GetDirectories()
            .Where(d => !d.Name.StartsWith(".") && (d.Attributes & FileAttributes.ReparsePoint) == 0 &&
                Directory.Exists(Path.Combine(d.FullName, "Mods")))
            .Select(d => d.Name).OrderBy(n => n, Ids).ToArray();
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
        if (result.Count == 0) throw new InvalidDataException("请至少选择一个模组");
        return result;
    }

    static void CopyTree(string source, string target, bool top)
    {
        RejectLink(source);
        if (!top && File.Exists(Path.Combine(source, "manifest.json")))
            throw new InvalidDataException("模组内部还有独立清单，请先检查目录：" + source);
        Directory.CreateDirectory(target);
        foreach (var file in Directory.GetFiles(source))
        {
            RejectLink(file);
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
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
        if (scan.Mods.Count == 0) throw new InvalidDataException("整合包为空");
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
        var selection = Resolve(Library().Mods, ids);
        var stage = Path.Combine(root, ".create-" + Guid.NewGuid().ToString("N"));
        var output = Path.Combine(stage, "Mods");
        try
        {
            int number = 0;
            foreach (var mod in selection)
            {
                if (Ids.Equals(mod.Folder, library)) throw new InvalidDataException("不能把整个模组库作为一个模组");
                var folder = (++number).ToString("D3") + "-" + Path.GetFileName(mod.Folder);
                CopyTree(mod.Folder, Path.Combine(output, folder), true);
            }
            var actual = Validate(output);
            if (!new HashSet<string>(selection.Select(m => m.Id), Ids).SetEquals(actual.Mods.Select(m => m.Id)))
                throw new InvalidDataException("复制后的清单与选择不符");
            string roster = new System.Web.Script.Serialization.JavaScriptSerializer()
                .Serialize(actual.Mods.Select(m => m.Id).ToArray());
            File.WriteAllText(Path.Combine(stage, "selection.json"), roster);
            Directory.Move(stage, destination);
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, true);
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
}
