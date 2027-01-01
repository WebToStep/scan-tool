using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ScanTool
{
    /// <summary>Изображение BGR, 3 байта на пиксель, без выравнивания строк.</summary>
    public class Raw
    {
        public int W, H;
        public double Dpi;
        public byte[] D;

        public Raw(int w, int h, double dpi) { W = w; H = h; Dpi = dpi; D = new byte[checked(w * h * 3)]; }

        public static Raw From(BitmapSource src)
        {
            double dpi = src.DpiX > 1 ? src.DpiX : 96;
            if (src.Format != PixelFormats.Bgr24)
                src = new FormatConvertedBitmap(src, PixelFormats.Bgr24, null, 0);
            var r = new Raw(src.PixelWidth, src.PixelHeight, dpi);
            src.CopyPixels(r.D, r.W * 3, 0);
            return r;
        }

        public BitmapSource ToBitmap()
        {
            var b = BitmapSource.Create(W, H, Dpi, Dpi, PixelFormats.Bgr24, null, D, W * 3);
            b.Freeze();
            return b;
        }

        public Raw Crop(int x, int y, int w, int h)
        {
            x = Math.Max(0, Math.Min(W - 1, x)); y = Math.Max(0, Math.Min(H - 1, y));
            w = Math.Max(1, Math.Min(W - x, w)); h = Math.Max(1, Math.Min(H - y, h));
            var r = new Raw(w, h, Dpi);
            for (int i = 0; i < h; i++)
                Buffer.BlockCopy(D, ((y + i) * W + x) * 3, r.D, i * w * 3, w * 3);
            return r;
        }

        public Raw Rotate90(bool clockwise)
        {
            var r = new Raw(H, W, Dpi);
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    int nx = clockwise ? H - 1 - y : y;
                    int ny = clockwise ? x : W - 1 - x;
                    int s = (y * W + x) * 3, d = (ny * r.W + nx) * 3;
                    r.D[d] = D[s]; r.D[d + 1] = D[s + 1]; r.D[d + 2] = D[s + 2];
                }
            return r;
        }

        public Raw Mirror()
        {
            var r = new Raw(W, H, Dpi);
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                    Buffer.BlockCopy(D, (y * W + x) * 3, r.D, (y * W + W - 1 - x) * 3, 3);
            return r;
        }

        int Lum(int x, int y)
        {
            int i = (y * W + x) * 3;
            return (D[i] * 29 + D[i + 1] * 150 + D[i + 2] * 77) >> 8;
        }

        int Background()
        {
            var v = new List<int>();
            for (int i = 0; i < 20; i++)
            {
                int x = (W - 1) * i / 19, y = (H - 1) * i / 19;
                v.Add(Lum(x, 0)); v.Add(Lum(x, H - 1)); v.Add(Lum(0, y)); v.Add(Lum(W - 1, y));
            }
            v.Sort();
            return v[v.Count / 2];
        }

        /// <summary>Обрезка полей по содержимому. Если обрезать нечего, возвращает себя.</summary>
        public Raw AutoCrop()
        {
            int bg = Background(), step = Math.Max(1, Math.Max(W, H) / 1500);
            int cols = (W + step - 1) / step, rows = (H + step - 1) / step;
            var cx = new int[cols]; var cy = new int[rows];
            for (int j = 0; j < rows; j++)
                for (int i = 0; i < cols; i++)
                    if (Math.Abs(Lum(i * step, j * step) - bg) > 40) { cx[i]++; cy[j]++; }
            int x0 = 0, x1 = cols - 1, y0 = 0, y1 = rows - 1;
            while (x0 < cols && cx[x0] < 3) x0++;
            while (x1 > x0 && cx[x1] < 3) x1--;
            while (y0 < rows && cy[y0] < 3) y0++;
            while (y1 > y0 && cy[y1] < 3) y1--;
            if (x0 >= x1 || y0 >= y1) return this;
            int pad = (int)(Dpi * 0.08);
            int px = Math.Max(0, x0 * step - pad), py = Math.Max(0, y0 * step - pad);
            int qx = Math.Min(W, (x1 + 1) * step + pad), qy = Math.Min(H, (y1 + 1) * step + pad);
            if (px == 0 && py == 0 && qx == W && qy == H) return this;
            return Crop(px, py, qx - px, qy - py);
        }

        /// <summary>Пустая страница: почти всё, кроме краёв, одного тона.</summary>
        public bool IsBlank()
        {
            int step = Math.Max(1, Math.Max(W, H) / 700), mx = W / 25, my = H / 25, n = 0;
            var h = new int[256];
            for (int y = my; y < H - my; y += step)
                for (int x = mx; x < W - mx; x += step) { h[Lum(x, y)]++; n++; }
            if (n == 0) return false;
            int median = 0;
            for (int a = h[0]; a < n / 2 && median < 255; ) a += h[++median];
            int other = 0;
            for (int v = 0; v < 256; v++) if (Math.Abs(v - median) > 45) other += h[v];
            return other < n * 0.0005;
        }

        /// <summary>Угол наклона строк текста в градусах, в пределах ±7.</summary>
        public double FindSkew()
        {
            int bg = Background(), step = Math.Max(1, Math.Max(W, H) / 900);
            var px = new List<int>(); var py = new List<int>();
            for (int y = 0; y < H; y += step)
                for (int x = 0; x < W; x += step)
                    if (Math.Abs(Lum(x, y) - bg) > 60) { px.Add(x / step); py.Add(y / step); }
            if (px.Count < 50) return 0;
            double best = 0, bestScore = -1;
            for (int pass = 0; pass < 2; pass++)
            {
                double centre = best, range = pass == 0 ? 7 : 0.5, inc = pass == 0 ? 0.5 : 0.1;
                for (double a = centre - range; a <= centre + range + 1e-9; a += inc)
                {
                    double score = Score(px, py, a, H / step + W / step);
                    if (score > bestScore) { bestScore = score; best = a; }
                }
            }
            return bestScore > Score(px, py, 0, H / step + W / step) * 1.05 ? best : 0;
        }

        static double Score(List<int> px, List<int> py, double angle, int size)
        {
            double t = Math.Tan(angle * Math.PI / 180);
            var hist = new int[size * 2 + 4];
            for (int i = 0; i < px.Count; i++)
            {
                int k = (int)Math.Round(py[i] - px[i] * t) + size;
                if (k >= 0 && k < hist.Length) hist[k]++;
            }
            double s = 0;
            for (int i = 1; i < hist.Length; i++) { double d = hist[i] - hist[i - 1]; s += d * d; }
            return s;
        }

        /// <summary>Поворот на произвольный угол без изменения размера листа.</summary>
        public Raw Deskew(double angle)
        {
            if (Math.Abs(angle) < 0.05) return this;
            var r = new Raw(W, H, Dpi);
            byte fill = (byte)Background();
            double c = Math.Cos(angle * Math.PI / 180), s = Math.Sin(angle * Math.PI / 180);
            double cx = (W - 1) / 2.0, cy = (H - 1) / 2.0;
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    double sx = cx + (x - cx) * c - (y - cy) * s, sy = cy + (x - cx) * s + (y - cy) * c;
                    int ix = (int)Math.Floor(sx), iy = (int)Math.Floor(sy), d = (y * W + x) * 3;
                    if (ix < 0 || iy < 0 || ix >= W - 1 || iy >= H - 1)
                    {
                        r.D[d] = r.D[d + 1] = r.D[d + 2] = fill;
                        continue;
                    }
                    double fx = sx - ix, fy = sy - iy;
                    int p = (iy * W + ix) * 3, q = p + W * 3;
                    for (int k = 0; k < 3; k++)
                        r.D[d + k] = (byte)((D[p + k] * (1 - fx) + D[p + 3 + k] * fx) * (1 - fy)
                                          + (D[q + k] * (1 - fx) + D[q + 3 + k] * fx) * fy + 0.5);
                }
            return r;
        }
    }

    /// <summary>Неразрушающие настройки изображения.</summary>
    public class Adjust
    {
        public ColorMode Mode = ColorMode.Color;
        public int Brightness, Contrast; // -100..100
        public bool AutoLevels, Invert;
        /// <summary>Очистка фона: бумага становится белой.</summary>
        public bool Clean;

        public Adjust Clone() { return (Adjust)MemberwiseClone(); }

        /// <summary>Самый частый светлый тон каждого канала считается бумагой и переводится в белый.</summary>
        static void Whiten(Raw r)
        {
            byte[] d = r.D;
            int step = Math.Max(1, d.Length / 3 / 500000) * 3;
            var white = new double[3];
            for (int c = 0; c < 3; c++)
            {
                var h = new int[256];
                int n = 0, peak = 255;
                for (int i = c; i < d.Length; i += step) { h[d[i]]++; n++; }
                long best = -1;
                for (int v = 100; v < 256; v++)
                {
                    long sum = 0;
                    for (int k = Math.Max(0, v - 3); k <= Math.Min(255, v + 3); k++) sum += h[k];
                    if (sum >= best) { best = sum; peak = v; }
                }
                if (best < n / 5) return; // фон не преобладает: это фотография, её не трогаем
                white[c] = peak * 0.93;
            }
            var lut = new byte[3][];
            for (int c = 0; c < 3; c++)
            {
                lut[c] = new byte[256];
                for (int v = 0; v < 256; v++) lut[c][v] = (byte)Math.Min(255, v * 255 / white[c] + 0.5);
            }
            for (int i = 0; i + 2 < d.Length; i += 3) { d[i] = lut[0][d[i]]; d[i + 1] = lut[1][d[i + 1]]; d[i + 2] = lut[2][d[i + 2]]; }
        }

        public void Apply(Raw r)
        {
            if (Clean) Whiten(r);
            int lo = 0, hi = 255;
            if (AutoLevels)
            {
                var h = new int[256];
                int n = 0, step = Math.Max(1, r.D.Length / 3 / 1000000);
                for (int i = 0; i + 2 < r.D.Length; i += 3 * step)
                {
                    h[(r.D[i] * 29 + r.D[i + 1] * 150 + r.D[i + 2] * 77) >> 8]++;
                    n++;
                }
                int cut = n / 200, a = 0;
                while (lo < 255 && (a += h[lo]) <= cut) lo++;
                a = 0;
                while (hi > 0 && (a += h[hi]) <= cut) hi--;
                if (hi - lo < 20) { lo = 0; hi = 255; }
            }
            double gain = Contrast >= 0 ? 1 + Contrast / 50.0 : 1 + Contrast / 125.0;
            var lut = new byte[256];
            for (int i = 0; i < 256; i++)
            {
                double v = (i - lo) * 255.0 / (hi - lo);
                v = (v - 128) * gain + 128 + Brightness * 1.27;
                if (Invert) v = 255 - v;
                lut[i] = (byte)Math.Max(0, Math.Min(255, v + 0.5));
            }
            byte[] d = r.D;
            for (int i = 0; i < d.Length; i++) d[i] = lut[d[i]];
            if (Mode == ColorMode.Color) return;

            var hist = new int[256];
            for (int i = 0; i < d.Length; i += 3)
            {
                byte g = (byte)((d[i] * 29 + d[i + 1] * 150 + d[i + 2] * 77) >> 8);
                d[i] = d[i + 1] = d[i + 2] = g;
                hist[g]++;
            }
            if (Mode == ColorMode.Gray) return;
            int t = Otsu(hist, d.Length / 3);
            for (int i = 0; i < d.Length; i++) d[i] = d[i] > t ? (byte)255 : (byte)0;
        }

        static int Otsu(int[] h, int total)
        {
            double sum = 0, sb = 0, best = -1;
            for (int i = 0; i < 256; i++) sum += (double)i * h[i];
            int wb = 0, t = 128;
            for (int i = 0; i < 256; i++)
            {
                wb += h[i];
                int wf = total - wb;
                if (wb == 0) continue;
                if (wf == 0) break;
                sb += (double)i * h[i];
                double mb = sb / wb, mf = (sum - sb) / wf, v = (double)wb * wf * (mb - mf) * (mb - mf);
                if (v > best) { best = v; t = i; }
            }
            // Почти однотонный лист: не превращаем бумажный шум в точки.
            return t > 200 ? 200 : t;
        }
    }

    public static class Files
    {
        public static BitmapSource Load(Stream s)
        {
            var f = BitmapFrame.Create(s, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            f.Freeze();
            return f;
        }

        public static BitmapSource Load(string path)
        {
            using (var s = File.OpenRead(path)) return Load(s);
        }

        public static void Encode(BitmapEncoder e, BitmapSource b, Stream s)
        {
            e.Frames.Add(BitmapFrame.Create(b));
            e.Save(s);
        }

        public static byte[] Jpeg(BitmapSource b, int quality)
        {
            using (var m = new MemoryStream())
            {
                Encode(new JpegBitmapEncoder { QualityLevel = quality }, b, m);
                return m.ToArray();
            }
        }

        public static BitmapSource Scale(BitmapSource b, int maxSide)
        {
            double k = (double)maxSide / Math.Max(b.PixelWidth, b.PixelHeight);
            if (k >= 1) return b;
            var t = new TransformedBitmap(b, new ScaleTransform(k, k));
            t.Freeze();
            return t;
        }

        /// <summary>Переводит в самый компактный формат пикселей для выбранного режима.</summary>
        public static BitmapSource Compact(Raw r, ColorMode mode)
        {
            if (mode == ColorMode.Color) return r.ToBitmap();
            if (mode == ColorMode.Gray)
            {
                var g = new byte[r.W * r.H];
                for (int i = 0; i < g.Length; i++) g[i] = r.D[i * 3];
                var b = BitmapSource.Create(r.W, r.H, r.Dpi, r.Dpi, PixelFormats.Gray8, null, g, r.W);
                b.Freeze();
                return b;
            }
            int stride;
            byte[] bits = Bits(r, out stride);
            var bw = BitmapSource.Create(r.W, r.H, r.Dpi, r.Dpi, PixelFormats.BlackWhite, null, bits, stride);
            bw.Freeze();
            return bw;
        }

        static byte[] Bits(Raw r, out int stride)
        {
            stride = (r.W + 7) / 8;
            var bits = new byte[stride * r.H];
            for (int y = 0; y < r.H; y++)
                for (int x = 0; x < r.W; x++)
                    if (r.D[(y * r.W + x) * 3] > 127) bits[y * stride + (x >> 3)] |= (byte)(0x80 >> (x & 7));
            return bits;
        }

        /// <summary>Пишет во временный файл рядом и переименовывает: недописанный файл не остаётся.</summary>
        public static void WriteSafely(string path, Action<Stream> write)
        {
            string tmp = path + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
            try
            {
                using (var s = new FileStream(tmp, FileMode.CreateNew, FileAccess.ReadWrite)) write(s);
                File.Move(tmp, path);
            }
            finally
            {
                if (File.Exists(tmp)) File.Delete(tmp);
            }
        }

        public static void SaveOne(string path, string format, Raw r, ColorMode mode, int quality)
        {
            BitmapEncoder e;
            BitmapSource b = Compact(r, mode);
            switch (format)
            {
                case "JPG":
                    if (mode == ColorMode.BlackWhite) b = Compact(r, ColorMode.Gray);
                    e = new JpegBitmapEncoder { QualityLevel = quality };
                    break;
                case "PNG": e = new PngBitmapEncoder(); break;
                case "BMP": e = new BmpBitmapEncoder(); break;
                default: throw new ArgumentException(L.T("Неизвестный формат: ") + format);
            }
            WriteSafely(path, delegate(Stream s) { Encode(e, b, s); });
        }

        public static void SaveTiff(string path, int count, Func<int, Raw> page, Func<int, ColorMode> mode)
        {
            // TiffBitmapEncoder держит все кадры до записи; они читаются лениво только из памяти.
            bool allBw = true;
            for (int i = 0; i < count; i++) allBw &= mode(i) == ColorMode.BlackWhite;
            var e = new TiffBitmapEncoder { Compression = allBw ? TiffCompressOption.Ccitt4 : TiffCompressOption.Lzw };
            for (int i = 0; i < count; i++) e.Frames.Add(BitmapFrame.Create(Compact(page(i), mode(i))));
            WriteSafely(path, delegate(Stream s) { e.Save(s); });
        }

        /// <summary>text — распознанные строки страницы: они ложатся невидимым слоем, и в PDF работают поиск и копирование.</summary>
        public static void SavePdf(string path, int count, Func<int, Raw> page, Func<int, ColorMode> mode, int quality, Func<Raw, List<OcrLine>> text = null)
        {
            WriteSafely(path, delegate(Stream s)
            {
                var offsets = new List<long>();
                var chars = new Dictionary<char, int>();
                int fonts = 3 + count * 3; // номер словаря шрифтов текстового слоя
                Text(s, "%PDF-1.4\n%\u00e2\u00e3\u00cf\u00d3\n");
                Action<string> obj = delegate(string body)
                {
                    offsets.Add(s.Position);
                    Text(s, offsets.Count + " 0 obj\n" + body + "\nendobj\n");
                };
                Action<string, byte[]> stream = delegate(string dict, byte[] data)
                {
                    offsets.Add(s.Position);
                    Text(s, offsets.Count + " 0 obj\n<< " + dict + " /Length " + data.Length + " >>\nstream\n");
                    s.Write(data, 0, data.Length);
                    Text(s, "\nendstream\nendobj\n");
                };
                obj("<< /Type /Catalog /Pages 2 0 R >>");
                var kids = new StringBuilder();
                for (int i = 0; i < count; i++) kids.Append(3 + i * 3).Append(" 0 R ");
                obj("<< /Type /Pages /Count " + count + " /Kids [ " + kids + "] >>");
                for (int i = 0; i < count; i++)
                {
                    Raw r = page(i);
                    ColorMode m = mode(i);
                    double ph = r.H * 72.0 / r.Dpi;
                    string w = Num(r.W * 72.0 / r.Dpi), h = Num(ph);
                    int id = 3 + i * 3;
                    obj("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 " + w + " " + h + "] /Contents " + (id + 1)
                        + " 0 R /Resources << /XObject << /Im " + (id + 2) + " 0 R >>" + (text != null ? " /Font " + fonts + " 0 R" : "") + " >> >>");
                    string draw = "q " + w + " 0 0 " + h + " 0 0 cm /Im Do Q";
                    if (text != null) draw += "\n" + Layer(text(r), r, chars, ph);
                    stream("/Filter /FlateDecode", Zlib(Encoding.ASCII.GetBytes(draw)));
                    if (m == ColorMode.BlackWhite)
                    {
                        int stride;
                        stream("/Type /XObject /Subtype /Image /Width " + r.W + " /Height " + r.H
                            + " /ColorSpace /DeviceGray /BitsPerComponent 1 /Filter /FlateDecode", Zlib(Bits(r, out stride)));
                    }
                    else
                        stream("/Type /XObject /Subtype /Image /Width " + r.W + " /Height " + r.H + " /ColorSpace "
                            + (m == ColorMode.Gray ? "/DeviceGray" : "/DeviceRGB") + " /BitsPerComponent 8 /Filter /DCTDecode", Jpeg(Compact(r, m), quality));
                }
                if (text != null)
                {
                    // Шрифт без начертаний: текст невидим, нужны только коды и их соответствие Юникоду.
                    int n = (chars.Count + 254) / 255;
                    var list = new StringBuilder("<<");
                    for (int j = 0; j < n; j++) list.Append(" /F").Append(j + 1).Append(' ').Append(fonts + 2 + j * 2).Append(" 0 R");
                    obj(list + " >>");
                    obj("<< /Type /FontDescriptor /FontName /ScanToolText /Flags 32 /FontBBox [0 -200 500 800] /ItalicAngle 0 /Ascent 800 /Descent -200 /CapHeight 700 /StemV 80 >>");
                    var widths = new StringBuilder();
                    for (int k = 0; k < 256; k++) widths.Append("500 ");
                    for (int j = 0; j < n; j++)
                    {
                        obj("<< /Type /Font /Subtype /Type1 /BaseFont /ScanToolText /FirstChar 0 /LastChar 255 /Widths [ " + widths
                            + "] /FontDescriptor " + (fonts + 1) + " 0 R /ToUnicode " + (fonts + 3 + j * 2) + " 0 R >>");
                        var pairs = new List<string>();
                        foreach (var p in chars)
                            if (p.Value / 255 == j) pairs.Add("<" + (p.Value % 255 + 1).ToString("X2") + "> <" + ((int)p.Key).ToString("X4") + ">\n");
                        var map = new StringBuilder("/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n"
                            + "/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n/CMapName /Adobe-Identity-UCS def\n/CMapType 2 def\n"
                            + "1 begincodespacerange\n<00> <FF>\nendcodespacerange\n");
                        for (int k = 0; k < pairs.Count; k += 100)
                        {
                            int size = Math.Min(100, pairs.Count - k);
                            map.Append(size).Append(" beginbfchar\n");
                            for (int q = 0; q < size; q++) map.Append(pairs[k + q]);
                            map.Append("endbfchar\n");
                        }
                        map.Append("endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend");
                        stream("", Encoding.ASCII.GetBytes(map.ToString()));
                    }
                }
                long xref = s.Position;
                Text(s, "xref\n0 " + (offsets.Count + 1) + "\n0000000000 65535 f \n");
                foreach (long o in offsets) Text(s, o.ToString("0000000000") + " 00000 n \n");
                Text(s, "trailer\n<< /Size " + (offsets.Count + 1) + " /Root 1 0 R >>\nstartxref\n" + xref + "\n%%EOF\n");
            });
        }

        /// <summary>Невидимый текст поверх картинки: каждое слово растянуто на своё место на листе.</summary>
        static string Layer(List<OcrLine> lines, Raw r, Dictionary<char, int> chars, double pageH)
        {
            var b = new StringBuilder("BT 3 Tr\n");
            double k = 72.0 / r.Dpi;
            foreach (OcrLine line in lines)
            {
                double top = double.MaxValue, bottom = 0;
                foreach (OcrWord w in line.Words) { top = Math.Min(top, w.Y); bottom = Math.Max(bottom, w.Y + w.H); }
                double size = Math.Max(1, (bottom - top) * k), y = pageH - bottom * k + size * 0.2;
                foreach (OcrWord w in line.Words)
                {
                    if (w.Text.Length == 0 || w.W <= 0) continue;
                    double stretch = Math.Max(1, Math.Min(1000, w.W * k / (w.Text.Length * 0.5 * size) * 100));
                    b.Append("1 0 0 1 ").Append(Num(w.X * k)).Append(' ').Append(Num(y)).Append(" Tm ").Append(Num(stretch)).Append(" Tz ");
                    int font = -1;
                    foreach (char c in w.Text + " ")
                    {
                        if (char.IsSurrogate(c)) continue;
                        int index;
                        if (!chars.TryGetValue(c, out index)) chars[c] = index = chars.Count;
                        if (index / 255 != font)
                        {
                            if (font >= 0) b.Append("> Tj ");
                            font = index / 255;
                            b.Append("/F").Append(font + 1).Append(' ').Append(Num(size)).Append(" Tf <");
                        }
                        b.Append((index % 255 + 1).ToString("X2"));
                    }
                    if (font >= 0) b.Append("> Tj\n");
                }
            }
            return b.Append("ET").ToString();
        }
        static string Num(double v) { return v.ToString("0.##", CultureInfo.InvariantCulture); }

        static void Text(Stream s, string t)
        {
            byte[] b = Encoding.GetEncoding(28591).GetBytes(t);
            s.Write(b, 0, b.Length);
        }

        static byte[] Zlib(byte[] data)
        {
            using (var m = new MemoryStream())
            {
                m.WriteByte(0x78); m.WriteByte(0x9C);
                using (var z = new DeflateStream(m, CompressionMode.Compress, true)) z.Write(data, 0, data.Length);
                uint a = 1, b = 0;
                foreach (byte x in data) { a = (a + x) % 65521; b = (b + a) % 65521; }
                uint sum = (b << 16) | a;
                for (int i = 24; i >= 0; i -= 8) m.WriteByte((byte)(sum >> i));
                return m.ToArray();
            }
        }
    }
}
