using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ScanTool
{
    /// <summary>
    /// Уменьшенная копия скана, которая заполняется по мере поступления строк от сканера.
    /// Пишет поток сканирования, читает поток окна.
    /// </summary>
    public class LiveImage
    {
        const int Side = 1400;
        readonly object gate = new object();
        byte[] pixels;             // BGRA; ещё не пришедшие строки прозрачны
        int width, height;
        int cropX, cropY, cropW, cropH;
        int from, to;              // изменённые строки, ещё не показанные окном
        bool restarted;
        double edge;

        /// <summary>Сканер начал отдавать изображение.</summary>
        public bool HasData { get { lock (gate) return pixels != null; } }
        /// <summary>Докуда дошло сканирование: 0..1 по высоте листа.</summary>
        public double Edge { get { lock (gate) return edge; } }

        /// <summary>Новая страница; area — показываемая часть в пикселях исходного изображения.</summary>
        public void Begin(Int32Rect area)
        {
            lock (gate)
            {
                cropX = area.X; cropY = area.Y; cropW = area.Width; cropH = area.Height;
                double k = Math.Min(1, (double)Side / Math.Max(cropW, cropH));
                width = Math.Max(1, (int)(cropW * k));
                height = Math.Max(1, (int)(cropH * k));
                pixels = new byte[width * height * 4];
                from = to = 0;
                edge = 0;
                restarted = true;
            }
        }

        /// <summary>Строки исходного изображения: 8 бит серого, 24 или 32 бита цвета.</summary>
        public void Rows(int first, int count, byte[] data, int offset, int stride, int bits, bool rgb)
        {
            if (bits != 8 && bits != 24 && bits != 32) return;
            lock (gate)
            {
                if (pixels == null) return;
                int step = bits / 8;
                int a = Math.Max(0, (int)((long)(first - cropY) * height / cropH) - 1);
                int b = Math.Min(height - 1, (int)((long)(first + count - cropY) * height / cropH) + 1);
                for (int y = a; y <= b; y++)
                {
                    int row = cropY + (int)((long)y * cropH / height) - first;
                    if (row < 0 || row >= count) continue;
                    int src = offset + row * stride, dst = y * width * 4;
                    for (int x = 0; x < width; x++, dst += 4)
                    {
                        int p = src + (cropX + (int)((long)x * cropW / width)) * step;
                        if (step == 1) pixels[dst] = pixels[dst + 1] = pixels[dst + 2] = data[p];
                        else
                        {
                            pixels[dst] = data[rgb ? p + 2 : p];
                            pixels[dst + 1] = data[p + 1];
                            pixels[dst + 2] = data[rgb ? p : p + 2];
                        }
                        pixels[dst + 3] = 255;
                    }
                    if (from == to) { from = y; to = y + 1; }
                    else { from = Math.Min(from, y); to = Math.Max(to, y + 1); }
                    edge = (y + 1.0) / height;
                }
            }
        }

        /// <summary>Переносит новые строки на экран. Возвращает ту же картинку или новую, если началась другая страница.</summary>
        public WriteableBitmap Show(WriteableBitmap shown)
        {
            lock (gate)
            {
                if (pixels == null) return shown;
                if (restarted || shown == null)
                {
                    shown = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
                    restarted = false;
                    from = 0;
                    to = height;
                }
                if (to > from) shown.WritePixels(new Int32Rect(0, from, width, to - from), pixels, width * 4, from * width * 4);
                from = to = 0;
                return shown;
            }
        }
    }
}
