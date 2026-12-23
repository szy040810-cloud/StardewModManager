using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string, object>;

class Requirement
{
    public string Id, Minimum;
    public bool Required, Host;
}

class LocalMod
{
    public string[] Sources = new string[0];
    public string Name, Author, Version, Description, Id, Folder, EntryDll;
    public List<Requirement> Dependencies = new List<Requirement>();
}

class ModScanner
{
    public readonly HashSet<LocalMod> MissingMods = new HashSet<LocalMod>();
    public readonly List<LocalMod> Mods = new List<LocalMod>();
    public readonly List<string> Errors = new List<string>();
    public readonly List<string> Duplicates = new List<string>();
    public readonly List<string> Missing = new List<string>();
    public readonly List<string> Skipped = new List<string>();

    static Map ObjectMap(object value)
    {
        var map = value as Map;
        if (map == null) throw new FormatException("应为 JSON 对象");
        return new Map(map, StringComparer.OrdinalIgnoreCase);
    }

    static string Field(Map map, string key, bool required = false)
    {
        object raw;
        map.TryGetValue(key, out raw);
        var value = raw as string;
        if ((required && String.IsNullOrWhiteSpace(value)) || (raw != null && value == null))
            throw new FormatException(key + " 缺失或格式错误");
        return (value ?? "").Trim();
    }

    static Requirement ParseDependency(object item, bool host)
    {
        var map = ObjectMap(item);
        object required;
        if (!map.TryGetValue("IsRequired", out required)) required = true;
        if (!(required is bool)) throw new FormatException("IsRequired 应为布尔值");
        return new Requirement { Id = Field(map, "UniqueID", true), Host = host,
            Minimum = Field(map, "MinimumVersion"), Required = host || (bool)required };
    }

    // Remove comments and trailing commas only outside quoted strings.
    internal static string Clean(string text)
    {
        var result = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < text.Length; ++i)
        {
            char c = text[i], next = i + 1 < text.Length ? text[i + 1] : '\0';
            if (quoted && c == '\\' && next != '\0') { result.Append(c).Append(next); i++; continue; }
            if (c == '"') quoted = !quoted;
            if (!quoted && c == '/' && next == '/')
            {
                while (i < text.Length && text[i] != '\n' && text[i] != '\r') i++;
                result.Append(' ');
                continue;
            }
            if (!quoted && c == '/' && next == '*')
            {
                int end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (end < 0) throw new FormatException("注释未结束");
                i = end + 1;
                result.Append(' ');
                continue;
            }
            if (!quoted && (c == '}' || c == ']'))
            {
                int j = result.Length - 1;
                while (j >= 0 && Char.IsWhiteSpace(result[j])) j--;
                if (j >= 0 && result[j] == ',') result[j] = ' ';
            }
            result.Append(c);
        }
        return result.ToString();
    }

    public readonly List<string> Removed = new List<string>();
    public readonly List<string> BundleBackups = new List<string>();
    public readonly List<LocalMod> Backups = new List<LocalMod>();

    static LocalMod Read(FileInfo file)
    {
        if (file.Length > 2097152) throw new FormatException("清单超过 2 MiB");
        var json = Clean(File.ReadAllText(file.FullName, new UTF8Encoding(false, true)));
        var map = ObjectMap(new JavaScriptSerializer { RecursionLimit = 48 }.DeserializeObject(json));
        var mod = new LocalMod { Folder = file.DirectoryName, Name = Field(map, "Name", true),
            EntryDll = map.ContainsKey("EntryDll") ? Field(map,"EntryDll",true) : null, Author = Field(map, "Author"), Version = Field(map, "Version", true),
            Description = Field(map, "Description"), Id = Field(map, "UniqueID", true) };
        object value;
        if (map.TryGetValue("UpdateKeys", out value) && value is object[])
            mod.Sources = ((object[])value).OfType<string>().Where(k => !String.IsNullOrWhiteSpace(k)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (map.TryGetValue("ContentPackFor", out value) && value != null)
            mod.Dependencies.Add(ParseDependency(value, true));
        if (map.TryGetValue("Dependencies", out value) && value != null)
        {
            var items = value as object[];
            if (items == null) throw new FormatException("Dependencies 应为数组");
            foreach (var item in items) mod.Dependencies.Add(ParseDependency(item, false));
        }
        return mod;
    }

    public static ModScanner Scan(string root)
    {
        var report = new ModScanner();
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(root));
        while (pending.Count > 0)
        {
            var dir = pending.Pop();
            try
            {
                if (!dir.Exists) { report.Errors.Add(dir.FullName + " 不存在或不可读"); continue; }
                if ((dir.Attributes & FileAttributes.ReparsePoint) != 0)
                { report.Skipped.Add(dir.FullName); continue; }
                foreach (var child in dir.GetDirectories())
                {
                    if (System.Text.RegularExpressions.Regex.IsMatch(child.Name, @"^\.smm-removed-[0-9]{18}-[a-f0-9]{32}$") &&
                        (child.Attributes & FileAttributes.ReparsePoint)==0)
                    {
                        report.Removed.Add(child.FullName);
                        continue;
                    }
                    if (System.Text.RegularExpressions.Regex.IsMatch(child.Name, @"^\.smm-backup-(?:[0-9]{18}-)?[a-f0-9]{32}$") &&
                        (child.Attributes & FileAttributes.ReparsePoint) == 0)
                    {
                        try
                        {
                            if (File.Exists(Path.Combine(child.FullName,".smm-components.json")))
                            {
                                report.BundleBackups.Add(child.FullName);
                                continue;
                            }
                            var manifest = new FileInfo(Path.Combine(child.FullName,"manifest.json"));
                            if (manifest.Exists && (manifest.Attributes & FileAttributes.ReparsePoint) == 0)
                            {
                                report.Backups.Add(Read(manifest));
                                continue;
                            }
                        }
                        catch (Exception ex)
                        {
                            if (ex is OutOfMemoryException) throw;
                            report.Errors.Add(child.FullName + " — " + ex.Message);
                            continue;
                        }
                    }
                    if (child.Name.StartsWith(".", StringComparison.Ordinal))
                        report.Skipped.Add(child.FullName);
                    else pending.Push(child);
                }
                foreach (var file in dir.GetFiles("manifest.json"))
                {
                    if ((file.Attributes & FileAttributes.ReparsePoint) != 0)
                    { report.Skipped.Add(file.FullName); continue; }
                    report.Mods.Add(Read(file));
                }
            }
            catch (Exception e)
            {
                if (e is OutOfMemoryException) throw;
                report.Errors.Add(dir.FullName + " — " + e.Message);
            }
        }
        report.Mods.Sort((a,b) => StringComparer.OrdinalIgnoreCase.Compare(a.Folder, b.Folder));
        var byId = report.Mods.ToLookup(m => m.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var group in byId.Where(g => g.Count() > 1))
            report.Duplicates.Add(group.Key + " — " + String.Join(" | ", group.Select(m => m.Folder)));
        foreach (var mod in report.Mods)
            foreach (var dep in mod.Dependencies.Where(d => d.Required && !byId.Contains(d.Id)))
                { report.MissingMods.Add(mod); report.Missing.Add(mod.Id + " → " + dep.Id); }
        return report;
    }

    public void Print()
    {
        foreach (var mod in Mods)
        {
            Console.WriteLine("{0}  {1}  [{2}]  {3}", mod.Name, mod.Version, mod.Id, mod.Author);
            Console.WriteLine("  {0}\n  {1}", mod.Description, mod.Folder);
            foreach (var dep in mod.Dependencies)
                Console.WriteLine("  {0} {1}{2}", dep.Host ? "内容包宿主" : dep.Required ? "必需" : "可选",
                    dep.Id, dep.Minimum == "" ? "" : " >= " + dep.Minimum);
        }
        foreach (var item in Skipped) Console.WriteLine("跳过 " + item);
        foreach (var item in Errors) Console.WriteLine("读取异常 " + item);
        foreach (var item in Duplicates) Console.WriteLine("重复 ID " + item);
        foreach (var item in Missing) Console.WriteLine("未找到必需依赖 " + item);
        Console.WriteLine("清单 {0}，重复 ID 组 {1}，缺少必需依赖 {2}，读取异常 {3}，跳过 {4}",
            Mods.Count, Duplicates.Count, Missing.Count, Errors.Count, Skipped.Count);
    }
}
