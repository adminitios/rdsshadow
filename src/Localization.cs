using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;

namespace RdsShadow
{
    public static class L
    {
        public static readonly string[] Codes = { "ru", "en", "zh-Hans", "hi", "es", "pt-BR", "fr", "de", "ja", "ko" };
        public static readonly string[] Names = { "Русский", "English", "简体中文", "हिन्दी", "Español", "Português (Brasil)", "Français", "Deutsch", "日本語", "한국어" };
        public static string Current { get; set; } = "ru";
        private static readonly Dictionary<string, string[]> entries = Read();
        private static string Unescape(string value) => value.Replace("\\u0020", " ").Replace("\\n", "\n").Replace("\\r", "\r").Replace("\\t", "\t");
        private static Dictionary<string, string[]> Read()
        {
            var result = new Dictionary<string, string[]>(StringComparer.Ordinal);
            using (var stream = typeof(L).Assembly.GetManifestResourceStream("RdsShadow.Strings"))
            {
                if (stream == null) throw new InvalidDataException("Missing UI language resources.");
                using (var reader = new StreamReader(stream))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
                        var values = line.Split('\t').Select(Unescape).ToArray();
                        if (values.Length != Codes.Length || values.Any(string.IsNullOrEmpty)) throw new InvalidDataException("Incomplete UI language resource.");
                        result.Add(values[0], values);
                    }
                }
            }
            return result;
        }
        public static string T(string source)
        {
            if (Current == "ru") return source;
            string[] values;
            int index = Array.IndexOf(Codes, Current);
            return entries.TryGetValue(source, out values) ? values[index < 0 ? 1 : index] : source;
        }
        public static string Resolve(string culture)
        {
            if (string.IsNullOrEmpty(culture)) return "en";
            if (culture.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return "zh-Hans";
            if (culture.StartsWith("pt", StringComparison.OrdinalIgnoreCase)) return "pt-BR";
            var code = culture.Split('-')[0].ToLowerInvariant();
            return Codes.Contains(code) ? code : "en";
        }
        public static string PreferenceFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RdsShadow", "language.txt");
        public static string Preference()
        {
            try { string code = File.ReadAllText(PreferenceFile).Trim(); return Codes.Contains(code) ? code : ""; }
            catch (IOException) { return ""; }
            catch (UnauthorizedAccessException) { return ""; }
        }
        public static void Initialize()
        {
            var code = Preference(); Current = code.Length == 0 ? Resolve(CultureInfo.CurrentUICulture.Name) : code;
        }
        public static void SavePreference(string code)
        {
            if (!Codes.Contains(code)) throw new ArgumentOutOfRangeException(nameof(code));
            Directory.CreateDirectory(Path.GetDirectoryName(PreferenceFile)); File.WriteAllText(PreferenceFile, code);
        }
        public static int Count => entries.Count;
        public static IEnumerable<string> Keys => entries.Keys;
    }
}
