using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;
using ComTypes = System.Runtime.InteropServices.ComTypes;

namespace ScanTool
{
    /// <summary>WIA 2.0: отдаёт скан со стекла по частям, пока каретка ещё движется.</summary>
    static class Wia2
    {
        static readonly Guid Flatbed = new Guid("FB607B1F-43F3-488B-855B-FB703EC342A6");
        static readonly Guid BmpFormat = new Guid("B96B3CAB-0728-11D3-9D7B-0000F81EF32E");

        [StructLayout(LayoutKind.Sequential)] struct PropSpec { public uint Kind; public IntPtr Id; }
        [StructLayout(LayoutKind.Explicit, Size = 16)]
        struct Variant // PROPVARIANT в 32-битном процессе
        {
            [FieldOffset(0)] public ushort Type;
            [FieldOffset(8)] public int Int;
            [FieldOffset(8)] public IntPtr Pointer;
            [FieldOffset(12)] public IntPtr Items;
        }
        [StructLayout(LayoutKind.Sequential)] struct Progress { public int Message, Percent; public ulong Bytes; public int Error; }

        [ComImport, Guid("79C07CF1-CBDD-41ee-8EC3-F00080CADA7A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDevMgr
        {
            void EnumDeviceInfo(int flags, out IntPtr list);
            void CreateDevice(int flags, [MarshalAs(UnmanagedType.BStr)] string id, out IItem root);
        }
        [ComImport, Guid("6CBA0075-1287-407d-9B77-CF0E030435CC"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IItem
        {
            void CreateChildItem(int flags, int creation, [MarshalAs(UnmanagedType.BStr)] string name, out IItem item);
            void DeleteItem(int flags);
            void EnumChildItems(IntPtr category, out IEnumItem list);
            void FindItemByName(int flags, [MarshalAs(UnmanagedType.BStr)] string name, out IItem item);
            void GetItemCategory(out Guid category);
        }
        [ComImport, Guid("59970AF4-CD0D-44d9-AB24-52295630E582"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IEnumItem
        {
            [PreserveSig] int Next(uint count, out IItem item, out uint fetched);
        }
        [ComImport, Guid("98B5E8A0-29CC-491a-AAC0-E6DB4FDCCEB6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IProps
        {
            [PreserveSig] int ReadMultiple(uint n, [In, MarshalAs(UnmanagedType.LPArray)] PropSpec[] spec, [In, Out, MarshalAs(UnmanagedType.LPArray)] Variant[] v);
            [PreserveSig] int WriteMultiple(uint n, [In, MarshalAs(UnmanagedType.LPArray)] PropSpec[] spec, [In, MarshalAs(UnmanagedType.LPArray)] Variant[] v, uint first);
            void DeleteMultiple(); void ReadNames(); void WriteNames(); void DeleteNames(); void Commit(); void Revert();
            void Enum(); void SetTimes(); void SetClass(); void Stat();
            [PreserveSig] int GetAttributes(uint n, [In, MarshalAs(UnmanagedType.LPArray)] PropSpec[] spec, [In, Out, MarshalAs(UnmanagedType.LPArray)] uint[] flags, [In, Out, MarshalAs(UnmanagedType.LPArray)] Variant[] v);
        }
        [ComImport, Guid("c39d6942-2f4e-4d04-92fe-4ef4d3a1de5a"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ITransfer
        {
            [PreserveSig] int Download(int flags, ICallback callback);
        }
        [ComImport, Guid("27d4eaaf-28a6-4ca5-9aab-e678168b9527"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ICallback
        {
            [PreserveSig] int TransferCallback(int flags, ref Progress p);
            [PreserveSig] int GetNextStream(int flags, [MarshalAs(UnmanagedType.BStr)] string name, [MarshalAs(UnmanagedType.BStr)] string fullName, out ComTypes.IStream stream);
        }

        [DllImport("ole32")] static extern int PropVariantClear(ref Variant v);

        class Store : IWiaProps
        {
            readonly IProps p;
            public Store(object item) { p = (IProps)item; }
            static PropSpec[] Spec(int id) { return new[] { new PropSpec { Kind = 1, Id = (IntPtr)id } }; }

            public int Get(int id, int fallback)
            {
                var v = new Variant[1];
                int r = p.ReadMultiple(1, Spec(id), v), n = v[0].Type == 3 ? v[0].Int : fallback;
                PropVariantClear(ref v[0]);
                return r == 0 ? n : fallback;
            }
            public bool Set(int id, int value) { return p.WriteMultiple(1, Spec(id), new[] { new Variant { Type = 3, Int = value } }, 2) == 0; }
            public int Max(int id)
            {
                var v = new Variant[1];
                var flags = new uint[1];
                int n = 0;
                if (p.GetAttributes(1, Spec(id), flags, v) == 0 && (flags[0] & 0x10) != 0 && v[0].Type == 0x1003 && v[0].Int > 2)
                    n = Marshal.ReadInt32(v[0].Items, 8); // минимум, обычное, максимум, шаг
                PropVariantClear(ref v[0]);
                return n;
            }
            public bool SetFormat(Guid format)
            {
                IntPtr g = Marshal.AllocCoTaskMem(16);
                try
                {
                    Marshal.Copy(format.ToByteArray(), 0, g, 16);
                    return p.WriteMultiple(1, Spec(4106), new[] { new Variant { Type = 72, Pointer = g } }, 2) == 0;
                }
                finally { Marshal.FreeCoTaskMem(g); }
            }
        }

        static IItem Glass(IItem root)
        {
            IEnumItem list;
            root.EnumChildItems(IntPtr.Zero, out list);
            IItem first = null, item;
            uint n;
            while (list.Next(1, out item, out n) == 0 && n == 1)
            {
                Guid category;
                try { item.GetItemCategory(out category); } catch (COMException) { category = Guid.Empty; }
                if (category == Flatbed) return item;
                if (first == null) first = item;
            }
            return first;
        }

        /// <summary>Возвращает false, если сканер не готов к такой передаче и нужен обычный способ.</summary>
        public static bool Scan(string id, ScanSettings s, Action<BitmapSource> onPage)
        {
            ITransfer transfer;
            Store props;
            try
            {
                Type t = Type.GetTypeFromCLSID(new Guid("B6C292BC-7C88-41ee-8B54-8EC92617E599"));
                IItem root;
                ((IDevMgr)Activator.CreateInstance(t)).CreateDevice(0, id, out root);
                IItem item = Glass(root);
                if (item == null) return false;
                props = new Store(item);
                transfer = (ITransfer)item;
                if (!props.SetFormat(BmpFormat)) return false;
            }
            catch (COMException) { return false; }
            catch (InvalidCastException) { return false; }

            int dpi = WiaBackend.Setup(props, s);
            var target = new Target(s);
            int r = transfer.Download(0, target);
            GC.KeepAlive(props);
            if (s.Cancelled) return true;
            if (r < 0) Marshal.ThrowExceptionForHR(r, new IntPtr(-1));
            if (target.Error < 0) Marshal.ThrowExceptionForHR(target.Error, new IntPtr(-1));
            if (target.Stream == null || target.Stream.Data.Length == 0) throw new ScanException(L.T("Сканер не отдал изображение."));
            target.Stream.Data.Position = 0;
            onPage(WiaBackend.WithDpi(Files.Load(target.Stream.Data), dpi));
            return true;
        }

        [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
        class Target : ICallback
        {
            readonly ScanSettings s;
            public BmpStream Stream;
            public int Error;
            public Target(ScanSettings s) { this.s = s; }

            public int TransferCallback(int flags, ref Progress p)
            {
                if (p.Error < 0) Error = p.Error;
                return s.Cancelled ? 1 : 0; // S_FALSE останавливает сканер
            }

            public int GetNextStream(int flags, string name, string fullName, out ComTypes.IStream stream)
            {
                stream = Stream = new BmpStream(s.Live);
                return 0;
            }
        }

        /// <summary>Принимает BMP от службы WIA и сразу передаёт готовые строки на экран.</summary>
        [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
        public class BmpStream : ComTypes.IStream
        {
            public readonly MemoryStream Data = new MemoryStream();
            readonly LiveImage live;
            int start, height, stride, bits, done = -1;
            bool bottomUp;

            public BmpStream(LiveImage live) { this.live = live; }

            void Feed()
            {
                if (done == -2 || Data.Length < 54) return;
                byte[] d = Data.GetBuffer();
                if (done == -1)
                {
                    if (d[0] != 'B' || d[1] != 'M') return;
                    start = BitConverter.ToInt32(d, 10);
                    int w = BitConverter.ToInt32(d, 18), h = BitConverter.ToInt32(d, 22);
                    bits = BitConverter.ToInt16(d, 28);
                    if (start < 54 || w <= 0 || h == 0 || h == int.MinValue || (bits != 8 && bits != 24) || BitConverter.ToInt32(d, 30) != 0) { done = -2; return; }
                    bottomUp = h > 0;
                    height = Math.Abs(h);
                    stride = (w * bits + 31) / 32 * 4;
                    long total = start + (long)stride * height;
                    if (total > 1L << 30) { done = -2; return; }
                    if (Data.Capacity < total) { Data.Capacity = (int)total; d = Data.GetBuffer(); }
                    done = 0;
                    live.Begin(new Int32Rect(0, 0, w, height));
                }
                int ready = (int)Math.Min(height, (Data.Length - start) / stride);
                if (!bottomUp) { if (ready > done) live.Rows(done, ready - done, d, start + done * stride, stride, bits, false); }
                else for (int i = done; i < ready; i++) live.Rows(height - 1 - i, 1, d, start + i * stride, stride, bits, false);
                done = Math.Max(done, ready);
            }

            public void Write(byte[] data, int count, IntPtr written)
            {
                Data.Write(data, 0, count);
                if (written != IntPtr.Zero) Marshal.WriteInt32(written, count);
                Feed();
            }
            public void Read(byte[] data, int count, IntPtr read)
            {
                int n = Data.Read(data, 0, count);
                if (read != IntPtr.Zero) Marshal.WriteInt32(read, n);
            }
            public void Seek(long move, int origin, IntPtr position)
            {
                long p = Data.Seek(move, (SeekOrigin)origin);
                if (position != IntPtr.Zero) Marshal.WriteInt64(position, p);
            }
            public void SetSize(long size) { if (size > Data.Capacity) Data.Capacity = (int)size; }
            public void Stat(out ComTypes.STATSTG info, int flag) { info = new ComTypes.STATSTG { type = 2, cbSize = Data.Length, grfMode = 2 }; }
            public void Commit(int flags) { }
            public void Revert() { }
            public void CopyTo(ComTypes.IStream target, long count, IntPtr read, IntPtr written) { throw new NotImplementedException(); }
            public void LockRegion(long offset, long count, int type) { throw new NotImplementedException(); }
            public void UnlockRegion(long offset, long count, int type) { throw new NotImplementedException(); }
            public void Clone(out ComTypes.IStream copy) { throw new NotImplementedException(); }
        }
    }
}
