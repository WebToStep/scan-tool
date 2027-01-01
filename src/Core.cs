using System;
using System.Collections.Generic;
using System.IO;
using System.Management;
using System.Text;
using System.Windows.Media.Imaging;

namespace ScanTool
{
    public enum ColorMode { Color, Gray, BlackWhite }
    public enum PaperSource { Flatbed, Feeder, FeederDuplex }

    public class ScannerInfo
    {
        public string Id;
        public string Name;
        public string Kind; // WIA, TWAIN, Сеть, Демо
        public IScanBackend Backend;
        /// <summary>Что есть у сканера: 1 — стекло, 2 — автоподатчик, 4 — две стороны; 0 — неизвестно.</summary>
        public int Sources;
        /// <summary>Другой драйвер этого же сканера: пробуем его, если основной не сработал.</summary>
        public ScannerInfo Spare;
        public override string ToString() { return Name; }

        public void Scan(ScanSettings s, Action<BitmapSource> onPage)
        {
            int pages = 0;
            try { Backend.Scan(this, s, delegate(BitmapSource b) { pages++; onPage(b); }); }
            catch (ScanException e)
            {
                if (Spare == null || pages > 0 || e.Final || s.Cancelled) throw;
                try { Spare.Scan(s, onPage); }
                catch (ScanException second) { if (second.Final) throw; throw new ScanException(e.Message, second); }
            }
        }

        static string Plain(string name)
        {
            var b = new StringBuilder();
            foreach (char c in name.ToLowerInvariant()) if (char.IsLetterOrDigit(c)) b.Append(c);
            return b.ToString();
        }

        /// <summary>«Canon MF3010» и «Canon MF3010 Series» — одно устройство: совпало название или номер модели.</summary>
        public static bool SameDevice(string a, string b)
        {
            string x = Plain(a), y = Plain(b);
            if (x.Length == 0 || y.Length == 0) return false;
            if (x.Contains(y) || y.Contains(x)) return true;
            foreach (string word in a.Split(' ', '-', '_', '(', ')', '/'))
            {
                string w = Plain(word);
                if (w.Length < 4 || w.IndexOfAny("0123456789".ToCharArray()) < 0) continue;
                foreach (string other in b.Split(' ', '-', '_', '(', ')', '/')) if (Plain(other) == w) return true;
            }
            return false;
        }

        /// <summary>
        /// Оставляет по одной строке на сканер. Основным берётся TWAIN: он отдаёт скан по ходу движения каретки,
        /// а WIA-драйверы часто только целиком в конце. Остальные драйверы становятся запасными.
        /// </summary>
        public static List<ScannerInfo> Merge(List<ScannerInfo> all)
        {
            var result = new List<ScannerInfo>();
            foreach (string kind in new[] { "TWAIN", "WIA", "Сеть", "" })
                foreach (var s in all)
                {
                    bool known = s.Kind == "TWAIN" || s.Kind == "WIA" || s.Kind == "Сеть";
                    if (s.Kind != kind && (known || kind != "")) continue;
                    // VueScan ставит свой TWAIN-источник; это программа, а не сканер.
                    if (s.Kind == "TWAIN" && s.Name.StartsWith("VueScan", StringComparison.OrdinalIgnoreCase)) continue;
                    var same = result.FindAll(r => r.Kind != s.Kind && SameDevice(r.Name, s.Name));
                    int twins = all.FindAll(o => o.Kind == s.Kind && SameDevice(o.Name, s.Name)).Count;
                    if (same.Count != 1 || twins != 1) { result.Add(s); continue; } // два одинаковых сканера не путаем
                    var last = same[0];
                    if (last.Sources == 0) last.Sources = s.Sources;
                    while (last.Spare != null) last = last.Spare;
                    last.Spare = s;
                }
            return result;
        }
    }
    public class ScanSettings
    {
        public int Dpi = 300;
        public ColorMode Mode = ColorMode.Color;
        public PaperSource Source = PaperSource.Flatbed;
        // Область в дюймах; Width == 0 означает всю доступную площадь.
        public double X, Y, Width, Height;
        /// <summary>Сюда сканер отдаёт строки по мере сканирования.</summary>
        public readonly LiveImage Live = new LiveImage();
        public volatile bool Cancelled;
    }

    /// <summary>Понятная пользователю ошибка сканирования.</summary>
    public class ScanException : Exception
    {
        /// <summary>Дело в самом сканере (бумага, крышка), другой драйвер не поможет.</summary>
        public bool Final;
        public ScanException(string message) : base(message) { }
        public ScanException(string message, Exception inner) : base(message, inner) { }
    }

    public interface IScanBackend
    {
        List<ScannerInfo> List();
        /// <summary>Вызывается в STA-потоке; onPage получает каждую страницу.</summary>
        void Scan(ScannerInfo scanner, ScanSettings settings, Action<BitmapSource> onPage);
    }

    public static class DriverCheck
    {
        /// <summary>USB-устройства, для которых Windows не нашла драйвер (код 28).</summary>
        public static List<string> DevicesWithoutDriver()
        {
            var result = new List<string>();
            try
            {
                using (var s = new ManagementObjectSearcher(
                    "SELECT Name, PNPDeviceID FROM Win32_PnPEntity WHERE ConfigManagerErrorCode = 28"))
                using (var found = s.Get())
                    foreach (ManagementObject o in found)
                    {
                        string id = Convert.ToString(o["PNPDeviceID"]);
                        string name = Convert.ToString(o["Name"]);
                        if (id.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase) && name.Length > 0)
                            result.Add(name);
                    }
            }
            catch (Exception) { /* WMI отключён: подсказку просто не показываем */ }
            return result;
        }
    }

    public static class Naming
    {
        public static string Expand(string template, DateTime now, string scanner, int number)
        {
            string s = (template ?? "")
                .Replace("{дата}", now.ToString("yyyy-MM-dd"))
                .Replace("{время}", now.ToString("HH-mm-ss"))
                .Replace("{сканер}", scanner ?? "")
                .Replace("{номер}", number.ToString("000"));
            var b = new StringBuilder();
            char[] bad = Path.GetInvalidFileNameChars();
            foreach (char c in s) b.Append(Array.IndexOf(bad, c) >= 0 ? '_' : c);
            s = b.ToString().Trim().TrimEnd('.');
            if (s.Length > 150) s = s.Substring(0, 150);
            return s.Length == 0 ? "Скан" : s;
        }

        /// <summary>Свободный путь: существующий файл никогда не перезаписывается.</summary>
        public static string FreePath(string folder, string template, string ext, DateTime now, string scanner)
        {
            bool numbered = (template ?? "").Contains("{номер}");
            for (int n = 1; ; n++)
            {
                string name = Expand(template, now, scanner, n);
                if (!numbered && n > 1) name += " (" + n + ")";
                string path = Path.Combine(folder, name + ext);
                if (!File.Exists(path)) return path;
            }
        }
    }

    public class Config
    {
        readonly string file;
        readonly Dictionary<string, string> values = new Dictionary<string, string>();

        public Config(string path)
        {
            file = path;
            try
            {
                if (File.Exists(file))
                    foreach (string line in File.ReadAllLines(file, Encoding.UTF8))
                    {
                        int i = line.IndexOf('=');
                        if (i > 0) values[line.Substring(0, i)] = line.Substring(i + 1);
                    }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        public string Get(string key, string fallback)
        {
            string v;
            return values.TryGetValue(key, out v) ? v : fallback;
        }

        public int GetInt(string key, int fallback)
        {
            int v;
            return int.TryParse(Get(key, ""), out v) ? v : fallback;
        }

        public void Set(string key, object value)
        {
            values[key] = Convert.ToString(value).Replace("\r", "").Replace("\n", "");
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                var lines = new List<string>();
                foreach (var p in values) lines.Add(p.Key + "=" + p.Value);
                File.WriteAllLines(file, lines.ToArray(), Encoding.UTF8);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
