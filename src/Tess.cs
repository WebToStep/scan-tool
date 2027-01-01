using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ScanTool
{
    /// <summary>
    /// Распознавание текста движком Tesseract 5: казахский, русский и английский сразу.
    /// Библиотеки и языковые данные не входят в программу: они скачиваются один раз и проверяются по SHA-256.
    /// </summary>
    public static class Tess
    {
        class Part
        {
            public string Name, Url, Sha;
            public long Size;
            public string[] Unpack; // файлы внутри архива; null — файл нужен сам
        }

        const string Data = "https://github.com/tesseract-ocr/tessdata_fast/raw/main/";
        static readonly Part[] Parts =
        {
            new Part { Name = "tesseract.5.2.0.nupkg", Url = "https://api.nuget.org/v3-flatcontainer/tesseract/5.2.0/tesseract.5.2.0.nupkg", Size = 5697774,
                Sha = "202d82fc7c7d8384df7da57206d5e1f456ccdabd648c46e67cdfaa3a911d4795", Unpack = new[] { "leptonica-1.82.0.dll", "tesseract50.dll" } },
            // Казахский — из точного набора: с быстрым набором казахские буквы часто читаются как русские.
            new Part { Name = "kaz.traineddata", Url = "https://github.com/tesseract-ocr/tessdata_best/raw/main/kaz.traineddata", Size = 7528853, Sha = "34cbd9204b1ff3cc813d50b29e3c0ae3752bcc201f261a4a393ceca3895aea9d" },
            new Part { Name = "rus.traineddata", Url = Data + "rus.traineddata", Size = 3861738, Sha = "e16e5e036cce1d9ec2b00063cf8b54472625b9e14d893a169e2b0dedeb4df225" },
            new Part { Name = "eng.traineddata", Url = Data + "eng.traineddata", Size = 4113088, Sha = "7d4322bd2a7749724879683fc3912cb542f19906c83bcc1a52132556427170b2" },
        };

        public static string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ScanTool", "tesseract");

        static bool Ready(Part p)
        {
            foreach (string f in p.Unpack ?? new[] { p.Name })
                if (!File.Exists(Path.Combine(Folder, f))) return false;
            return true;
        }

        public static bool Installed
        {
            get { foreach (Part p in Parts) if (!Ready(p)) return false; return true; }
        }

        /// <summary>Скачивает недостающее. percent получает 0..100 по общему объёму.</summary>
        public static void Install(Action<int> percent)
        {
            Directory.CreateDirectory(Folder);
            long all = 0, done = 0;
            foreach (Part p in Parts) if (!Ready(p)) all += p.Size;
            foreach (Part p in Parts)
            {
                if (Ready(p)) continue;
                string part = Path.Combine(Folder, p.Name + ".part");
                try
                {
                    Download(p, part, delegate(long n) { if (percent != null) percent((int)((done + n) * 100 / all)); });
                    if (p.Unpack == null) Replace(part, Path.Combine(Folder, p.Name));
                    else
                        using (var zip = new ZipArchive(File.OpenRead(part), ZipArchiveMode.Read))
                            foreach (string name in p.Unpack)
                            {
                                ZipArchiveEntry e = zip.GetEntry("x86/" + name);
                                if (e == null) throw new IOException(L.T("Скачанный файл не прошёл проверку и был удалён."));
                                string tmp = Path.Combine(Folder, name + ".tmp");
                                using (Stream from = e.Open())
                                using (FileStream to = File.Create(tmp)) from.CopyTo(to);
                                Replace(tmp, Path.Combine(Folder, name));
                            }
                }
                finally { try { File.Delete(part); } catch (IOException) { } }
                done += p.Size;
            }
        }

        static void Replace(string from, string to)
        {
            if (File.Exists(to)) File.Delete(to);
            File.Move(from, to);
        }

        static void Download(Part p, string path, Action<long> progress)
        {
            string hash;
            long total = 0;
            using (WebResponse resp = Updater.Request(p.Url).GetResponse())
            using (Stream net = resp.GetResponseStream())
            using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            using (SHA256 sha = SHA256.Create())
            {
                var buf = new byte[65536];
                int n;
                while ((n = net.Read(buf, 0, buf.Length)) > 0)
                {
                    total += n;
                    if (total > p.Size) break;
                    sha.TransformBlock(buf, 0, n, null, 0);
                    fs.Write(buf, 0, n);
                    progress(total);
                }
                sha.TransformFinalBlock(buf, 0, 0);
                hash = BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
            }
            if (total != p.Size || hash != p.Sha)
            {
                File.Delete(path);
                throw new IOException(L.T("Скачанный файл не прошёл проверку и был удалён."));
            }
        }

        // ---------- вызовы библиотеки ----------

        const string Dll = "tesseract50.dll";
        const CallingConvention C = CallingConvention.Cdecl;
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibraryW(string path);
        [DllImport(Dll, CallingConvention = C)] static extern IntPtr TessBaseAPICreate();
        [DllImport(Dll, CallingConvention = C)] static extern void TessBaseAPIDelete(IntPtr api);
        [DllImport(Dll, CallingConvention = C)] static extern int TessBaseAPIInit3(IntPtr api, byte[] dataPath, byte[] language);
        [DllImport(Dll, CallingConvention = C)] static extern void TessBaseAPISetPageSegMode(IntPtr api, int mode);
        [DllImport(Dll, CallingConvention = C)] static extern void TessBaseAPISetImage(IntPtr api, byte[] data, int width, int height, int bytesPerPixel, int bytesPerLine);
        [DllImport(Dll, CallingConvention = C)] static extern void TessBaseAPISetSourceResolution(IntPtr api, int ppi);
        [DllImport(Dll, CallingConvention = C)] static extern int TessBaseAPIRecognize(IntPtr api, IntPtr monitor);
        [DllImport(Dll, CallingConvention = C)] static extern IntPtr TessBaseAPIGetIterator(IntPtr api);
        [DllImport(Dll, CallingConvention = C)] static extern void TessBaseAPIClear(IntPtr api);
        [DllImport(Dll, CallingConvention = C)] static extern void TessResultIteratorDelete(IntPtr it);
        [DllImport(Dll, CallingConvention = C)] static extern IntPtr TessResultIteratorGetPageIterator(IntPtr it);
        [DllImport(Dll, CallingConvention = C)] static extern IntPtr TessResultIteratorGetUTF8Text(IntPtr it, int level);
        [DllImport(Dll, CallingConvention = C)] static extern void TessDeleteText(IntPtr text);
        [DllImport(Dll, CallingConvention = C)] static extern int TessPageIteratorNext(IntPtr it, int level);
        [DllImport(Dll, CallingConvention = C)] static extern int TessPageIteratorIsAtBeginningOf(IntPtr it, int level);
        [DllImport(Dll, CallingConvention = C)] static extern int TessPageIteratorBoundingBox(IntPtr it, int level, out int left, out int top, out int right, out int bottom);

        const int Line = 2, Word = 3;
        /// <summary>Порядок важен: первый язык главный.</summary>
        public static string Languages = "kaz+rus+eng";
        public static void Reset() { lock (gate) { if (api != IntPtr.Zero) TessBaseAPIDelete(api); api = IntPtr.Zero; } }
        static readonly object gate = new object();
        static IntPtr api;
        static bool loaded;

        static byte[] Z(string s) { return Encoding.ASCII.GetBytes(s + "\0"); }

        static void Start()
        {
            if (!Installed) throw new ScanException(L.T("Tesseract не установлен. Выберите его заново в разделе «Файл и папка»."));
            if (!loaded)
            {
                // Полные пути: библиотеки лежат не рядом с программой. Первая нужна второй.
                if (LoadLibraryW(Path.Combine(Folder, "leptonica-1.82.0.dll")) == IntPtr.Zero || LoadLibraryW(Path.Combine(Folder, Dll)) == IntPtr.Zero)
                    throw new ScanException(L.T("Tesseract не запустился. Установите Microsoft Visual C++ Redistributable 2015–2022 (x86) и повторите."));
                loaded = true;
            }
            if (api != IntPtr.Zero) return;
            IntPtr a = TessBaseAPICreate();
            // Tesseract открывает файлы по пути в кодировке системы; относительный путь не зависит от букв в имени папки.
            string was = Environment.CurrentDirectory;
            int code;
            try
            {
                Environment.CurrentDirectory = Folder;
                code = TessBaseAPIInit3(a, Z("."), Z(Languages));
            }
            finally { Environment.CurrentDirectory = was; }
            if (code != 0)
            {
                TessBaseAPIDelete(a);
                throw new ScanException(L.T("Tesseract не смог открыть языковые данные."));
            }
            TessBaseAPISetPageSegMode(a, 3); // сам находит колонки и блоки
            api = a;
        }

        /// <summary>Строки текста на изображении. Работает дольше встроенного распознавания Windows.</summary>
        public static List<OcrLine> Read(BitmapSource image)
        {
            if (image.Format != PixelFormats.Gray8) image = new FormatConvertedBitmap(image, PixelFormats.Gray8, null, 0);
            int w = image.PixelWidth, h = image.PixelHeight;
            var gray = new byte[w * h];
            image.CopyPixels(gray, w, 0);
            var lines = new List<OcrLine>();
            lock (gate)
            {
                Start();
                TessBaseAPISetImage(api, gray, w, h, 1, w);
                TessBaseAPISetSourceResolution(api, image.DpiX > 30 ? (int)image.DpiX : 300);
                try
                {
                    if (TessBaseAPIRecognize(api, IntPtr.Zero) != 0) throw new ScanException(L.T("Tesseract не смог распознать страницу."));
                    IntPtr it = TessBaseAPIGetIterator(api);
                    if (it == IntPtr.Zero) return lines;
                    try
                    {
                        IntPtr page = TessResultIteratorGetPageIterator(it);
                        OcrLine line = null;
                        do
                        {
                            if (line == null || TessPageIteratorIsAtBeginningOf(page, Line) != 0) lines.Add(line = new OcrLine());
                            IntPtr text = TessResultIteratorGetUTF8Text(it, Word);
                            if (text == IntPtr.Zero) continue;
                            int n = 0, l, t, r, b;
                            while (Marshal.ReadByte(text, n) != 0) n++;
                            var bytes = new byte[n];
                            Marshal.Copy(text, bytes, 0, n);
                            TessDeleteText(text);
                            string word = Encoding.UTF8.GetString(bytes).Trim();
                            if (word.Length > 0 && TessPageIteratorBoundingBox(page, Word, out l, out t, out r, out b) != 0)
                                line.Words.Add(new OcrWord { Text = word, X = l, Y = t, W = r - l, H = b - t });
                        }
                        while (TessPageIteratorNext(page, Word) != 0);
                    }
                    finally { TessResultIteratorDelete(it); }
                }
                finally { TessBaseAPIClear(api); }
            }
            lines.RemoveAll(x => x.Words.Count == 0);
            return lines;
        }
    }
}
