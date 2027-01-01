using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;

namespace ScanTool
{
    /// <summary>Свойства WIA-сканера независимо от версии интерфейса.</summary>
    interface IWiaProps
    {
        int Get(int id, int fallback);
        bool Set(int id, int value);
        /// <summary>Верхняя граница диапазона или 0.</summary>
        int Max(int id);
    }

    /// <summary>Сканеры с WIA-драйвером (USB и сетевые WSD), Windows 7 и новее.</summary>
    public class WiaBackend : IScanBackend
    {
        const string Bmp = "{B96B3CAB-0728-11D3-9D7B-0000F81EF32E}";
        const int PaperEmpty = unchecked((int)0x80210003);

        static object Manager()
        {
            Type t = Type.GetTypeFromProgID("WIA.DeviceManager");
            if (t == null) throw new ScanException(L.T("В Windows отсутствует компонент WIA."));
            return Activator.CreateInstance(t);
        }

        public static object FindProperty(object owner, object key)
        {
            foreach (dynamic p in ((dynamic)owner).Properties)
                if (key is int ? (int)p.PropertyID == (int)key : (string)p.Name == (string)key) return p;
            return null;
        }

        public static object GetValue(object owner, object key)
        {
            dynamic p = FindProperty(owner, key);
            return p == null ? null : p.Value;
        }

        public static bool SetValue(object owner, object key, object value)
        {
            object p = FindProperty(owner, key);
            if (p == null) return false;
            try
            {
                p.GetType().InvokeMember("Value", BindingFlags.SetProperty, null, p, new object[] { value });
                return true;
            }
            catch (TargetInvocationException) { return false; } // значение не поддерживается драйвером
            catch (COMException) { return false; }
        }

        public List<ScannerInfo> List()
        {
            var list = new List<ScannerInfo>();
            dynamic manager = Manager();
            foreach (dynamic info in manager.DeviceInfos)
            {
                if ((int)info.Type != 1) continue; // 1 = сканер
                string id = info.DeviceID;
                string name = Convert.ToString(GetValue((object)info, "Name"));
                int sources = 0;
                try
                {
                    int caps = Number(GetValue((object)info.Connect(), 3086), 0);
                    sources = ((caps & 2) != 0 ? 1 : 0) | ((caps & 1) != 0 ? 2 : 0) | ((caps & 5) == 5 ? 4 : 0);
                }
                catch (COMException) { } // выключен или занят
                list.Add(new ScannerInfo { Id = id, Name = name.Length > 0 ? name : id, Kind = "WIA", Backend = this, Sources = sources });
            }
            return list;
        }

        class Automation : IWiaProps
        {
            readonly object item;
            public Automation(object item) { this.item = item; }
            public int Get(int id, int fallback) { return Number(GetValue(item, id), fallback); }
            public bool Set(int id, int value) { return SetValue(item, id, value); }
            public int Max(int id)
            {
                dynamic p = FindProperty(item, id);
                if (p == null) return 0;
                try { return (int)p.SubTypeMax; } // подтип «диапазон»
                catch (COMException) { return 0; }
            }
        }

        static object First(object collection)
        {
            foreach (object o in (dynamic)collection) return o;
            throw new ScanException(L.T("Сканер не сообщил ни об одном источнике изображения."));
        }

        public void Scan(ScannerInfo scanner, ScanSettings s, Action<BitmapSource> onPage)
        {
            try
            {
                // По частям умеет только WIA 2.0; для автоподатчика оставлен проверенный способ.
                if (s.Source == PaperSource.Flatbed && Wia2.Scan(scanner.Id, s, onPage)) return;
                ScanCore(scanner, s, onPage);
            }
            catch (COMException e) { uint code = unchecked((uint)e.ErrorCode); throw new ScanException(Explain(e.ErrorCode), e) { Final = code >= 0x80210002 && code <= 0x80210004 || code == 0x8021000D || code == 0x80210016 }; }
        }

        static void ScanCore(ScannerInfo scanner, ScanSettings s, Action<BitmapSource> onPage)
        {
            dynamic device = null;
            foreach (dynamic info in ((dynamic)Manager()).DeviceInfos)
                if ((string)info.DeviceID == scanner.Id) { device = info.Connect(); break; }
            if (device == null) throw new ScanException(L.T("Сканер отключён. Проверьте кабель и питание, затем обновите список."));

            bool feeder = s.Source != PaperSource.Flatbed;
            bool selected = SetValue((object)device, 3088, s.Source == PaperSource.FeederDuplex ? 5 : feeder ? 1 : 2);
            if (feeder && !selected)
                throw new ScanException(s.Source == PaperSource.FeederDuplex
                    ? L.T("Этот сканер не поддерживает двустороннюю подачу.")
                    : L.T("У этого сканера нет автоподатчика. Выберите «Стекло»."));
            if (feeder) SetValue((object)device, 3096, 1);

            object item = First((object)device.Items);
            int dx = Setup(new Automation(item), s);

            int pages = 0;
            while (!s.Cancelled)
            {
                object image;
                try { image = ((dynamic)item).Transfer(Bmp); }
                catch (COMException e)
                {
                    if (feeder && pages > 0 && e.ErrorCode == PaperEmpty) return;
                    throw;
                }
                byte[] data = (byte[])((dynamic)image).FileData.BinaryData;
                Marshal.ReleaseComObject(image);
                using (var m = new MemoryStream(data))
                    onPage(WithDpi(Files.Load(m), dx));
                pages++;
                if (!feeder) return;
            }
        }

        static int Number(object v, int fallback) { return v == null ? fallback : Convert.ToInt32(v); }

        /// <summary>Цвет, разрешение и область. Возвращает принятое разрешение.</summary>
        internal static int Setup(IWiaProps p, ScanSettings s)
        {
            p.Set(6146, s.Mode == ColorMode.Color ? 1 : 2);
            p.Set(6147, s.Dpi);
            p.Set(6148, s.Dpi);
            int dx = p.Get(6147, s.Dpi), dy = p.Get(6148, s.Dpi);
            SetArea(p, 6149, 6151, s.X, s.Width, dx);
            SetArea(p, 6150, 6152, s.Y, s.Height, dy);
            return dx;
        }

        static void SetArea(IWiaProps p, int posId, int extentId, double start, double size, int dpi)
        {
            p.Set(posId, 0);
            int max = p.Max(extentId), want = size > 0 ? (int)(size * dpi) : max;
            if (max > 0) want = Math.Min(want, Math.Max(1, max - (int)(start * dpi)));
            if (want > 0) p.Set(extentId, want);
            if (start > 0)
            {
                p.Set(posId, (int)(start * dpi));
                // Драйвер Canon MF3010 сам уменьшает размер при сдвиге начала, поэтому задаём его ещё раз.
                if (want > 0) p.Set(extentId, want);
            }
        }
        /// <summary>Некоторые драйверы не пишут DPI в файл; без него PDF получил бы неверный размер листа.</summary>
        public static BitmapSource WithDpi(BitmapSource b, double dpi)
        {
            if (Math.Abs(b.DpiX - dpi) < 1 && Math.Abs(b.DpiY - dpi) < 1) return b;
            int stride = (b.PixelWidth * b.Format.BitsPerPixel + 7) / 8;
            var d = new byte[stride * b.PixelHeight];
            b.CopyPixels(d, stride, 0);
            var r = BitmapSource.Create(b.PixelWidth, b.PixelHeight, dpi, dpi, b.Format, b.Palette, d, stride);
            r.Freeze();
            return r;
        }

        static string Explain(int code)
        {
            switch (unchecked((uint)code))
            {
                case 0x80210002: return L.T("Замятие бумаги. Извлеките лист и повторите.");
                case 0x80210003: return L.T("В автоподатчике нет бумаги.");
                case 0x80210004: return L.T("Проблема с подачей бумаги. Поправьте листы и повторите.");
                case 0x80210005: return L.T("Сканер не в сети. Проверьте питание и кабель.");
                case 0x80210006: return L.T("Сканер занят другой программой или печатью. Подождите и повторите.");
                case 0x80210007: return L.T("Сканер прогревается. Повторите через минуту.");
                case 0x80210008: return L.T("Сканер требует внимания. Проверьте его панель.");
                case 0x8021000A: return L.T("Потеряна связь со сканером. Переподключите кабель.");
                case 0x8021000D: return L.T("Сканер заблокирован. Снимите транспортный фиксатор.");
                case 0x80210015: return L.T("Сканер не найден. Проверьте подключение и драйвер.");
                case 0x80210016: return L.T("Открыта крышка сканера.");
                case 0x80210064: return L.T("Сканирование отменено.");
                default: return L.T("Драйвер сканера вернул ошибку 0x") + code.ToString("X8") + ".";
            }
        }
    }
}
