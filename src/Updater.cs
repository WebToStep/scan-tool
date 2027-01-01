using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace ScanTool
{
    public sealed class UpdateInfo
    {
        public Version Version;
        public string Url, Sha256;
        public long Size;
    }

    /// <summary>
    /// Обновление из GitHub Releases, как в Disk Duplicator.
    ///
    /// Новый файл принимается, только если он взят из релизов этого проекта, его размер совпал с объявленным,
    /// а SHA-256 — с опубликованной. Работающий .exe в Windows можно переименовать: текущий становится «*.old»,
    /// новый занимает его имя, а старый удаляется при следующем запуске.
    /// </summary>
    public static class Updater
    {
        // Не const: проверки подставляют локальный сервер и чужой файл вместо программы.
        internal static string Api = "https://api.github.com/repos/WebToStep/scan-tool/releases/latest";
        internal static string DownloadPrefix = "https://github.com/WebToStep/scan-tool/releases/download/";
        internal static string ExePath = Assembly.GetExecutingAssembly().Location;
        const string AssetName = "ScanTool.exe";
        const long MaxSize = 64L << 20;

        internal static HttpWebRequest Request(string url)
        {
            ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; // TLS 1.2
            var r = (HttpWebRequest)WebRequest.Create(url);
            r.UserAgent = "ScanTool/" + Program.Version;
            r.Timeout = 15000;
            r.ReadWriteTimeout = 30000;
            r.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            return r;
        }

        /// <summary>Более новый релиз или null, если версия последняя. Без связи с GitHub бросает исключение.</summary>
        public static UpdateInfo Check()
        {
            string json;
            HttpWebRequest req = Request(Api);
            req.Accept = "application/vnd.github+json";
            using (WebResponse resp = req.GetResponse())
            using (var sr = new StreamReader(resp.GetResponseStream())) json = sr.ReadToEnd();

            var rel = new JavaScriptSerializer { MaxJsonLength = 8 << 20 }.Deserialize<Dictionary<string, object>>(json);
            Version latest;
            if (!Version.TryParse(Convert.ToString(Get(rel, "tag_name")).TrimStart('v', 'V'), out latest)
                || latest <= new Version(Program.Version)) return null;

            var u = new UpdateInfo { Version = latest };
            var assets = Get(rel, "assets") as IEnumerable;
            if (assets != null)
                foreach (object o in assets)
                {
                    var a = o as Dictionary<string, object>;
                    if (a == null || Convert.ToString(Get(a, "name")) != AssetName) continue;
                    u.Url = Convert.ToString(Get(a, "browser_download_url"));
                    u.Size = Convert.ToInt64(Get(a, "size") ?? 0);
                    string digest = Convert.ToString(Get(a, "digest"));
                    if (digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) u.Sha256 = digest.Substring(7);
                }
            if (string.IsNullOrEmpty(u.Sha256))
            {
                Match m = Regex.Match(Convert.ToString(Get(rel, "body")), @"SHA-256\W{1,4}([0-9a-fA-F]{64})");
                if (m.Success) u.Sha256 = m.Groups[1].Value;
            }
            if (u.Url == null || !u.Url.StartsWith(DownloadPrefix, StringComparison.Ordinal)
                || string.IsNullOrEmpty(u.Sha256) || u.Sha256.Length != 64 || u.Size <= 0 || u.Size > MaxSize)
                throw new IOException(L.T("В релизе нет файла программы, который можно проверить."));
            u.Sha256 = u.Sha256.ToLowerInvariant();
            return u;
        }

        static object Get(Dictionary<string, object> d, string key)
        {
            object v;
            return d.TryGetValue(key, out v) ? v : null;
        }

        /// <summary>Скачивает релиз, проверяет и ставит на место работающей программы.</summary>
        public static void Apply(UpdateInfo u, Action<int> percent)
        {
            string exe = ExePath, fresh = exe + ".new", old = exe + ".old";
            string Damaged = L.T("Скачанный файл не прошёл проверку и был удалён.");
            try
            {
                string hash;
                long total = 0;
                using (WebResponse resp = Request(u.Url).GetResponse())
                using (Stream net = resp.GetResponseStream())
                using (var fs = new FileStream(fresh, FileMode.Create, FileAccess.Write, FileShare.None))
                using (SHA256 sha = SHA256.Create())
                {
                    var buf = new byte[65536];
                    int n, shown = -1;
                    while ((n = net.Read(buf, 0, buf.Length)) > 0)
                    {
                        total += n;
                        if (total > u.Size) throw new IOException(Damaged);
                        sha.TransformBlock(buf, 0, n, null, 0);
                        fs.Write(buf, 0, n);
                        int p = (int)(total * 100 / u.Size);
                        if (p != shown && percent != null) percent(shown = p);
                    }
                    sha.TransformFinalBlock(buf, 0, 0);
                    hash = BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
                    fs.Flush(true);
                }
                var head = new byte[2];
                using (FileStream fs = File.OpenRead(fresh)) fs.Read(head, 0, 2);
                if (total != u.Size || hash != u.Sha256 || head[0] != 'M' || head[1] != 'Z') throw new IOException(Damaged);

                if (File.Exists(old)) File.Delete(old);
                File.Move(exe, old);
                try { File.Move(fresh, exe); }
                catch { File.Move(old, exe); throw; }
            }
            catch
            {
                try { File.Delete(fresh); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                throw;
            }
        }

        public static void StartNew()
        {
            Process.Start(new ProcessStartInfo(ExePath) { UseShellExecute = false });
        }

        /// <summary>Убирает то, что осталось от прошлого обновления.</summary>
        public static void CleanupOld()
        {
            string exe = ExePath;
            ThreadPool.QueueUserWorkItem(delegate
            {
                foreach (string f in new[] { exe + ".old", exe + ".new" })
                    for (int i = 0; i < 10 && File.Exists(f); i++)
                        try { File.Delete(f); }
                        catch (Exception) { Thread.Sleep(500); } // прежний процесс ещё закрывается
            });
        }
    }
}
