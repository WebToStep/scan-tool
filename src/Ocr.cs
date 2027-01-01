using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Media.Imaging;

namespace ScanTool
{
    public class OcrWord { public string Text; public double X, Y, W, H; } // в пикселях изображения

    public class OcrLine
    {
        public readonly List<OcrWord> Words = new List<OcrWord>();
        public string Text
        {
            get
            {
                var b = new StringBuilder();
                foreach (OcrWord w in Words) b.Append(b.Length > 0 ? " " : "").Append(w.Text);
                return b.ToString();
            }
        }
    }

    /// <summary>
    /// Распознавание текста встроенным OCR Windows 10 и 11; языки — те, что установлены в системе.
    /// В Windows 7 его нет: типы WinRT загружаются только внутри методов, которые там не вызываются.
    /// </summary>
    public static class Ocr
    {
        static int state; // 0 — не проверяли, 1 — есть, 2 — нет
        public static string Language = "";

        /// <summary>"windows" — встроенное распознавание, "tesseract" — скачиваемый движок с казахским языком.</summary>
        public static string Kind = "windows";

        public static bool Available { get { return Kind == "tesseract" ? Tess.Installed : WindowsAvailable; } }

        public static bool WindowsAvailable
        {
            get
            {
                if (state == 0)
                    try { state = Environment.OSVersion.Version.Major >= 10 && Probe() ? 1 : 2; }
                    catch (Exception) { state = 2; }
                return state == 1;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static bool Probe()
        {
            var e = Engine();
            if (e == null) return false;
            Language = e.RecognizerLanguage.DisplayName;
            return true;
        }

        static Windows.Media.Ocr.OcrEngine Engine()
        {
            var e = Windows.Media.Ocr.OcrEngine.TryCreateFromUserProfileLanguages();
            if (e != null) return e;
            foreach (var l in Windows.Media.Ocr.OcrEngine.AvailableRecognizerLanguages)
                return Windows.Media.Ocr.OcrEngine.TryCreateFromLanguage(l);
            return null;
        }

        static T Get<T>(Windows.Foundation.IAsyncOperation<T> op)
        {
            while (op.Status == Windows.Foundation.AsyncStatus.Started) Thread.Sleep(5);
            if (op.Status == Windows.Foundation.AsyncStatus.Error) throw op.ErrorCode;
            return op.GetResults();
        }

        /// <summary>Строки текста на изображении. Вызывать не из потока окна: работа занимает секунды.</summary>
        public static List<OcrLine> Read(BitmapSource image)
        {
            if (Kind == "tesseract") return Tess.Read(image);
            if (!WindowsAvailable) throw new ScanException(L.T("Распознавание текста доступно в Windows 10 и 11 с установленным языком распознавания."));
            try { return ReadCore(image); }
            catch (COMException e) { throw new ScanException(L.T("Не удалось распознать текст: ") + e.Message, e); }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static List<OcrLine> ReadCore(BitmapSource image)
        {
            int max = (int)Windows.Media.Ocr.OcrEngine.MaxImageDimension, side = Math.Max(image.PixelWidth, image.PixelHeight);
            double k = side > max ? (double)max / side : 1;
            if (k < 1) image = Files.Scale(image, max);
            byte[] bytes;
            using (var m = new MemoryStream())
            {
                Files.Encode(new BmpBitmapEncoder(), image, m);
                bytes = m.ToArray();
            }
            var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            var writer = new Windows.Storage.Streams.DataWriter(stream);
            writer.WriteBytes(bytes);
            Get(writer.StoreAsync());
            stream.Seek(0);
            var decoder = Get(Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream));
            var bitmap = Get(decoder.GetSoftwareBitmapAsync());
            var result = Get(Engine().RecognizeAsync(bitmap));
            var lines = new List<OcrLine>();
            foreach (var l in result.Lines)
            {
                var line = new OcrLine();
                foreach (var w in l.Words)
                {
                    var r = w.BoundingRect;
                    line.Words.Add(new OcrWord { Text = w.Text, X = r.X / k, Y = r.Y / k, W = r.Width / k, H = r.Height / k });
                }
                if (line.Words.Count > 0) lines.Add(line);
            }
            return lines;
        }
    }

    /// <summary>Открывает письмо с вложениями в почтовой программе пользователя (Simple MAPI). Отправляет его сам человек.</summary>
    static class Mail
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        class MessageW
        {
            public int Reserved; public string Subject, Text, Type, Date, Conversation; public int Flags;
            public IntPtr Originator; public int RecipCount; public IntPtr Recips; public int FileCount; public IntPtr Files;
        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct FileW { public int Reserved, Flags, Position; public string Path, Name; public IntPtr Type; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
        class MessageA
        {
            public int Reserved; public string Subject, Text, Type, Date, Conversation; public int Flags;
            public IntPtr Originator; public int RecipCount; public IntPtr Recips; public int FileCount; public IntPtr Files;
        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
        struct FileA { public int Reserved, Flags, Position; public string Path, Name; public IntPtr Type; }

        [DllImport("mapi32.dll", CharSet = CharSet.Unicode)] static extern int MAPISendMailW(IntPtr session, IntPtr hwnd, [In] MessageW m, int flags, int reserved);
        [DllImport("mapi32.dll", CharSet = CharSet.Ansi)] static extern int MAPISendMail(IntPtr session, IntPtr hwnd, [In] MessageA m, int flags, int reserved);

        const int Dialog = 8, LogonUi = 1;

        static int With<T>(T[] items, Func<IntPtr, int> call) where T : struct
        {
            int size = Marshal.SizeOf(typeof(T));
            IntPtr memory = Marshal.AllocHGlobal(size * items.Length);
            try
            {
                for (int i = 0; i < items.Length; i++) Marshal.StructureToPtr(items[i], memory + i * size, false);
                return call(memory);
            }
            finally
            {
                for (int i = 0; i < items.Length; i++) Marshal.DestroyStructure(memory + i * size, typeof(T));
                Marshal.FreeHGlobal(memory);
            }
        }

        /// <summary>true — окно письма открыто (или человек сам его закрыл).</summary>
        public static bool Compose(List<string> files)
        {
            string subject = Path.GetFileNameWithoutExtension(files[0]);
            int code;
            try
            {
                var list = files.ConvertAll(f => new FileW { Position = -1, Path = f, Name = Path.GetFileName(f) }).ToArray();
                code = With(list, p => MAPISendMailW(IntPtr.Zero, IntPtr.Zero, new MessageW { Subject = subject, Text = "", FileCount = list.Length, Files = p }, Dialog | LogonUi, 0));
            }
            catch (EntryPointNotFoundException) // Windows 7
            {
                try
                {
                    var list = files.ConvertAll(f => new FileA { Position = -1, Path = f, Name = Path.GetFileName(f) }).ToArray();
                    code = With(list, p => MAPISendMail(IntPtr.Zero, IntPtr.Zero, new MessageA { Subject = subject, Text = "", FileCount = list.Length, Files = p }, Dialog | LogonUi, 0));
                }
                catch (DllNotFoundException) { return false; }
            }
            catch (DllNotFoundException) { return false; }
            return code == 0 || code == 1;
        }
    }
}
