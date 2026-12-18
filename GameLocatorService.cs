using System;
using System.IO;
using System.Diagnostics;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Win32;

public class Installation
{
    public string Root;
    public string[] GameMissing, ApiMissing;
    public string GameVersion, ApiVersion;
    public string ApiState { get { return ApiMissing.Length == 0 ? "完整" :
        ApiMissing.Length == 3 ? "未检测到" : "安装不完整"; } }
}

public class GameLocatorService
{
    readonly string cache;
    public readonly List<string> Diagnostics = new List<string>();
    public GameLocatorService(string cacheFile) { cache = cacheFile; }

    public IEnumerable<string> SteamRoots()
    {
        foreach (var key in new[] { @"HKEY_CURRENT_USER\Software\Valve\Steam",
            @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam",
            @"HKEY_LOCAL_MACHINE\SOFTWARE\Valve\Steam" })
        {
            string path = null;
            Try(key, () => path = Registry.GetValue(key,
                key.Contains("CURRENT_USER") ? "SteamPath" : "InstallPath", null) as string);
            if (!String.IsNullOrWhiteSpace(path)) yield return path;
        }
    }

    void Try(string source, Action action)
    {
        try { action(); }
        catch (Exception e)
        {
            if (!(e is IOException || e is UnauthorizedAccessException ||
                e is ArgumentException || e is FormatException || e is NotSupportedException ||
                e is System.Security.SecurityException)) throw;
            Diagnostics.Add(source + " — " + e.Message);
        }
    }

    // Steam KeyValues: quoted scalars, nested objects and line comments.
    static IEnumerable<KeyValuePair<string,string>> ReadValues(string file)
    {
        string data = File.ReadAllText(file);
        var token = new Regex(@"\G(?:\s+|//[^\r\n]*|[{}]|""((?:\\.|[^""\\])*)"")");
        string key = null;
        int depth = 0;
        for (int pos = 0; pos < data.Length;)
        {
            Match m = token.Match(data, pos);
            if (!m.Success) throw new FormatException("无效的 Steam 清单");
            pos += m.Length;
            if (m.Value == "{" && key != null) { depth++; key = null; }
            else if (m.Value == "}" && key == null && depth > 0) depth--;
            else if (m.Groups[1].Success)
            {
                string value = m.Groups[1].Value.Replace(@"\\", @"\").Replace("\\\"", "\"");
                if (key == null) key = value;
                else
                {
                    if (depth == 1 || (depth == 2 && key.Equals("path", StringComparison.OrdinalIgnoreCase)))
                        yield return new KeyValuePair<string,string>(key, value);
                    key = null;
                }
            }
            else if (m.Value == "{" || m.Value == "}") throw new FormatException("清单嵌套错误");
        }
        if (key != null || depth != 0) throw new FormatException("清单不完整");
    }

    static string Normalize(string path)
    {
        if (!Regex.IsMatch(path, @"^[A-Za-z]:[\\/]") || path.IndexOf('\0') >= 0)
            throw new ArgumentException("需要本地绝对路径");
        var full = Path.GetFullPath(path);
        return full.Length == 3 ? full : full.TrimEnd('\\', '/');
    }

    static string[] Missing(string root, string name, string folder)
    {
        return new[] { name + ".exe", name + ".dll", folder }.Where(item =>
            item == folder ? !Directory.Exists(Path.Combine(root, item)) :
            !File.Exists(Path.Combine(root, item))).ToArray();
    }

    string VersionOf(string root, string name)
    {
        foreach (string ext in new[] { ".dll", ".exe" })
        {
            var file = Path.Combine(root, name + ext);
            if (!File.Exists(file)) continue;
            string version = null;
            Try(file, () => version = FileVersionInfo.GetVersionInfo(file).ProductVersion);
            if (!String.IsNullOrWhiteSpace(version)) return version;
        }
        return "未知";
    }

    public Installation Inspect(string path)
    {
        string root = Normalize(path);
        return new Installation { Root = root,
            GameMissing = Missing(root, "Stardew Valley", "Content"),
            ApiMissing = Missing(root, "StardewModdingAPI", "smapi-internal"),
            GameVersion = VersionOf(root, "Stardew Valley"),
            ApiVersion = VersionOf(root, "StardewModdingAPI") };
    }

    public void Confirm(string path)
    {
        var game = Inspect(path);
        if (game.GameMissing.Length != 0) throw new ArgumentException("游戏文件不完整");
        Directory.CreateDirectory(Path.GetDirectoryName(cache));
        File.WriteAllText(cache, game.Root);
    }

    public List<Installation> Find(IEnumerable<string> steam, IEnumerable<string> common, bool refresh)
    {
        Diagnostics.Clear();
        var results = new List<Installation>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Action<string> check = path => Try(path, () => {
            string root = Normalize(path);
            if (!seen.Add(root)) return;
            var game = Inspect(root);
            if (game.GameMissing.Length == 0) results.Add(game);
            else Diagnostics.Add(root + " 缺少 " + String.Join(", ", game.GameMissing));
        });
        if (!refresh && File.Exists(cache))
        {
            Try(cache, () => check(File.ReadAllText(cache)));
            if (results.Count > 0) return results;
        }

        var libraries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var scanned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in steam)
            Try(path, () => {
                string root = Normalize(path);
                if (!scanned.Add(root)) return;
                libraries.Add(root);
                var file = Path.Combine(root, "steamapps", "libraryfolders.vdf");
                Try(file, () => {
                    foreach (var pair in ReadValues(file))
                        if (pair.Key.Equals("path", StringComparison.OrdinalIgnoreCase) ||
                            Regex.IsMatch(pair.Key, @"^\d+$"))
                            Try(pair.Value, () => libraries.Add(Normalize(pair.Value)));
                });
            });
        foreach (string library in libraries)
        {
            var apps = Path.Combine(library, "steamapps");
            var file = Path.Combine(apps, "appmanifest_413150.acf");
            Try(file, () => {
                var fields = ReadValues(file).ToList();
                string dir = fields.FirstOrDefault(p => p.Key.Equals("installdir",
                    StringComparison.OrdinalIgnoreCase)).Value;
                if (String.IsNullOrWhiteSpace(dir) || dir.TrimEnd(' ', '.').Length == 0 ||
                    dir.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                    fields.Any(p => p.Key.Equals("appid", StringComparison.OrdinalIgnoreCase) &&
                        p.Value != "413150")) throw new FormatException("游戏 ID 或 installdir 无效");
                check(Path.Combine(apps, "common", dir));
            });
            var fallback = Path.Combine(apps, "common", "Stardew Valley");
            if (Directory.Exists(fallback)) check(fallback);
        }
        foreach (var path in common) if (Directory.Exists(path)) check(path);
        return results;
    }
}
