using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Windows.Media.Imaging;
using System.Xml.Linq;

namespace ScanTool
{
    /// <summary>Сетевые сканеры eSCL (AirScan / Mopria): работают без драйвера.</summary>
    public class EsclBackend : IScanBackend
    {
        /// <summary>Адреса, добавленные вручную.</summary>
        public readonly List<string> Manual = new List<string>();

        public List<ScannerInfo> List()
        {
            var found = new Dictionary<string, string>();
            foreach (string url in Manual.ToArray())
            {
                string name = null;
                try { name = Model(url); } catch (Exception) { /* выключен: показываем адрес */ }
                found[url] = name ?? new Uri(url).Host;
            }
            foreach (var p in Discover(1800)) if (!found.ContainsKey(p.Key)) found[p.Key] = p.Value;
            return found.Select(p => new ScannerInfo { Id = p.Key, Name = p.Value, Kind = "Сеть", Backend = this, Sources = Sources(p.Key) }).ToList();
        }

        /// <summary>«192.168.1.20» → «http://192.168.1.20/eSCL/».</summary>
        public static string NormalizeAddress(string text)
        {
            text = (text ?? "").Trim();
            if (text.Length == 0) return null;
            if (!text.Contains("://")) text = "http://" + text;
            Uri u;
            if (!Uri.TryCreate(text, UriKind.Absolute, out u) || (u.Scheme != "http" && u.Scheme != "https")) return null;
            return u.AbsolutePath == "/" ? new Uri(u, "/eSCL/").ToString() : u.ToString().TrimEnd('/') + "/";
        }

        public static string Model(string url)
        {
            var x = Capabilities(url).Descendants().FirstOrDefault(e => e.Name.LocalName == "MakeAndModel");
            return x == null ? new Uri(url).Host : x.Value;
        }

        static int Sources(string url)
        {
            try
            {
                var names = Capabilities(url).Descendants().Select(e => e.Name.LocalName).ToList();
                return (names.Contains("PlatenInputCaps") ? 1 : 0) | (names.Contains("AdfSimplexInputCaps") ? 2 : 0) | (names.Contains("AdfDuplexInputCaps") ? 4 : 0);
            }
            catch (Exception) { return 0; } // не отвечает
        }

        static HttpWebRequest Request(string url, string method, int timeout)
        {
            var r = (HttpWebRequest)WebRequest.Create(url);
            r.Method = method;
            r.Timeout = timeout;
            r.ReadWriteTimeout = timeout;
            r.Proxy = null;
            r.AllowAutoRedirect = false;
            r.ServicePoint.Expect100Continue = false;
            return r;
        }

        static XDocument Capabilities(string url)
        {
            using (var a = Request(url + "ScannerCapabilities", "GET", 5000).GetResponse())
            using (var s = a.GetResponseStream()) return XDocument.Load(s);
        }

        static int ReadInt(XElement root, string name, int fallback)
        {
            var x = root.Descendants().FirstOrDefault(e => e.Name.LocalName == name);
            int v;
            return x != null && int.TryParse(x.Value, out v) ? v : fallback;
        }

        public void Scan(ScannerInfo scanner, ScanSettings s, Action<BitmapSource> onPage)
        {
            try { ScanCore(scanner.Id, s, onPage); }
            catch (WebException e)
            {
                var r = e.Response as HttpWebResponse;
                if (r == null) throw new ScanException(L.T("Сканер не отвечает по сети. Проверьте, что он включён и подключён к той же сети."), e);
                int code = (int)r.StatusCode;
                throw new ScanException(code == 503 ? L.T("Сканер занят. Подождите и повторите.")
                    : code == 401 || code == 403 ? L.T("Сканер требует вход. Отключите защиту сканирования в его веб-панели.")
                    : code == 409 ? L.T("Сканер отклонил параметры. Проверьте бумагу и выберите другое разрешение.")
                    : L.T("Сканер вернул ошибку HTTP ") + code + ".", e);
            }
            catch (System.Xml.XmlException e) { throw new ScanException(L.T("По этому адресу отвечает не сканер eSCL."), e); }
        }

        static void ScanCore(string url, ScanSettings s, Action<BitmapSource> onPage)
        {
            XDocument caps = Capabilities(url);
            bool feeder = s.Source != PaperSource.Flatbed;
            string wanted = !feeder ? "PlatenInputCaps" : s.Source == PaperSource.FeederDuplex ? "AdfDuplexInputCaps" : "AdfSimplexInputCaps";
            XElement input = caps.Descendants().FirstOrDefault(e => e.Name.LocalName == wanted);
            if (input == null)
                throw new ScanException(feeder ? L.T("Сканер не поддерживает такую подачу бумаги. Выберите «Стекло».") : L.T("У сканера нет стекла. Выберите автоподатчик."));

            var list = input.Descendants().Where(e => e.Name.LocalName == "XResolution")
                .Select(e => { int v; return int.TryParse(e.Value, out v) ? v : 0; }).Where(v => v > 0).ToList();
            int dpi = list.Count == 0 ? s.Dpi : list.OrderBy(v => Math.Abs(v - s.Dpi)).First();
            int maxW = ReadInt(input, "MaxWidth", 2550), maxH = ReadInt(input, "MaxHeight", 3508);
            int x = (int)(s.X * 300), y = (int)(s.Y * 300);
            int w = s.Width > 0 ? Math.Min((int)(s.Width * 300), maxW - x) : maxW;
            int h = s.Height > 0 ? Math.Min((int)(s.Height * 300), maxH - y) : maxH;
            string version = caps.Descendants().Where(e => e.Name.LocalName == "Version").Select(e => e.Value).FirstOrDefault() ?? "2.0";

            XNamespace scan = "http://schemas.hp.com/imaging/escl/2011/05/03", pwg = "http://www.pwg.org/schemas/2010/12/sm";
            var body = new XElement(scan + "ScanSettings",
                new XAttribute(XNamespace.Xmlns + "scan", scan.NamespaceName), new XAttribute(XNamespace.Xmlns + "pwg", pwg.NamespaceName),
                new XElement(pwg + "Version", version),
                new XElement(pwg + "ScanRegions", new XElement(pwg + "ScanRegion",
                    new XElement(pwg + "ContentRegionUnits", "escl:ThreeHundredthsOfInches"),
                    new XElement(pwg + "Height", h), new XElement(pwg + "Width", w),
                    new XElement(pwg + "XOffset", x), new XElement(pwg + "YOffset", y))),
                new XElement(pwg + "InputSource", feeder ? "Feeder" : "Platen"),
                new XElement(scan + "ColorMode", s.Mode == ColorMode.Color ? "RGB24" : "Grayscale8"),
                new XElement(scan + "XResolution", dpi), new XElement(scan + "YResolution", dpi),
                new XElement(pwg + "DocumentFormat", "image/jpeg"));
            if (feeder) body.Add(new XElement(scan + "Duplex", s.Source == PaperSource.FeederDuplex ? "true" : "false"));

            var post = Request(url + "ScanJobs", "POST", 30000);
            post.ContentType = "text/xml";
            byte[] bytes = Encoding.UTF8.GetBytes("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" + body);
            using (var o = post.GetRequestStream()) o.Write(bytes, 0, bytes.Length);
            string location;
            using (var a = (HttpWebResponse)post.GetResponse()) location = a.Headers["Location"];
            if (string.IsNullOrEmpty(location)) throw new ScanException(L.T("Сканер не создал задание."));
            // Хост берём свой: задание не должно увести запросы на чужой адрес.
            var root = new Uri(url);
            string job = new Uri(root, new Uri(root, location).AbsolutePath).ToString().TrimEnd('/');

            int pages = 0;
            bool finished = false;
            try
            {
                for (int wait = 0; !s.Cancelled; )
                {
                    try
                    {
                        using (var a = Request(job + "/NextDocument", "GET", 120000).GetResponse())
                        using (var i = a.GetResponseStream())
                        using (var m = new MemoryStream())
                        {
                            i.CopyTo(m);
                            m.Position = 0;
                            onPage(WiaBackend.WithDpi(Files.Load(m), dpi));
                        }
                        pages++;
                        wait = 0;
                    }
                    catch (WebException e)
                    {
                        var r = e.Response as HttpWebResponse;
                        int code = r == null ? 0 : (int)r.StatusCode;
                        if (code == 503 && ++wait < 60) { Thread.Sleep(1000); continue; }
                        if ((code == 404 || code == 410) && pages > 0) { finished = true; return; }
                        if (code == 404 || code == 410) throw new ScanException(L.T("Сканер не отдал ни одной страницы. Проверьте бумагу."), e);
                        throw;
                    }
                }
            }
            finally
            {
                if (!finished)
                    try { Request(job, "DELETE", 3000).GetResponse().Close(); } catch (WebException) { }
            }
        }

        // ---------- поиск в сети (mDNS) ----------

        static Dictionary<string, string> Discover(int milliseconds)
        {
            var records = new Mdns();
            var sockets = new List<UdpClient>();
            byte[] query = Mdns.Query("_uscan._tcp.local");
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var a in nic.GetIPProperties().UnicastAddresses)
                {
                    if (a.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    try
                    {
                        var u = new UdpClient(new IPEndPoint(a.Address, 0));
                        sockets.Add(u);
                        u.Send(query, query.Length, new IPEndPoint(IPAddress.Parse("224.0.0.251"), 5353));
                    }
                    catch (SocketException) { }
                }
            }
            DateTime end = DateTime.UtcNow.AddMilliseconds(milliseconds);
            while (DateTime.UtcNow < end)
            {
                foreach (var u in sockets)
                    try
                    {
                        while (u.Available > 0)
                        {
                            var from = new IPEndPoint(IPAddress.Any, 0);
                            records.Add(u.Receive(ref from), from.Address);
                        }
                    }
                    catch (SocketException) { }
                Thread.Sleep(50);
            }
            foreach (var u in sockets) u.Close();
            return records.Scanners();
        }
    }

    public class Mdns
    {
        class Service { public int Port; public IPAddress From; public string Path = "eSCL", Title; public bool HasSrv; }
        readonly Dictionary<string, Service> services = new Dictionary<string, Service>(StringComparer.OrdinalIgnoreCase);

        public static byte[] Query(string name)
        {
            var b = new List<byte> { 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0 };
            foreach (string part in name.Split('.'))
            {
                b.Add((byte)part.Length);
                b.AddRange(Encoding.ASCII.GetBytes(part));
            }
            b.AddRange(new byte[] { 0, 0, 12, 0x80, 1 }); // PTR, ответ напрямую
            return b.ToArray();
        }

        static int U16(byte[] d, int i) { return (d[i] << 8) | d[i + 1]; }

        static string Name(byte[] d, ref int i)
        {
            var s = new StringBuilder();
            int p = i, jumps = 0;
            bool jumped = false;
            while (true)
            {
                int n = d[p];
                if (n == 0) { p++; break; }
                if ((n & 0xC0) == 0xC0)
                {
                    if (!jumped) i = p + 2;
                    jumped = true;
                    if (++jumps > 20) throw new FormatException();
                    p = U16(d, p) & 0x3FFF;
                    continue;
                }
                if (s.Length > 0) s.Append('.');
                s.Append(Encoding.UTF8.GetString(d, p + 1, n));
                p += n + 1;
            }
            if (!jumped) i = p;
            return s.ToString();
        }

        /// <summary>Разбирает ответ; повреждённый пакет отбрасывается.</summary>
        public void Add(byte[] d, IPAddress from)
        {
            try
            {
                int i = 12, questions = U16(d, 4), count = U16(d, 6) + U16(d, 8) + U16(d, 10);
                for (int q = 0; q < questions; q++) { Name(d, ref i); i += 4; }
                for (int r = 0; r < count; r++)
                {
                    string name = Name(d, ref i);
                    int type = U16(d, i), length = U16(d, i + 8), data = i + 10;
                    i = data + length;
                    if (!name.EndsWith("._uscan._tcp.local", StringComparison.OrdinalIgnoreCase)) continue;
                    Service s;
                    if (!services.TryGetValue(name, out s)) services[name] = s = new Service { From = from };
                    if (type == 33) { s.Port = U16(d, data + 4); s.HasSrv = true; }
                    else if (type == 16)
                        for (int t = data; t < data + length; t += d[t] + 1)
                        {
                            string kv = Encoding.UTF8.GetString(d, t + 1, d[t]);
                            if (kv.StartsWith("rs=", StringComparison.OrdinalIgnoreCase)) s.Path = kv.Substring(3).Trim('/');
                            if (kv.StartsWith("ty=", StringComparison.OrdinalIgnoreCase)) s.Title = kv.Substring(3);
                        }
                }
            }
            catch (IndexOutOfRangeException) { }
            catch (ArgumentException) { }
            catch (FormatException) { }
        }

        public Dictionary<string, string> Scanners()
        {
            var r = new Dictionary<string, string>();
            foreach (var p in services)
                if (p.Value.HasSrv)
                {
                    string path = p.Value.Path.Length == 0 ? "" : p.Value.Path + "/";
                    string url = "http://" + p.Value.From + (p.Value.Port == 80 ? "" : ":" + p.Value.Port.ToString(CultureInfo.InvariantCulture)) + "/" + path;
                    r[url] = p.Value.Title ?? p.Key.Substring(0, p.Key.IndexOf("._uscan", StringComparison.OrdinalIgnoreCase));
                }
            return r;
        }
    }
}
