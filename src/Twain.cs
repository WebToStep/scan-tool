using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;

namespace ScanTool
{
    /// <summary>Сканеры с TWAIN-драйвером. Почти все такие драйверы 32-битные, поэтому и программа x86.</summary>
    public class TwainBackend : IScanBackend
    {
        const int Control = 1, ImageGroup = 2;
        const ushort Success = 0, CheckStatus = 2, CancelRc = 3, DsEvent = 4, XferDone = 6;
        const ushort CapabilityDat = 1, EventDat = 2, IdentityDat = 3, ParentDat = 4, PendingDat = 5,
                     StatusDat = 8, UiDat = 9, LayoutDat = 0x102, NativeDat = 0x104;
        const ushort Get = 1, GetFirst = 4, GetNext = 5, Set = 6, Reset = 7;

        [StructLayout(LayoutKind.Sequential, Pack = 2, CharSet = CharSet.Ansi)]
        class Identity
        {
            public uint Id;
            public ushort Major, Minor, Language, Country;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 34)] public string Info = "";
            public ushort ProtocolMajor, ProtocolMinor;
            public uint Groups;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 34)] public string Manufacturer = "";
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 34)] public string Family = "";
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 34)] public string Product = "";
        }
        [StructLayout(LayoutKind.Sequential, Pack = 2)] struct UserInterface { public ushort Show, Modal; public IntPtr Parent; }
        [StructLayout(LayoutKind.Sequential, Pack = 2)] struct Event { public IntPtr Msg; public ushort Message; }
        [StructLayout(LayoutKind.Sequential, Pack = 2)] struct Pending { public ushort Count; public uint Eoj; }
        [StructLayout(LayoutKind.Sequential, Pack = 2)] struct Capability { public ushort Cap, Type; public IntPtr Handle; }
        [StructLayout(LayoutKind.Sequential, Pack = 2)] struct Status { public ushort Code, Data; }
        [StructLayout(LayoutKind.Sequential, Pack = 2)] struct Layout { public int L, T, R, B; public uint Doc, Page, Frame; }
        [StructLayout(LayoutKind.Sequential)] struct Msg { public IntPtr Hwnd; public uint Message; public IntPtr W, L; public uint Time; public int X, Y; }

        const string Dll = "twain_32.dll";
        [DllImport(Dll, EntryPoint = "#1")] static extern ushort Dsm([In, Out] Identity app, IntPtr src, uint dg, ushort dat, ushort msg, ref IntPtr hwnd);
        [DllImport(Dll, EntryPoint = "#1")] static extern ushort Dsm([In, Out] Identity app, IntPtr src, uint dg, ushort dat, ushort msg, [In, Out] Identity data);
        [DllImport(Dll, EntryPoint = "#1")] static extern ushort Dsm([In, Out] Identity app, [In, Out] Identity src, uint dg, ushort dat, ushort msg, ref UserInterface ui);
        [DllImport(Dll, EntryPoint = "#1")] static extern ushort Dsm([In, Out] Identity app, [In, Out] Identity src, uint dg, ushort dat, ushort msg, ref Event ev);
        [DllImport(Dll, EntryPoint = "#1")] static extern ushort Dsm([In, Out] Identity app, [In, Out] Identity src, uint dg, ushort dat, ushort msg, ref Pending p);
        [DllImport(Dll, EntryPoint = "#1")] static extern ushort Dsm([In, Out] Identity app, [In, Out] Identity src, uint dg, ushort dat, ushort msg, ref Capability c);
        [DllImport(Dll, EntryPoint = "#1")] static extern ushort Dsm([In, Out] Identity app, [In, Out] Identity src, uint dg, ushort dat, ushort msg, ref Status s);
        [DllImport(Dll, EntryPoint = "#1")] static extern ushort Dsm([In, Out] Identity app, [In, Out] Identity src, uint dg, ushort dat, ushort msg, ref Layout l);
        [DllImport(Dll, EntryPoint = "#1")] static extern ushort Dsm([In, Out] Identity app, [In, Out] Identity src, uint dg, ushort dat, ushort msg, ref IntPtr dib);

        [DllImport("kernel32")] static extern IntPtr GlobalAlloc(uint flags, UIntPtr size);
        [DllImport("kernel32")] static extern IntPtr GlobalLock(IntPtr h);
        [DllImport("kernel32")] static extern bool GlobalUnlock(IntPtr h);
        [DllImport("kernel32")] static extern IntPtr GlobalFree(IntPtr h);
        [DllImport("user32")] static extern bool PeekMessage(out Msg m, IntPtr hwnd, uint min, uint max, uint remove);
        [DllImport("user32")] static extern bool TranslateMessage(ref Msg m);
        [DllImport("user32")] static extern IntPtr DispatchMessage(ref Msg m);
        [DllImport("user32")] static extern uint MsgWaitForMultipleObjects(uint n, IntPtr handles, bool all, uint ms, uint mask);

        static Identity App()
        {
            return new Identity
            {
                Major = 1, Language = 25, Country = 7, Info = "1.0", ProtocolMajor = 1, ProtocolMinor = 9, Groups = 3,
                Manufacturer = "ScanTool", Family = "ScanTool", Product = "ScanTool"
            };
        }

        /// <summary>Открывает диспетчер TWAIN с собственным скрытым окном.</summary>
        static void WithDsm(Action<Identity, IntPtr> work)
        {
            var window = new System.Windows.Forms.NativeWindow();
            window.CreateHandle(new System.Windows.Forms.CreateParams { Caption = "ScanTool TWAIN" });
            try
            {
                var app = App();
                IntPtr hwnd = window.Handle;
                if (Dsm(app, IntPtr.Zero, Control, ParentDat, 0x301, ref hwnd) != Success)
                    throw new ScanException("Не удалось запустить диспетчер TWAIN.");
                try { work(app, hwnd); }
                finally { Dsm(app, IntPtr.Zero, Control, ParentDat, 0x302, ref hwnd); }
            }
            catch (DllNotFoundException e) { throw new ScanException("В Windows нет диспетчера TWAIN (twain_32.dll).", e); }
            finally { window.DestroyHandle(); }
        }

        public List<ScannerInfo> List()
        {
            var list = new List<ScannerInfo>();
            WithDsm(delegate(Identity app, IntPtr hwnd)
            {
                var src = new Identity();
                ushort msg = GetFirst;
                while (Dsm(app, IntPtr.Zero, Control, IdentityDat, msg, src) == Success)
                {
                    // «WIA-…» — обёртка Windows над WIA; такие устройства уже есть в списке WIA.
                    if (!src.Product.StartsWith("WIA-", StringComparison.OrdinalIgnoreCase))
                        list.Add(new ScannerInfo { Id = src.Product, Name = src.Product, Kind = "TWAIN", Backend = this });
                    msg = GetNext;
                    src = new Identity();
                }
            });
            return list;
        }

        public void Scan(ScannerInfo scanner, ScanSettings s, Action<BitmapSource> onPage)
        {
            WithDsm(delegate(Identity app, IntPtr hwnd)
            {
                Identity src = null, next = new Identity();
                ushort msg = GetFirst;
                while (src == null && Dsm(app, IntPtr.Zero, Control, IdentityDat, msg, next) == Success)
                {
                    if (next.Product == scanner.Id) src = next;
                    next = new Identity();
                    msg = GetNext;
                }
                if (src == null) throw new ScanException("TWAIN-драйвер не найден. Обновите список сканеров.");
                if (Dsm(app, IntPtr.Zero, Control, IdentityDat, 0x401, src) != Success)
                    throw new ScanException("Драйвер не смог открыть сканер. Проверьте питание, кабель и не занят ли он другой программой.");
                try { Acquire(app, src, hwnd, s, onPage); }
                finally { Dsm(app, IntPtr.Zero, Control, IdentityDat, 0x402, src); }
            });
        }

        static void Acquire(Identity app, Identity src, IntPtr hwnd, ScanSettings s, Action<BitmapSource> onPage)
        {
            bool feeder = s.Source != PaperSource.Flatbed;
            SetCap(app, src, 0x0001, 1, feeder || s.ShowDriverUi ? 0xFFFFu : 1u); // число страниц; -1 = все
            if (!s.ShowDriverUi)
            {
                bool feederSet = SetCap(app, src, 0x1002, 6, feeder ? 1u : 0u);
                if (feeder && !feederSet) throw new ScanException("У этого сканера нет автоподатчика. Выберите «Стекло».");
                if (feeder) SetCap(app, src, 0x1007, 6, 1);
                bool duplex = s.Source == PaperSource.FeederDuplex;
                if (!SetCap(app, src, 0x1013, 6, duplex ? 1u : 0u) && duplex)
                    throw new ScanException("Этот сканер не поддерживает двустороннюю подачу.");
                SetCap(app, src, 0x0102, 4, 0); // дюймы
                SetCap(app, src, 0x0101, 4, s.Mode == ColorMode.Color ? 2u : 1u);
                SetCap(app, src, 0x1118, 7, (uint)s.Dpi);
                SetCap(app, src, 0x1119, 7, (uint)s.Dpi);
                // Сканируем лист целиком, область вырезаем сами: драйвер Canon MF3010 сдвигает её к центру стекла.
                var l = new Layout();
                Dsm(app, src, ImageGroup, LayoutDat, Reset, ref l);
            }
            var ui = new UserInterface { Show = (ushort)(s.ShowDriverUi ? 1 : 0), Parent = s.ShowDriverUi && s.Owner != IntPtr.Zero ? s.Owner : hwnd };
            ushort rc = Dsm(app, src, Control, UiDat, 0x502, ref ui);
            if (rc == CancelRc) return;
            if (rc != Success && rc != CheckStatus) throw Failure(app, src);
            IntPtr buffer = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(Msg)));
            try { Pump(app, src, buffer, s, onPage); }
            finally
            {
                Marshal.FreeHGlobal(buffer);
                Dsm(app, src, Control, UiDat, 0x501, ref ui);
            }
        }

        static void Pump(Identity app, Identity src, IntPtr buffer, ScanSettings s, Action<BitmapSource> onPage)
        {
            while (!s.Cancelled)
            {
                Msg m;
                if (!PeekMessage(out m, IntPtr.Zero, 0, 0, 1))
                {
                    MsgWaitForMultipleObjects(0, IntPtr.Zero, false, 100, 0x04FF);
                    continue;
                }
                Marshal.StructureToPtr(m, buffer, false);
                var ev = new Event { Msg = buffer };
                ushort rc = Dsm(app, src, Control, EventDat, 0x601, ref ev);
                if (ev.Message == 0x101) { Transfer(app, src, s, onPage); if (!s.ShowDriverUi) return; }
                else if (ev.Message == 0x102 || ev.Message == 0x103) return;
                if (rc != DsEvent) { TranslateMessage(ref m); DispatchMessage(ref m); }
            }
        }

        static void Transfer(Identity app, Identity src, ScanSettings s, Action<BitmapSource> onPage)
        {
            var p = new Pending();
            try
            {
                do
                {
                    IntPtr dib = IntPtr.Zero;
                    ushort rc = Dsm(app, src, ImageGroup, NativeDat, Get, ref dib);
                    if (rc == CancelRc) return;
                    if (rc != XferDone) throw Failure(app, src);
                    BitmapSource image;
                    try { image = FromDib(dib, s.Dpi); }
                    finally { GlobalFree(dib); }
                    p = new Pending();
                    Dsm(app, src, Control, PendingDat, 0x701, ref p);
                    onPage(s.ShowDriverUi ? image : Crop(image, s));
                }
                while (p.Count != 0 && !s.Cancelled);
            }
            finally
            {
                p = new Pending();
                Dsm(app, src, Control, PendingDat, Reset, ref p);
            }
        }

        /// <summary>Вырезает выбранную область (в дюймах) из полного скана.</summary>
        public static BitmapSource Crop(BitmapSource b, ScanSettings s)
        {
            if (s.Width <= 0 || s.Height <= 0) return b;
            int x = Math.Max(0, Math.Min(b.PixelWidth - 1, (int)Math.Round(s.X * b.DpiX)));
            int y = Math.Max(0, Math.Min(b.PixelHeight - 1, (int)Math.Round(s.Y * b.DpiY)));
            int w = Math.Max(1, Math.Min(b.PixelWidth - x, (int)Math.Round(s.Width * b.DpiX)));
            int h = Math.Max(1, Math.Min(b.PixelHeight - y, (int)Math.Round(s.Height * b.DpiY)));
            var part = new CroppedBitmap(b, new System.Windows.Int32Rect(x, y, w, h));
            part.Freeze();
            return part;
        }
        static bool SetCap(Identity app, Identity src, ushort cap, ushort type, uint value)
        {
            IntPtr h = GlobalAlloc(0x42, (UIntPtr)6);
            try
            {
                IntPtr p = GlobalLock(h);
                Marshal.WriteInt16(p, 0, (short)type);
                Marshal.WriteInt32(p, 2, unchecked((int)value));
                GlobalUnlock(h);
                var c = new Capability { Cap = cap, Type = 5, Handle = h };
                ushort rc = Dsm(app, src, Control, CapabilityDat, Set, ref c);
                return rc == Success || rc == CheckStatus;
            }
            finally { GlobalFree(h); }
        }

        static ScanException Failure(Identity app, Identity src)
        {
            var st = new Status();
            Dsm(app, src, Control, StatusDat, Get, ref st);
            switch (st.Code)
            {
                case 2: return new ScanException("Драйверу не хватило памяти. Уменьшите разрешение.");
                case 20: return new ScanException("Замятие бумаги. Извлеките лист и повторите.");
                case 21: return new ScanException("Сканер подал несколько листов сразу.");
                case 23: return new ScanException("Сканер не отвечает. Проверьте питание и кабель.");
                case 27: return new ScanException("Открыта крышка сканера.");
                default: return new ScanException("TWAIN-драйвер вернул ошибку " + st.Code + ".");
            }
        }

        /// <summary>DIB в памяти → BMP-файл в памяти → изображение.</summary>
        public static BitmapSource FromDib(IntPtr handle, int dpi)
        {
            IntPtr p = GlobalLock(handle);
            if (p == IntPtr.Zero) throw new ScanException("Драйвер вернул пустое изображение.");
            try { return FromDibPointer(p, dpi); }
            finally { GlobalUnlock(handle); }
        }

        public static BitmapSource FromDibPointer(IntPtr p, int dpi)
        {
            int header = Marshal.ReadInt32(p), w = Marshal.ReadInt32(p, 4), h = Math.Abs(Marshal.ReadInt32(p, 8));
            int bits = Marshal.ReadInt16(p, 14), compression = Marshal.ReadInt32(p, 16), colors = Marshal.ReadInt32(p, 32);
            if (colors == 0 && bits <= 8) colors = 1 << bits;
            int palette = colors * 4 + (compression == 3 && header == 40 ? 12 : 0);
            int size = compression == 0 || compression == 3 ? ((w * bits + 31) / 32 * 4) * h : Marshal.ReadInt32(p, 20);
            int total = header + palette + size;
            var file = new byte[14 + total];
            file[0] = (byte)'B'; file[1] = (byte)'M';
            BitConverter.GetBytes(file.Length).CopyTo(file, 2);
            BitConverter.GetBytes(14 + header + palette).CopyTo(file, 10);
            Marshal.Copy(p, file, 14, total);
            double real = Marshal.ReadInt32(p, 24) * 0.0254;
            using (var m = new MemoryStream(file))
                return WiaBackend.WithDpi(Files.Load(m), real > 30 ? Math.Round(real) : dpi);
        }
    }
}
