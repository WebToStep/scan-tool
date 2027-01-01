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
        public string Title { get { return Name; } }
        public string Subtitle
        {
            get
            {
                return Kind == "WIA" ? "WIA  ·  драйвер Windows" : Kind == "TWAIN" ? "TWAIN  ·  драйвер производителя"
                    : Kind == "Сеть" ? "Сеть  ·  " + Id : Kind;
            }
        }
        public override string ToString() { return Name + "  ·  " + Kind; }
    }

    public class ScanSettings
    {
        public int Dpi = 300;
        public ColorMode Mode = ColorMode.Color;
        public PaperSource Source = PaperSource.Flatbed;
        public bool ShowDriverUi;
        // Область в дюймах; Width == 0 означает всю доступную площадь.
        public double X, Y, Width, Height;
        public IntPtr Owner;
        public volatile bool Cancelled;
    }

    /// <summary>Понятная пользователю ошибка сканирования.</summary>
    public class ScanException : Exception
    {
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
