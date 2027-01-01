using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ScanTool
{
    static class Tests
    {
        static int failed;
        static void Check(string name, bool ok) { Console.WriteLine((ok ? "ok    " : "FAIL  ") + name); if (!ok) failed++; }
        static void Try(string name, Action a)
        {
            try { a(); }
            catch (Exception e) { Check(name + ": " + e, false); }
        }

        [STAThread]
        static int Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            string dir = args[0];
            if (Directory.Exists(dir)) throw new InvalidOperationException("Нужна новая папка: " + dir);
            Directory.CreateDirectory(dir);
            Try("naming", delegate { Names(dir); });
            Try("image", Image);
            Try("save", delegate { Save(dir); });
            Try("dib", Dib);
            Try("wia", Wia);
            Try("twain", delegate { Console.WriteLine("      TWAIN: " + string.Join(", ", new TwainBackend().List().Select(s => s.Name).ToArray())); Check("TWAIN: список получен", true); });
            Try("mdns", MdnsParse);
            Try("escl", Escl);
            Try("update", delegate { Update(dir); });
            Try("drivers", Drivers);
            Try("features", delegate { Features(dir); });
            Try("tesseract", Tesseract);
            Try("window", delegate { Windows(dir); });
            Console.WriteLine("      Без драйвера: " + string.Join(", ", DriverCheck.DevicesWithoutDriver().ToArray()));
            Console.WriteLine(failed == 0 ? "ВСЕ ПРОВЕРКИ ПРОЙДЕНЫ" : "ОШИБОК: " + failed);
            return failed == 0 ? 0 : 1;
        }

        static void Names(string dir)
        {
            var t = new DateTime(2027, 1, 2, 3, 4, 5);
            Check("имя: подстановки", Naming.Expand("Скан {дата} {время} {номер} {сканер}", t, "HP", 7) == "Скан 2027-01-02 03-04-05 007 HP");
            Check("имя: запрещённые символы", Naming.Expand("a/b:c*", t, "", 1) == "a_b_c_");
            Check("имя: пустое", Naming.Expand("  ", t, "", 1) == "Скан");
            File.WriteAllText(Path.Combine(dir, "x 001.pdf"), "");
            File.WriteAllText(Path.Combine(dir, "y.pdf"), "");
            Check("имя: следующий номер", Naming.FreePath(dir, "x {номер}", ".pdf", t, "").EndsWith("x 002.pdf"));
            Check("имя: без перезаписи", Naming.FreePath(dir, "y", ".pdf", t, "").EndsWith("y (2).pdf"));
        }

        static void Image()
        {
            var r = new Raw(4, 2, 100);
            r.D[0] = 200; // левый верхний пиксель
            Raw c = r.Rotate90(true), l = r.Rotate90(false);
            Check("поворот вправо", c.W == 2 && c.H == 4 && c.D[3] == 200);
            Check("поворот влево", l.D[(3 * 2) * 3] == 200);
            Check("отражение", r.Mirror().D[9] == 200);
            Raw doc = Raw.From(DemoBackend.Draw(100, 1));
            double a = doc.FindSkew();
            Console.WriteLine("      наклон демо-страницы: " + a.ToString("0.00"));
            Check("наклон найден (2°)", Math.Abs(a - 2) < 0.25);
            Check("наклон исправлен", Math.Abs(doc.Deskew(a).FindSkew()) < 0.25);
            Raw k = doc.AutoCrop();
            Check("поля убраны", k.W < doc.W && k.H < doc.H && k.W > doc.W / 2);
            var blank = new Raw(200, 200, 100);
            for (int i = 0; i < blank.D.Length; i++) blank.D[i] = 250;
            Check("пустой лист не обрезается", ReferenceEquals(blank.AutoCrop(), blank));
            new Adjust { Mode = ColorMode.BlackWhite }.Apply(blank);
            Check("пустой лист остаётся белым", blank.D.All(b => b == 255));
            new Adjust { Mode = ColorMode.BlackWhite }.Apply(doc);
            Check("ч/б: только 0 и 255", doc.D.All(b => b == 0 || b == 255) && doc.D.Contains((byte)0));
        }

        static void Save(string dir)
        {
            var list = new List<ScanPage>();
            foreach (ColorMode m in new[] { ColorMode.Color, ColorMode.Gray, ColorMode.BlackWhite })
                list.Add(ScanPage.Create(DemoBackend.Draw(150, list.Count + 1), dir, new Adjust { Mode = m }));
            foreach (string f in new[] { "PDF", "TIFF", "JPG", "PNG", "BMP" })
            {
                var saved = MainWindow.SavePages(list, Path.Combine(dir, "out"), "doc {номер}", f, false, 85, "");
                Check(f + ": число файлов", saved.Count == (f == "PDF" || f == "TIFF" ? 1 : 3));
                if (f == "PDF") continue;
                using (var s = File.OpenRead(saved[0]))
                {
                    var d = BitmapDecoder.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                    Check(f + ": читается, DPI " + d.Frames[0].DpiX.ToString("0.#"), d.Frames[0].PixelWidth == 1240 && Math.Abs(d.Frames[0].DpiX - 150) < 1
                        && d.Frames.Count == (f == "TIFF" ? 3 : 1));
                }
            }
            Check("PDF отдельно", MainWindow.SavePages(list, Path.Combine(dir, "sep"), "doc", "PDF", true, 85, "").Count == 3);
            Check("нет .tmp", Directory.GetFiles(dir, "*.tmp", SearchOption.AllDirectories).Length == 0);
        }

        static void Dib()
        {
            byte[] bmp;
            using (var m = new MemoryStream()) { Files.Encode(new BmpBitmapEncoder(), Raw.From(DemoBackend.Draw(100, 1)).ToBitmap(), m); bmp = m.ToArray(); }
            IntPtr p = Marshal.AllocHGlobal(bmp.Length);
            Marshal.Copy(bmp, 14, p, bmp.Length - 14);
            BitmapSource b = TwainBackend.FromDibPointer(p, 100);
            Marshal.FreeHGlobal(p);
            Check("TWAIN: изображение из DIB", b.PixelWidth == 827 && Math.Abs(b.DpiX - 100) < 1);
            var area = (CroppedBitmap)TwainBackend.Crop(b, new ScanSettings { X = 1, Y = 2, Width = 4, Height = 3 });
            Check("TWAIN: вырезание области", area.SourceRect.X == 100 && area.SourceRect.Y == 200 && area.PixelWidth == 400 && area.PixelHeight == 300);
            Check("TWAIN: область не выходит за лист", TwainBackend.Crop(b, new ScanSettings { X = 8, Y = 1, Width = 4, Height = 3 }).PixelWidth == 27);
        }

        static void Wia()
        {
            Console.WriteLine("      WIA: сканеров " + new WiaBackend().List().Count);
            // Свойства фильтра используют тот же COM-интерфейс, что и свойства сканера.
            dynamic process = Activator.CreateInstance(Type.GetTypeFromProgID("WIA.ImageProcess"));
            object scale = null;
            foreach (dynamic i in process.FilterInfos) if ((string)i.Name == "Scale") scale = i.FilterID;
            process.Filters.Add((string)scale);
            object filter = null;
            foreach (object f in process.Filters) filter = f;
            Check("WIA: запись свойства", WiaBackend.SetValue(filter, "MaximumWidth", 123) && Convert.ToInt32(WiaBackend.GetValue(filter, "MaximumWidth")) == 123);
            Check("WIA: неизвестное свойство", !WiaBackend.SetValue(filter, 6147, 300));
        }

        static void MdnsParse()
        {
            var b = new List<byte> { 0, 0, 0x84, 0, 0, 0, 0, 2, 0, 0, 0, 0 };
            Action<string> str = s => { var x = Encoding.UTF8.GetBytes(s); b.Add((byte)x.Length); b.AddRange(x); };
            str("Мой МФУ"); str("_uscan"); str("_tcp"); str("local"); b.Add(0);
            b.AddRange(new byte[] { 0, 33, 0, 1, 0, 0, 0, 9, 0, 8, 0, 0, 0, 0, 0x1F, 0x90, 0xC0, 12 });
            b.AddRange(new byte[] { 0xC0, 12, 0, 16, 0, 1, 0, 0, 0, 9, 0, 17 });
            str("rs=eSCL"); str("ty=HP 100");
            b[b.Count - 19] = (byte)18;
            var m = new Mdns();
            m.Add(b.ToArray(), IPAddress.Parse("10.0.0.5"));
            m.Add(new byte[] { 1, 2, 3 }, IPAddress.Loopback);
            var r = m.Scanners();
            Check("mDNS: адрес и имя", r.Count == 1 && r.First().Key == "http://10.0.0.5:8080/eSCL/" && r.First().Value == "HP 100");
            Check("адрес по IP", EsclBackend.NormalizeAddress("192.168.1.20") == "http://192.168.1.20/eSCL/" && EsclBackend.NormalizeAddress("ftp://x") == null);
        }

        static void Escl()
        {
            const string root = "http://localhost:18765/";
            byte[] jpeg = Files.Jpeg(DemoBackend.Draw(200, 1), 80);
            string job = "";
            int served = 0;
            using (var l = new HttpListener())
            {
                l.Prefixes.Add(root);
                l.Start();
                var t = new Thread(delegate()
                {
                    try
                    {
                        while (true)
                        {
                            var c = l.GetContext();
                            string path = c.Request.Url.AbsolutePath;
                            byte[] body = new byte[0];
                            if (path.EndsWith("ScannerCapabilities"))
                                body = Encoding.UTF8.GetBytes("<s:ScannerCapabilities xmlns:s='a' xmlns:p='b'><p:Version>2.63</p:Version><p:MakeAndModel>Test MFP</p:MakeAndModel>"
                                    + "<s:Adf><s:AdfSimplexInputCaps><s:MaxWidth>2550</s:MaxWidth><s:MaxHeight>3508</s:MaxHeight><s:XResolution>200</s:XResolution><s:XResolution>600</s:XResolution></s:AdfSimplexInputCaps></s:Adf></s:ScannerCapabilities>");
                            else if (c.Request.HttpMethod == "POST")
                            {
                                job = new StreamReader(c.Request.InputStream).ReadToEnd();
                                c.Response.StatusCode = 201;
                                c.Response.Headers["Location"] = "http://evil.example/eSCL/ScanJobs/1";
                            }
                            else if (path.EndsWith("NextDocument"))
                            {
                                served++;
                                if (served == 1) c.Response.StatusCode = 503;
                                else if (served <= 3) body = jpeg;
                                else c.Response.StatusCode = 404;
                            }
                            c.Response.OutputStream.Write(body, 0, body.Length);
                            c.Response.Close();
                        }
                    }
                    catch (HttpListenerException) { }
                    catch (ObjectDisposedException) { }
                });
                t.IsBackground = true;
                t.Start();
                string url = root + "eSCL/";
                Check("eSCL: модель", EsclBackend.Model(url) == "Test MFP");
                var got = new List<BitmapSource>();
                var info = new ScannerInfo { Id = url };
                new EsclBackend().Scan(info, new ScanSettings { Dpi = 300, Source = PaperSource.Feeder, Width = 8.27, Height = 11.69 }, got.Add);
                Check("eSCL: две страницы", got.Count == 2 && got[0].PixelWidth == 1654);
                Check("eSCL: ближайшее разрешение", job.Contains("<scan:XResolution>200<") && job.Contains(">Feeder<"));
                try { new EsclBackend().Scan(info, new ScanSettings(), got.Add); Check("eSCL: нет стекла", false); }
                catch (ScanException) { Check("eSCL: нет стекла", true); }
            }
        }

        static void Wait(Func<bool> ready)
        {
            DateTime end = DateTime.UtcNow.AddSeconds(20);
            while (!ready() && DateTime.UtcNow < end)
            {
                var f = new DispatcherFrame();
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate { f.Continue = false; }));
                Dispatcher.PushFrame(f);
                Thread.Sleep(20);
            }
        }

        static void Update(string dir)
        {
            const string root = "http://localhost:18766/";
            byte[] program = Encoding.ASCII.GetBytes("MZ" + new string('x', 200000));
            string good, tag = "v9.0.0", url = root + "dl/ScanTool.exe", digest;
            using (var sha = System.Security.Cryptography.SHA256.Create()) good = BitConverter.ToString(sha.ComputeHash(program)).Replace("-", "").ToLowerInvariant();
            digest = good;
            string exe = Path.Combine(dir, "update.exe"), was = Updater.ExePath, api = Updater.Api, prefix = Updater.DownloadPrefix;
            File.WriteAllText(exe, "прежняя");
            Updater.ExePath = exe;
            Updater.Api = root + "latest";
            Updater.DownloadPrefix = root + "dl/";
            try
            {
                using (var l = new HttpListener())
                {
                    l.Prefixes.Add(root);
                    l.Start();
                    var t = new Thread(delegate()
                    {
                        try
                        {
                            while (true)
                            {
                                var c = l.GetContext();
                                byte[] body = c.Request.Url.AbsolutePath == "/latest" ? Encoding.UTF8.GetBytes("{\"tag_name\":\"" + tag
                                    + "\",\"assets\":[{\"name\":\"ScanTool.exe\",\"size\":" + program.Length + ",\"digest\":\"sha256:" + digest
                                    + "\",\"browser_download_url\":\"" + url + "\"}]}") : program;
                                c.Response.OutputStream.Write(body, 0, body.Length);
                                c.Response.Close();
                            }
                        }
                        catch (HttpListenerException) { }
                        catch (ObjectDisposedException) { }
                    });
                    t.IsBackground = true;
                    t.Start();

                    tag = "v" + Program.Version;
                    Check("обновление: та же версия не предлагается", Updater.Check() == null);
                    tag = "v9.0.0";
                    UpdateInfo u = Updater.Check();
                    Check("обновление: новая версия найдена", u != null && u.Version == new Version(9, 0, 0));
                    u.Sha256 = new string('0', 64);
                    bool refused = false;
                    try { Updater.Apply(u, null); } catch (IOException) { refused = true; }
                    Check("обновление: подменённый файл отвергнут", refused && File.ReadAllText(exe) == "прежняя" && !File.Exists(exe + ".new") && !File.Exists(exe + ".old"));
                    url = root + "other/ScanTool.exe";
                    refused = false;
                    try { Updater.Check(); } catch (IOException) { refused = true; }
                    Check("обновление: чужой адрес отвергнут", refused);
                    url = root + "dl/ScanTool.exe";
                    int last = 0;
                    Updater.Apply(Updater.Check(), p => last = p);
                    Check("обновление: файл заменён", last == 100 && File.ReadAllBytes(exe).SequenceEqual(program) && File.ReadAllText(exe + ".old") == "прежняя");
                    Updater.CleanupOld();
                    Wait(() => !File.Exists(exe + ".old"));
                    Check("обновление: старый файл убран", !File.Exists(exe + ".old"));
                }
            }
            finally { Updater.ExePath = was; Updater.Api = api; Updater.DownloadPrefix = prefix; }
        }

        class Fake : IScanBackend
        {
            public string Error; public bool Final; public int Calls;
            public List<ScannerInfo> List() { return null; }
            public void Scan(ScannerInfo i, ScanSettings s, Action<BitmapSource> onPage)
            {
                Calls++;
                if (Error != null) throw new ScanException(Error) { Final = Final };
                onPage(DemoBackend.Draw(50, 1));
            }
        }

        static void Drivers()
        {
            var twain = new Fake { Error = "нет связи" };
            var wia = new Fake();
            Func<string, string, IScanBackend, ScannerInfo> make = (n, k, b) => new ScannerInfo { Id = k + n, Name = n, Kind = k, Backend = b };
            var one = ScannerInfo.Merge(new List<ScannerInfo> { make("Canon MF3010", "WIA", wia), make("Canon MF3010", "TWAIN", twain), make("VueScan TWAIN", "TWAIN", twain) });
            Check("драйвер: один сканер — одна строка", one.Count == 1 && one[0].Kind == "TWAIN" && one[0].Spare.Kind == "WIA");
            int got = 0;
            one[0].Scan(new ScanSettings(), b => got++);
            Check("драйвер: при сбое берётся запасной", got == 1 && twain.Calls == 1 && wia.Calls == 1);
            twain.Final = true;
            try { one[0].Scan(new ScanSettings(), b => got++); Check("драйвер: открытая крышка", false); }
            catch (ScanException e) { Check("драйвер: ошибка бумаги не повторяется", e.Message == "нет связи" && wia.Calls == 1); }
            Check("драйвер: разные модели не сливаются", ScannerInfo.Merge(new List<ScannerInfo> { make("Canon MF3010", "WIA", wia), make("Canon LiDE 300", "TWAIN", twain) }).Count == 2);
            Check("драйвер: два одинаковых сканера остаются", ScannerInfo.Merge(new List<ScannerInfo> { make("HP 100", "WIA", wia), make("HP 100", "WIA", wia), make("HP 100", "TWAIN", twain) }).Count == 3);
        }

        static void Features(string dir)
        {
            var blank = new Raw(600, 800, 100);
            for (int i = 0; i < blank.D.Length; i++) blank.D[i] = (byte)(228 + i % 5);
            Check("пустая страница распознана", blank.IsBlank());
            Check("страница с текстом не пустая", !Raw.From(DemoBackend.Draw(100, 1)).IsBlank());
            var line = new Raw(600, 800, 100);
            for (int i = 0; i < line.D.Length; i++) line.D[i] = 230;
            for (int y = 100; y < 108; y++)
                for (int x = 60; x < 400; x += 3) line.D[(y * 600 + x) * 3] = line.D[(y * 600 + x) * 3 + 1] = line.D[(y * 600 + x) * 3 + 2] = 20;
            Check("одна строка текста не пустая", !line.IsBlank());

            var paper = new Raw(200, 200, 100);
            for (int i = 0; i < paper.D.Length; i += 3) { paper.D[i] = 190; paper.D[i + 1] = 215; paper.D[i + 2] = 225; }
            for (int y = 50; y < 100; y++)
                for (int x = 50; x < 100; x++) paper.D[(y * 200 + x) * 3] = paper.D[(y * 200 + x) * 3 + 1] = paper.D[(y * 200 + x) * 3 + 2] = 30;
            new Adjust { Clean = true }.Apply(paper);
            Check("очистка фона: бумага белая, текст тёмный", paper.D[0] == 255 && paper.D[1] == 255 && paper.D[2] == 255 && paper.D[(75 * 200 + 75) * 3] < 60);
            var photo = new Raw(256, 100, 100);
            for (int i = 0; i < photo.D.Length; i++) photo.D[i] = (byte)(i / 3 % 256);
            byte[] was = (byte[])photo.D.Clone();
            new Adjust { Clean = true }.Apply(photo);
            Check("очистка фона: фотография не меняется", photo.D.SequenceEqual(was));

            if (!Ocr.Available) { Console.WriteLine("      OCR в этой Windows недоступен, его проверки пропущены"); return; }
            var lines = Ocr.Read(DemoBackend.Draw(200, 1));
            string all = string.Join(" ", lines.Select(l => l.Text).ToArray());
            Console.WriteLine("      OCR (" + Ocr.Language + "): " + (all.Length > 60 ? all.Substring(0, 60) : all));
            Check("OCR: текст прочитан", all.Contains("Пример документа"));
            string pdf = Path.Combine(dir, "ocr.pdf");
            Files.SavePdf(pdf, 2, i => Raw.From(DemoBackend.Draw(150, i + 1)), i => ColorMode.Color, 80, r => Ocr.Read(r.ToBitmap()));
            string body = Encoding.GetEncoding(28591).GetString(File.ReadAllBytes(pdf));
            Check("PDF: есть текстовый слой", body.Contains("/ToUnicode") && body.Contains("beginbfchar") && body.Contains("<0421>"));
        }

        /// <summary>Идёт, только если задана папка SCANTOOL_TESS: недостающие файлы Tesseract скачиваются в неё из сети.</summary>
        static void Tesseract()
        {
            string folder = Environment.GetEnvironmentVariable("SCANTOOL_TESS");
            if (string.IsNullOrEmpty(folder)) { Console.WriteLine("      SCANTOOL_TESS не задана, проверка Tesseract пропущена"); return; }
            Tess.Folder = folder;
            if (!Tess.Installed)
            {
                int last = -1;
                Tess.Install(p => last = p);
                Check("Tesseract: загрузка и проверка файлов (" + last + "%)", Tess.Installed && last == 100 && Directory.GetFiles(folder).Length == 5);
            }
            var v = new DrawingVisual();
            string[] rows = { "Қазақстан Республикасы Денсаулық сақтау министрлігі", "Ақтөбе қаласы, емхана №4, дәрігердің қорытындысы", "Справка выдана 01.01.2027, total 12 500 KZT" };
            using (var d = v.RenderOpen())
            {
                d.DrawRectangle(Brushes.White, null, new Rect(0, 0, 1600, 500));
                for (int i = 0; i < rows.Length; i++)
                    d.DrawText(new FormattedText(rows[i], System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Times New Roman"), 44, Brushes.Black), new Point(70, 70 + i * 120));
            }
            var b = new RenderTargetBitmap(1600, 500, 96, 96, PixelFormats.Pbgra32);
            b.Render(v);
            Ocr.Kind = "tesseract";
            try
            {
                DateTime t = DateTime.UtcNow;
                var lines = Ocr.Read(WiaBackend.WithDpi(b, 300));
                foreach (var l in lines) Console.WriteLine("      " + l.Text);
                Console.WriteLine("      время: " + (int)(DateTime.UtcNow - t).TotalMilliseconds + " мс");
                string all = string.Join(" ", lines.Select(l => l.Text).ToArray());
                Check("Tesseract: казахские буквы прочитаны", all.Contains("Қазақстан") && all.Contains("Денсаулық") && all.Contains("Ақтөбе") && all.Contains("дәрігердің"));
                Check("Tesseract: русский и английский в той же странице", all.Contains("Справка") && all.Contains("total"));
                Check("Tesseract: слова с местом на листе", lines.Count == 3 && lines[0].Words[0].W > 20 && lines[1].Words[0].Y > lines[0].Words[0].Y);
            }
            finally { Ocr.Kind = "windows"; Tess.Reset(); }
        }

        static void Shot(Window w, string path)
        {
            int n = 0;
            Wait(() => ++n > 15);
            var root = (FrameworkElement)w.Content;
            var v = new DrawingVisual();
            using (var d = v.RenderOpen())
            {
                d.DrawRectangle(w.Background, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
                d.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
            }
            var b = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            b.Render(v);
            using (var s = File.Create(path)) Files.Encode(new PngBitmapEncoder(), b, s);
        }

        static void Windows(string dir)
        {
            foreach (bool demo in new[] { false, true })
            {
                var m = new MainWindow(new Config(Path.Combine(dir, "settings-" + demo + ".txt")), dir, demo);
                m.Window.ShowActivated = false;
                m.Window.Show();
                var text = (System.Windows.Controls.TextBlock)m.Window.FindName("StatusText");
                var list = (System.Windows.Controls.ListBox)m.Window.FindName("PagesBox");
                m.Refresh();
                Wait(() => text.Text != "Ищу сканеры…");
                Console.WriteLine("      статус: " + text.Text);
                if (demo)
                {
                    ((System.Windows.Controls.ComboBox)m.Window.FindName("SourceBox")).SelectedIndex = 1;
                    DemoBackend.Delay = 12;
                    m.StartScan(false, false);
                    var picture = (System.Windows.Controls.Image)m.Window.FindName("Picture");
                    DateTime begun = DateTime.UtcNow;
                    Wait(() => (DateTime.UtcNow - begun).TotalMilliseconds > 500);
                    Check("окно: скан виден до окончания", picture.Source is WriteableBitmap && list.Items.Count == 0);
                    Shot(m.Window, Path.Combine(dir, "window-live.png"));
                    Wait(() => text.Text.StartsWith("Готово") || text.Text.StartsWith("Не "));
                    Check("окно: сканирование трёх страниц (" + text.Text + ")", list.Items.Count == 3);
                }
                Shot(m.Window, Path.Combine(dir, demo ? "window-pages.png" : "window-empty.png"));
                if (demo)
                {
                    foreach (ScanPage p in list.Items) p.Saved = true;
                    m.StartScan(false, true);
                    Wait(() => list.Items.Count == 6 && text.Text.StartsWith("Готово"));
                    Check("окно: «Сканировать +» добавляет", list.Items.Count == 6);
                    ((System.Windows.Controls.ComboBox)m.Window.FindName("SourceBox")).SelectedIndex = 0;
                    m.StartScan(false, false);
                    Wait(() => list.Items.Count == 1 && text.Text.StartsWith("Готово"));
                    Check("окно: «Сканировать» начинает заново", list.Items.Count == 1);
                    m.StartScan(true, false);
                    Wait(() => text.Text.StartsWith("Предпросмотр готов"));
                    Check("окно: предпросмотр не трогает страницы", list.Items.Count == 1 && text.Text == "Предпросмотр готов");
                    var profile = (System.Windows.Controls.ComboBox)m.Window.FindName("ProfileBox");
                    var dpi = (System.Windows.Controls.ComboBox)m.Window.FindName("DpiBox");
                    profile.SelectedIndex = 4;
                    Check("окно: профиль «Фото» применён", dpi.SelectedIndex == 6 && ((System.Windows.Controls.ComboBox)m.Window.FindName("FormatBox")).SelectedIndex == 1
                        && ((System.Windows.Controls.CheckBox)m.Window.FindName("CropBox")).IsChecked == true);
                    var lang = (System.Windows.Controls.Button)m.Window.FindName("LangButton");
                    var scan = (System.Windows.Controls.Button)m.Window.FindName("ScanButton");
                    lang.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    Check("окно: казахский язык включается", (string)scan.Content == "Сканерлеу" && text.Text == "Интерфейс тілі: қазақша"
                        && (string)((System.Windows.Controls.ComboBox)m.Window.FindName("ModeBox")).SelectedItem != "Цветной"
                        && profile.SelectedIndex == 4 && dpi.SelectedIndex == 6 && (string)dpi.Items[0] == "75 dpi");
                    Shot(m.Window, Path.Combine(dir, "window-kk.png"));
                    lang.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    Check("окно: русский язык возвращается", (string)scan.Content == "Сканировать" && L.Code == "ru");
                    dpi.SelectedIndex = 2;
                    Check("окно: ручная правка снимает профиль", profile.SelectedIndex == 0);
                    profile.SelectedIndex = 1;
                    ((System.Windows.Controls.Expander)m.Window.FindName("AutoSection")).IsExpanded = true;
                    Shot(m.Window, Path.Combine(dir, "window-preview.png"));
                }
                else
                {
                    Check("окно: версия в меню", ((System.Windows.Controls.TextBlock)m.Window.FindName("VersionText")).Text == "v" + Program.Version);
                    m.ShowUpdate(new UpdateInfo { Version = new Version(9, 9, 9) });
                    Shot(m.Window, Path.Combine(dir, "window-update.png"));
                }
                foreach (ScanPage p in list.Items) p.Saved = true;
                m.Window.Close();
            }
        }
    }
}
