using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace WinBobLite
{
    static class JsonUtil
    {
        public static JavaScriptSerializer CreateSerializer()
        {
            var s = new JavaScriptSerializer();
            s.MaxJsonLength = 32 * 1024 * 1024;
            return s;
        }

        public static string Serialize(object obj)
        {
            return CreateSerializer().Serialize(obj);
        }

        public static Dictionary<string, object> DeserializeDict(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new Dictionary<string, object>();
            var obj = CreateSerializer().DeserializeObject(json) as Dictionary<string, object>;
            return obj ?? new Dictionary<string, object>();
        }

        public static object Deserialize(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            return CreateSerializer().DeserializeObject(json);
        }

        public static Dictionary<string, object> GetDict(Dictionary<string, object> d, string key)
        {
            if (d == null || !d.ContainsKey(key)) return new Dictionary<string, object>();
            return d[key] as Dictionary<string, object> ?? new Dictionary<string, object>();
        }

        public static string GetStr(Dictionary<string, object> d, string key, string def = "")
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return def;
            return Convert.ToString(d[key]);
        }

        public static bool GetBool(Dictionary<string, object> d, string key, bool def = false)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return def;
            try { return Convert.ToBoolean(d[key]); } catch { return def; }
        }

        public static int GetInt(Dictionary<string, object> d, string key, int def = 0)
        {
            if (d == null || !d.ContainsKey(key) || d[key] == null) return def;
            try { return Convert.ToInt32(d[key]); } catch { return def; }
        }

        public static List<string> GetStrList(Dictionary<string, object> d, string key)
        {
            var list = new List<string>();
            if (d == null || !d.ContainsKey(key) || d[key] == null) return list;
            var arr = d[key] as IEnumerable;
            if (arr != null && !(d[key] is string))
            {
                foreach (var item in arr)
                {
                    if (item != null) list.Add(Convert.ToString(item));
                }
            }
            return list;
        }
    }

    static class ConfigStore
    {
        public static readonly string AppDir = AppDomain.CurrentDomain.BaseDirectory;
        public static readonly string DataDir = ResolveDataDir();
        public static readonly string ConfigPath = Path.Combine(DataDir, "config.json");
        public static readonly string HistoryPath = Path.Combine(DataDir, "history.json");
        private static readonly object _fileLock = new object();

        static string ResolveDataDir()
        {
            string portable = Path.Combine(AppDir, "data");
            try
            {
                Directory.CreateDirectory(portable);
                string probe = Path.Combine(portable, ".write_probe");
                File.WriteAllText(probe, "1");
                File.Delete(probe);
                return portable;
            }
            catch
            {
                string fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinBob", "data");
                Directory.CreateDirectory(fallback);
                return fallback;
            }
        }

        public static Dictionary<string, object> DefaultShortcuts()
        {
            return new Dictionary<string, object>
            {
                { "selectionTranslate", "Alt+1" },
                { "ocrModal", "Alt+2" },
                { "focusInput", "Alt+A" },
                { "translate", "Enter" },
                { "clipOcr", "Alt+Shift+S" },
                { "copyFirst", "Alt+C" },
                { "swapLang", "Alt+X" },
                { "mergeLines", "Alt+M" },
                { "togglePlugins", "Alt+P" }
            };
        }

        public static Dictionary<string, object> DefaultConfig()
        {
            return new Dictionary<string, object>
            {
                {
                    "general", new Dictionary<string, object>
                    {
                        { "proxyUrl", "" },
                        { "themeStyle", "aurora" },
                        { "windowSize", "compact" },
                        { "alwaysOnTop", false },
                        { "autoTranslate", true },
                        { "autoTranslateDelay", 300 },
                        { "ocrMode", "local" },
                        { "defaultTargetLang", "zh" },
                        { "pluginOrder", new object[0] },
                        { "resultSortMode", "custom" }
                    }
                },
                { "shortcuts", DefaultShortcuts() },
                {
                    "plugins", new Dictionary<string, object>
                    {
                        { "dict_free", new Dictionary<string, object> { { "enabled", true } } },
                        {
                            "ai_llm", new Dictionary<string, object>
                            {
                                { "enabled", false },
                                { "preset", "deepseek" },
                                { "baseUrl", "https://api.deepseek.com/v1" },
                                { "apiKey", "" },
                                { "model", "deepseek-chat" },
                                { "visionModel", "gpt-4o-mini" }
                            }
                        },
                        { "bing_free", new Dictionary<string, object> { { "enabled", true } } },
                        { "google_free", new Dictionary<string, object> { { "enabled", true }, { "mirrorHost", "translate.googleapis.com" } } },
                        { "niutrans", new Dictionary<string, object> { { "enabled", false }, { "apiKey", "" } } },
                        { "caiyun", new Dictionary<string, object> { { "enabled", false }, { "token", "" } } },
                        { "tencent", new Dictionary<string, object> { { "enabled", false }, { "secretId", "" }, { "secretKey", "" }, { "region", "ap-beijing" } } },
                        { "volcengine", new Dictionary<string, object> { { "enabled", false }, { "accessKeyId", "" }, { "secretAccessKey", "" } } },
                        { "aliyun", new Dictionary<string, object> { { "enabled", false }, { "accessKeyId", "" }, { "accessKeySecret", "" } } },
                        { "deepl", new Dictionary<string, object> { { "enabled", false }, { "apiKey", "" }, { "customUrl", "" } } },
                        { "baidu", new Dictionary<string, object> { { "enabled", false }, { "appId", "" }, { "appKey", "" } } },
                        { "youdao", new Dictionary<string, object> { { "enabled", false }, { "appKey", "" }, { "appSecret", "" } } }
                    }
                }
            };
        }

        public static Dictionary<string, object> DeepMerge(Dictionary<string, object> target, Dictionary<string, object> source)
        {
            var result = new Dictionary<string, object>();
            if (target != null)
            {
                foreach (var kv in target) result[kv.Key] = kv.Value;
            }
            if (source == null) return result;
            foreach (var kv in source)
            {
                var srcDict = kv.Value as Dictionary<string, object>;
                var tgtDict = result.ContainsKey(kv.Key) ? result[kv.Key] as Dictionary<string, object> : null;
                if (srcDict != null && tgtDict != null)
                {
                    result[kv.Key] = DeepMerge(tgtDict, srcDict);
                }
                else if (kv.Value != null)
                {
                    result[kv.Key] = kv.Value;
                }
            }
            return result;
        }

        public static Dictionary<string, object> LoadConfig()
        {
            lock (_fileLock)
            {
                Directory.CreateDirectory(DataDir);
                if (!File.Exists(ConfigPath))
                {
                    var def = DefaultConfig();
                    File.WriteAllText(ConfigPath, JsonUtil.Serialize(def), new UTF8Encoding(false));
                    return def;
                }
                try
                {
                    string raw = File.ReadAllText(ConfigPath, Encoding.UTF8);
                    return DeepMerge(DefaultConfig(), JsonUtil.DeserializeDict(raw));
                }
                catch
                {
                    return DefaultConfig();
                }
            }
        }

        public static Dictionary<string, object> SaveConfig(Dictionary<string, object> patch)
        {
            lock (_fileLock)
            {
                var cur = LoadConfig();
                var next = DeepMerge(cur, patch);
                File.WriteAllText(ConfigPath, JsonUtil.Serialize(next), new UTF8Encoding(false));
                return next;
            }
        }

        public static List<Dictionary<string, object>> LoadHistory()
        {
            lock (_fileLock)
            {
                var list = new List<Dictionary<string, object>>();
                if (!File.Exists(HistoryPath)) return list;
                try
                {
                    var raw = JsonUtil.Deserialize(File.ReadAllText(HistoryPath, Encoding.UTF8)) as IEnumerable;
                    if (raw != null)
                    {
                        foreach (var item in raw)
                        {
                            var d = item as Dictionary<string, object>;
                            if (d != null) list.Add(d);
                        }
                    }
                }
                catch { }
                return list;
            }
        }

        public static List<Dictionary<string, object>> AddHistory(string src, string dst, string from, string to)
        {
            lock (_fileLock)
            {
                Directory.CreateDirectory(DataDir);
                string safeSrc = (src ?? "");
                if (safeSrc.Length > 400) safeSrc = safeSrc.Substring(0, 400);
                string safeDst = (dst ?? "");
                if (safeDst.Length > 400) safeDst = safeDst.Substring(0, 400);

                var list = LoadHistory();
                list.RemoveAll(x => JsonUtil.GetStr(x, "src") == safeSrc);
                list.Insert(0, new Dictionary<string, object>
                {
                    { "id", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString("x") },
                    { "src", safeSrc },
                    { "dst", safeDst },
                    { "from", string.IsNullOrEmpty(from) ? "auto" : from },
                    { "to", string.IsNullOrEmpty(to) ? "zh" : to },
                    { "time", DateTime.UtcNow.ToString("o") }
                });
                if (list.Count > 50) list = list.GetRange(0, 50);
                File.WriteAllText(HistoryPath, JsonUtil.Serialize(list), new UTF8Encoding(false));
                return list;
            }
        }

        public static List<Dictionary<string, object>> ClearHistory()
        {
            lock (_fileLock)
            {
                Directory.CreateDirectory(DataDir);
                File.WriteAllText(HistoryPath, "[]", new UTF8Encoding(false));
                return new List<Dictionary<string, object>>();
            }
        }
    }
}
