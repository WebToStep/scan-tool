using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

[assembly: AssemblyTitle("Scan Tool")]
[assembly: AssemblyProduct("Scan Tool")]
[assembly: AssemblyVersion("1.5.0.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.5")]

namespace ScanTool
{
    public class ScanPage : INotifyPropertyChanged
    {
        public string Original, Current;      // полноразмерные PNG во временной папке
        public byte[] Proxy;                  // уменьшенная копия для экрана
        public double Dpi;
        public bool Saved;
        public Adjust Adjust = new Adjust();
        BitmapSource thumb;
        int number;
        public BitmapSource Thumb { get { return thumb; } set { thumb = value; Raise("Thumb"); } }
        public int Number { get { return number; } set { number = value; Raise("Number"); } }
        public event PropertyChangedEventHandler PropertyChanged;
        void Raise(string n) { if (PropertyChanged != null) PropertyChanged(this, new PropertyChangedEventArgs(n)); }

        public static ScanPage Create(BitmapSource image, string folder, Adjust adjust)
        {
            var p = new ScanPage { Adjust = adjust };
            p.Store(image, folder);
            p.Original = p.Current;
            return p;
        }

        public void Store(BitmapSource image, string folder)
        {
            string path = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".png");
            Files.WriteSafely(path, delegate(Stream s) { Files.Encode(new PngBitmapEncoder(), image, s); });
            string old = Current;
            Current = path;
            Dpi = image.DpiX;
            Proxy = Files.Jpeg(Files.Scale(image, 2000), 90);
            if (old != null && old != Original) File.Delete(old);
        }

        public BitmapSource Display(int side)
        {
            using (var m = new MemoryStream(Proxy))
            {
                Raw r = Raw.From(Files.Scale(Files.Load(m), side));
                Adjust.Apply(r);
                return r.ToBitmap();
            }
        }

        public Raw Render()
        {
            Raw r = Raw.From(Files.Load(Current));
            r.Dpi = Dpi;
            Adjust.Apply(r);
            return r;
        }
    }

    /// <summary>Рисует страницу вместо устройства: запуск с ключом --demo.</summary>
    public class DemoBackend : IScanBackend
    {
        public List<ScannerInfo> List()
        {
            return new List<ScannerInfo> { new ScannerInfo { Id = "demo", Name = "Демо-сканер", Kind = "Демо", Backend = this, Sources = 7 } };
        }

        public void Scan(ScannerInfo scanner, ScanSettings s, Action<BitmapSource> onPage)
        {
            int pages = s.Source == PaperSource.Flatbed ? 1 : 3;
            for (int i = 1; i <= pages && !s.Cancelled; i++)
            {
                BitmapSource b = new FormatConvertedBitmap(Draw(s.Dpi, i), PixelFormats.Bgr24, null, 0);
                int stride = (b.PixelWidth * 3 + 3) / 4 * 4, band = Math.Max(1, b.PixelHeight / 50);
                var d = new byte[stride * b.PixelHeight];
                b.CopyPixels(d, stride, 0);
                s.Live.Begin(new Int32Rect(0, 0, b.PixelWidth, b.PixelHeight));
                for (int y = 0; y < b.PixelHeight; y += band)
                {
                    if (s.Cancelled) return;
                    Thread.Sleep(Delay);
                    s.Live.Rows(y, Math.Min(band, b.PixelHeight - y), d, y * stride, stride, 24, false);
                }
                b.Freeze();
                onPage(b);
            }
        }

        /// <summary>Пауза между полосами, мс.</summary>
        public static int Delay = 60;

        public static BitmapSource Draw(int dpi, int page)
        {
            double w = 8.27 * 96, h = 11.69 * 96;
            var v = new DrawingVisual();
            using (var d = v.RenderOpen())
            {
                d.DrawRectangle(new SolidColorBrush(Color.FromRgb(250, 249, 245)), null, new Rect(0, 0, w, h));
                d.PushTransform(new RotateTransform(2, w / 2, h / 2));
                var f = new Typeface("Segoe UI");
                var c = System.Globalization.CultureInfo.CurrentCulture;
                Func<string, double, FormattedText> text = (t, size) => new FormattedText(t, c, FlowDirection.LeftToRight, f, size, Brushes.Black);
                d.DrawText(text("Пример документа, страница " + page, 28), new Point(90, 90));
                for (int i = 0; i < 24; i++)
                    d.DrawText(text("Строка " + (i + 1) + ". Проверочный текст для просмотра, обрезки и выравнивания.", 15), new Point(90, 160 + i * 28));
                d.DrawRectangle(new SolidColorBrush(Color.FromRgb(30, 120, 190)), null, new Rect(90, 880, 180, 90));
                d.DrawRectangle(new SolidColorBrush(Color.FromRgb(200, 60, 50)), null, new Rect(290, 880, 180, 90));
            }
            var b = new RenderTargetBitmap((int)(8.27 * dpi), (int)(11.69 * dpi), dpi, dpi, PixelFormats.Pbgra32);
            b.Render(v);
            b.Freeze();
            return b;
        }
    }

    public class MainWindow
    {
        static readonly string[] Formats = { "PDF", "JPG", "PNG", "TIFF", "BMP" };
        static readonly string[] PaperNames = { "Вся область", "A4", "A5", "Letter", "Legal", "Фото 10×15 см" };
        static readonly double[,] PaperSizes = { { 0, 0 }, { 8.27, 11.69 }, { 5.83, 8.27 }, { 8.5, 11 }, { 8.5, 14 }, { 3.94, 5.91 } };
        static readonly int[] Dpis = { 75, 100, 150, 200, 300, 400, 600 };
        static readonly string[] SourceNames = { "Стекло", "Автоподатчик", "Автоподатчик, две стороны" };
        static readonly string[] ModeNames = { "Цветной", "Серый", "Чёрно-белый" };
        static readonly string[] EngineNames = { "Windows: быстро, языки системы", "Tesseract: казахский, русский, английский" };
        static readonly string[] PageModeNames = { "Цветная", "Оттенки серого", "Чёрно-белая" };

        public readonly Window Window;
        readonly Config config;
        readonly string temp;
        readonly EsclBackend escl = new EsclBackend();
        readonly List<IScanBackend> backends = new List<IScanBackend>();
        readonly ObservableCollection<ScanPage> pages = new ObservableCollection<ScanPage>();
        readonly DispatcherTimer redraw = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        BitmapSource preview;      // предпросмотр, по нему выбирают область сканирования
        double previewDpi;
        Rect selection = Rect.Empty; // доли изображения 0..1
        Point dragStart;
        double zoom = 1;
        bool busy, loading, light, warn;
        readonly DispatcherTimer spin = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(130) };
        DateTime started;
        int frame;
        ScanSettings active;
        readonly DispatcherTimer live = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
        WriteableBitmap liveImage;
        Size sheet;                // размер показанного листа; важны только пропорции
        string task = "";

        T F<T>(string name) where T : class { return (T)Window.FindName(name); }
        ComboBox Scanner { get { return F<ComboBox>("ScannerBox"); } }
        ListBox PagesList { get { return F<ListBox>("PagesBox"); } }
        ScanPage Page { get { return preview == null ? PagesList.SelectedItem as ScanPage : null; } }
        string Format { get { return Formats[F<ComboBox>("FormatBox").SelectedIndex]; } }
        void On(string name, Action a) { F<Button>(name).Click += delegate { a(); }; }
        bool Checked(string name) { return F<CheckBox>(name).IsChecked == true; }
        void Status(string text) { F<TextBlock>("StatusText").Text = text; if (!busy) Mark("●", "Muted"); }
        void Mark(string glyph, string brush)
        {
            F<TextBlock>("StatusText").SetResourceReference(TextBlock.ForegroundProperty, brush == "Bad" ? "Bad" : "Text");
            var t = F<TextBlock>("Spark");
            t.Text = glyph;
            t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        }

        public MainWindow(Config config, string tempFolder, bool demo)
        {
            this.config = config;
            temp = tempFolder;
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("MainWindow.xaml"))
                Window = (Window)XamlReader.Load(s);
            if (demo) backends.Add(new DemoBackend());
            else { backends.Add(new WiaBackend()); backends.Add(new TwainBackend()); backends.Add(escl); }

            loading = true;
            L.Code = config.Get("lang", System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "kk" ? "kk" : "ru") == "kk" ? "kk" : "ru";
            Collect(Window);
            Translate();
            // До версии 1.4 список разрешений начинался со 100 dpi: сохранённые номера сдвигаются на один.
            bool oldDpi = config.Get("dpilist", "") == "" && config.Get("dpi", "") != "";
            Fill("SourceBox", SourceNames, config.GetInt("source", 0));
            Fill("ModeBox", ModeNames, config.GetInt("mode", 0));
            Ocr.Kind = config.Get("ocrengine", "windows") == "tesseract" && Tess.Installed ? "tesseract" : "windows";
            Fill("OcrEngineBox", EngineNames, Ocr.Kind == "tesseract" ? 1 : 0);
            Fill("PageModeBox", PageModeNames, 0);
            Fill("DpiBox", Dpis.Select(d => d + " dpi").ToArray(), config.GetInt("dpi", 4) + (oldDpi ? 1 : 0));
            Fill("PaperBox", PaperNames, config.GetInt("paper", 1));
            Fill("FormatBox", Formats, config.GetInt("format", 0));
            F<Slider>("QualitySlider").Value = config.GetInt("quality", 85);
            F<CheckBox>("SeparateBox").IsChecked = config.Get("separate", "0") == "1";
            F<CheckBox>("AutoSaveBox").IsChecked = config.Get("autosave", "0") == "1";
            foreach (var p in Flags) F<CheckBox>(p.Value).IsChecked = config.Get(p.Key, "0") == "1";
            foreach (string p in config.Get("profiles", "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] v = p.Split('|');
                int n;
                if (oldDpi && v.Length > 1 && int.TryParse(v[1], out n)) v[1] = (n + 1).ToString();
                profiles.Add(string.Join("|", v));
            }
            F<TextBox>("NameBox").Text = config.Get("name", "Скан {дата} {номер}");
            F<TextBox>("FolderBox").Text = config.Get("folder",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Сканы"));
            foreach (string a in config.Get("network", "").Split('|')) if (a.Length > 0) escl.Manual.Add(a);
            loading = false;

            PagesList.ItemsSource = pages;
            pages.CollectionChanged += delegate { for (int i = 0; i < pages.Count; i++) pages[i].Number = i + 1; };
            PagesList.SelectionChanged += delegate { if (PagesList.SelectedItem != null) preview = null; PageChanged(); };
            redraw.Tick += delegate { redraw.Stop(); Draw(); if (Page != null) Page.Thumb = Page.Display(140); };
            On("RefreshButton", Refresh);
            On("AddIpButton", delegate
            {
                var p = F<StackPanel>("IpPanel");
                p.Visibility = p.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
                F<TextBox>("IpBox").Focus();
            });
            On("IpOkButton", AddNetworkScanner);
            On("PreviewButton", delegate { StartScan(true, false); });
            On("ScanButton", delegate { if (MayReplace()) StartScan(false, false); });
            On("ScanMoreButton", delegate { StartScan(false, true); });
            On("CancelButton", delegate { if (active != null) active.Cancelled = true; F<UIElement>("CancelButton").IsEnabled = false; task = L.T("Останавливаю…"); });
            On("LeftButton", delegate { Edit(r => r.Rotate90(false)); });
            On("RightButton", delegate { Edit(r => r.Rotate90(true)); });
            On("MirrorButton", delegate { Edit(r => r.Mirror()); });
            On("DeskewButton", delegate { Edit(r => r.Deskew(r.FindSkew())); });
            On("AutoCropButton", delegate { Edit(r => r.AutoCrop()); });
            On("CropButton", delegate
            {
                Rect s = selection;
                if (!s.IsEmpty) Edit(r => r.Crop((int)(s.X * r.W), (int)(s.Y * r.H), (int)(s.Width * r.W), (int)(s.Height * r.H)));
            });
            On("ResetButton", ResetPage);
            On("UpButton", delegate { MovePage(-1); });
            On("DownButton", delegate { MovePage(1); });
            On("DeleteButton", DeletePage);
            On("ImportButton", Import);
            On("ApplyAllButton", ApplyToAll);
            On("LangButton", SwitchLanguage);
            On("TextButton", CopyText);
            On("SendButton", delegate { Save(pages.ToList(), Send); });
            F<ComboBox>("OcrEngineBox").SelectionChanged += delegate { if (!loading && !applying) EngineChanged(); };
            On("ProfileSaveButton", delegate
            {
                var p = F<StackPanel>("ProfilePanel");
                p.Visibility = p.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
                F<TextBox>("ProfileNameBox").Focus();
            });
            On("ProfileOkButton", SaveProfile);
            On("ProfileDeleteButton", DeleteProfile);
            F<ComboBox>("ProfileBox").SelectionChanged += delegate { if (!applying) ProfileChanged(true); };
            foreach (string n in ProfileBoxes) F<ComboBox>(n).SelectionChanged += delegate { OwnSettings(); };
            foreach (string n in ProfileChecks) F<CheckBox>(n).Click += delegate { OwnSettings(); };
            F<Slider>("QualitySlider").ValueChanged += delegate { OwnSettings(); };
            FillProfiles(0);
            On("FolderButton", ChooseFolder);
            On("SaveButton", delegate { Save(pages.ToList()); });
            On("OpenFolderButton", OpenFolder);
            foreach (string n in new[] { "BrightnessSlider", "ContrastSlider" }) F<Slider>(n).ValueChanged += delegate { AdjustChanged(); };
            foreach (string n in new[] { "LevelsBox", "InvertBox", "CleanPageBox" }) F<CheckBox>(n).Click += delegate { AdjustChanged(); };
            F<Slider>("QualitySlider").ValueChanged += delegate { SaveOptionsChanged(); };
            F<ComboBox>("FormatBox").SelectionChanged += delegate { SaveOptionsChanged(); };
            F<TextBox>("NameBox").TextChanged += delegate { SaveOptionsChanged(); };
            Scanner.SelectionChanged += delegate { ShowSources(); UpdateState(); };
            F<ComboBox>("PageModeBox").SelectionChanged += delegate { AdjustChanged(); };
            SetupViewer();
            Window.PreviewKeyDown += Keys;
            Window.Closing += Closing;
            spin.Tick += delegate { Spin(); };
            live.Tick += delegate { ShowLive(); };
            light = config.Get("theme", "dark") == "light";
            ApplyTheme();
            On("ThemeButton", delegate { light = !light; ApplyTheme(); });
            Window.SourceInitialized += delegate { RoundCorners(); };
            On("MinButton", delegate { Window.WindowState = WindowState.Minimized; });
            On("MaxButton", delegate { Window.WindowState = Window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized; });
            On("CloseButton", delegate { Window.Close(); });
            Window.StateChanged += delegate { F<Grid>("Root").Margin = new Thickness(Window.WindowState == WindowState.Maximized ? 7 : 0); };
            glow = new UpdateGlow(F<Border>("UpdateBox"), F<Canvas>("UpdateCanvas"));
            On("UpdateButton", InstallUpdate);
            F<TextBlock>("VersionText").Text = "v" + Program.Version;
            SaveOptionsChanged();
            UpdateState();
        }

        void Fill(string name, string[] items, int selected)
        {
            var b = F<ComboBox>(name);
            b.ItemsSource = items.Select(L.T).ToArray();
            b.SelectedIndex = Math.Max(0, Math.Min(items.Length - 1, selected));
        }

        // ---------- язык ----------

        readonly List<Tuple<DependencyObject, DependencyProperty, string>> texts = new List<Tuple<DependencyObject, DependencyProperty, string>>();

        /// <summary>Запоминает надписи разметки, у которых есть перевод.</summary>
        void Collect(DependencyObject o)
        {
            var e = o as FrameworkElement;
            if (e != null)
            {
                Note(e, FrameworkElement.ToolTipProperty);
                Note(e, System.Windows.Automation.AutomationProperties.NameProperty);
                if (e is TextBlock) Note(e, TextBlock.TextProperty);
                else if (e is HeaderedContentControl) Note(e, HeaderedContentControl.HeaderProperty);
                else if (e is ContentControl) Note(e, ContentControl.ContentProperty);
            }
            foreach (object c in LogicalTreeHelper.GetChildren(o))
                if (c is DependencyObject) Collect((DependencyObject)c);
        }

        void Note(DependencyObject o, DependencyProperty p)
        {
            var s = o.GetValue(p) as string;
            if (s != null && L.Has(s)) texts.Add(Tuple.Create(o, p, s));
        }

        void Translate()
        {
            foreach (var t in texts) t.Item1.SetValue(t.Item2, L.T(t.Item3));
            F<Button>("LangButton").Content = L.Code == "kk" ? "Русский" : "Қазақша";
        }

        void SwitchLanguage()
        {
            L.Code = L.Code == "kk" ? "ru" : "kk";
            Translate();
            bool wasLoading = loading;
            loading = applying = true;
            Fill("SourceBox", SourceNames, F<ComboBox>("SourceBox").SelectedIndex);
            Fill("ModeBox", ModeNames, F<ComboBox>("ModeBox").SelectedIndex);
            Fill("PageModeBox", PageModeNames, F<ComboBox>("PageModeBox").SelectedIndex);
            Fill("PaperBox", PaperNames, F<ComboBox>("PaperBox").SelectedIndex);
            Fill("OcrEngineBox", EngineNames, F<ComboBox>("OcrEngineBox").SelectedIndex);
            loading = wasLoading;
            applying = false;
            FillProfiles(F<ComboBox>("ProfileBox").SelectedIndex);
            ApplyTheme();
            SaveOptionsChanged();
            UpdateState();
            AdjustLabels(new Adjust { Brightness = (int)F<Slider>("BrightnessSlider").Value, Contrast = (int)F<Slider>("ContrastSlider").Value });
            Status(L.T("Язык интерфейса: русский"));
        }

        // ---------- оформление ----------

        static readonly string[] BrushKeys = { "Bg", "Side", "Card", "CardHover", "Input", "Line", "Text", "Muted", "Accent", "AccentSoft", "OnAccent", "Good", "Bad" };
        static readonly string[] Dark = { "#1F1E1D", "#181716", "#272624", "#2D2C2A", "#181716", "#3A3936", "#ECE9E1", "#9C9A92", "#D97757", "#2E2521", "#1F1E1D", "#8DBF8B", "#F07F6D" };
        static readonly string[] Light = { "#FAF9F5", "#F0EEE6", "#FFFFFF", "#E9E6DB", "#FFFFFF", "#D5D1C4", "#1F1E1D", "#62615A", "#B3522F", "#F8E9E1", "#FFFFFF", "#4B7A35", "#B3261E" };

        void ApplyTheme()
        {
            for (int i = 0; i < BrushKeys.Length; i++)
            {
                var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString((light ? Light : Dark)[i]));
                b.Freeze();
                Window.Resources[BrushKeys[i]] = b;
            }
            F<Button>("ThemeButton").Content = light ? L.T("Тёмная") : L.T("Светлая");
        }

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        /// <summary>Скруглённые углы окна в Windows 11; старые системы просто вернут код ошибки.</summary>
        void RoundCorners()
        {
            int round = 2;
            try { DwmSetWindowAttribute(new WindowInteropHelper(Window).Handle, 33, ref round, 4); }
            catch (DllNotFoundException) { }
        }

        // ---------- ход сканирования ----------

        /// <summary>Показывает пришедшие строки и ведёт световую линейку по листу.</summary>
        void ShowLive()
        {
            if (active == null) return;
            var beam = F<Grid>("Beam");
            double seconds = (DateTime.Now - started).TotalSeconds, height = F<Grid>("Sheet").Height, at;
            bool data = active.Live.HasData;
            if (data)
            {
                var image = active.Live.Show(liveImage);
                if (image != liveImage)
                {
                    liveImage = image;
                    F<Image>("Picture").Source = image;
                    sheet = new Size(image.PixelWidth, image.PixelHeight);
                    Fit();
                }
                at = active.Live.Edge;
            }
            else at = SystemParameters.ClientAreaAnimation ? (1 - Math.Cos(seconds * 1.6)) / 2 : 0; // сканер готовится
            bool back = !data && Math.Sin(seconds * 1.6) < 0;
            F<Border>("BeamGlow").Opacity = back ? 0 : 1;
            if (!double.IsNaN(height)) Canvas.SetTop(beam, at * height - beam.Height);
            F<TextBlock>("StatusText").Text = task + (data ? "  " + (int)(at * 100) + "%" : "") + "  ·  " + (int)seconds + L.T(" с");
        }

        /// <summary>«Сканировать» начинает новый документ; несохранённое без спроса не убираем.</summary>
        bool MayReplace()
        {
            int unsaved = pages.Count(p => !p.Saved);
            return busy || unsaved == 0 || MessageBox.Show(Window, L.T("Начать новый документ? Несохранённые страницы (") + unsaved
                + L.T(") будут удалены.\n\nЧтобы добавить страницу к ним, нажмите «Нет», затем «Сканировать +»."), "Scan Tool",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
        }

        static void DeleteFiles(ScanPage p)
        {
            File.Delete(p.Current);
            if (p.Original != p.Current) File.Delete(p.Original);
        }

        /// <summary>Выбор «Откуда» нужен только сканерам с автоподатчиком.</summary>
        void ShowSources()
        {
            var s = Scanner.SelectedItem as ScannerInfo;
            F<UIElement>("SourcePanel").Visibility = s != null && s.Sources != 1 ? Visibility.Visible : Visibility.Collapsed;
        }

        PaperSource Source { get { return F<UIElement>("SourcePanel").Visibility == Visibility.Visible ? (PaperSource)F<ComboBox>("SourceBox").SelectedIndex : PaperSource.Flatbed; } }
        // ---------- обновление ----------

        UpdateGlow glow;
        UpdateInfo update;
        bool updating;

        /// <summary>В фоне спрашивает у GitHub последний релиз; о новой версии сообщает рамка в меню.</summary>
        public void CheckForUpdate()
        {
            if (config.Get("updates", "1") == "0") return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                UpdateInfo u = null;
                for (int i = 0; i < 3; i++)
                    try { u = Updater.Check(); break; }
                    catch (Exception) { Thread.Sleep(30000); } // нет сети или релизов: не отвлекаем, пробуем позже
                if (u != null) Window.Dispatcher.BeginInvoke(new Action(delegate { ShowUpdate(u); }));
            });
        }

        public void ShowUpdate(UpdateInfo u)
        {
            update = u;
            UpdateNote(L.T("Доступна версия ") + u.Version, L.T("Обновить"));
        }

        void UpdateNote(string text, string button)
        {
            F<TextBlock>("UpdateText").Text = text;
            F<Button>("UpdateButton").Content = button;
            F<UIElement>("UpdateButton").Visibility = button == null ? Visibility.Collapsed : Visibility.Visible;
            F<UIElement>("UpdateHost").Visibility = Visibility.Visible;
        }

        void InstallUpdate()
        {
            if (update == null || busy) return;
            if (pages.Any(p => !p.Saved))
            {
                UpdateNote(L.T("Сначала сохраните страницы: обновление перезапустит программу."), L.T("Обновить до ") + update.Version);
                return;
            }
            UpdateInfo u = update;
            updating = true;
            UpdateNote(L.T("Загрузка обновления… 0%"), null);
            glow.Start(light);
            Run(L.T("Обновляю программу…"), delegate
            {
                Updater.Apply(u, delegate(int p)
                {
                    Window.Dispatcher.BeginInvoke(new Action(delegate { if (updating) UpdateNote(L.T("Загрузка обновления… ") + p + "%", null); }));
                });
            }, delegate(Exception e)
            {
                updating = false;
                glow.Stop();
                if (e != null)
                {
                    UpdateNote(L.T("Не удалось обновить: ") + e.Message, L.T("Повторить"));
                    Status(L.T("Обновление не установлено"));
                    return;
                }
                UpdateNote(L.T("Перезапуск…"), null);
                Status(L.T("Обновлено до версии ") + u.Version);
                Window.Dispatcher.BeginInvoke(new Action(delegate
                {
                    Window.Close(); // сохраняет настройки до запуска новой версии
                    try { Updater.StartNew(); } catch (Exception) { }
                }));
            });
        }

        void Spin()
        {
            const string frames = "·✢✶✻✽✻✶✢";
            if (SystemParameters.ClientAreaAnimation) frame = (frame + 1) % frames.Length; else frame = 4;
            Mark(frames[frame].ToString(), "Accent");
        }

        // ---------- фоновые операции ----------

        void Run(string message, Action work, Action<Exception> done)
        {
            if (busy) return;
            busy = true;
            warn = false;
            started = DateTime.Now;
            Status(message);
            Spin();
            spin.Start();
            UpdateState();
            var t = new Thread(delegate()
            {
                Exception error = null;
                try { work(); }
                catch (Exception e) { error = e; }
                Window.Dispatcher.BeginInvoke(new Action(delegate
                {
                    busy = false;
                    spin.Stop();
                    done(error);
                    if (!busy) Mark("●", error != null || warn ? "Bad" : "Good");
                    UpdateState();
                }));
            });
            t.SetApartmentState(ApartmentState.STA); // требование WIA и TWAIN
            t.IsBackground = true;
            t.Start();
        }

        static string Explain(Exception e)
        {
            if (e is ScanException) return e.Message;
            if (e is OutOfMemoryException || e is OverflowException) return L.T("Не хватило памяти. Уменьшите разрешение или число страниц.");
            if (e is UnauthorizedAccessException) return L.T("Нет доступа к папке или файлу. Выберите другую папку.");
            return L.T("Не получилось: ") + e.Message;
        }

        public void Refresh()
        {
            var found = new List<ScannerInfo>();
            var problems = new List<string>();
            List<string> noDriver = null;
            Run(L.T("Ищу сканеры…"), delegate
            {
                foreach (var b in backends)
                    try { found.AddRange(b.List()); }
                    catch (Exception e) { problems.Add(Explain(e)); }
                found = ScannerInfo.Merge(found);
                noDriver = DriverCheck.DevicesWithoutDriver();
            }, delegate(Exception error)
            {
                string last = config.Get("scanner", "");
                Scanner.ItemsSource = found;
                Scanner.SelectedItem = found.FirstOrDefault(s => s.Id == last || s.Spare != null && s.Spare.Id == last) ?? found.FirstOrDefault();
                warn = problems.Count > 0 || found.Count == 0;
                string driver = noDriver == null || noDriver.Count == 0 ? "" :
                    L.T("Подключено, но без драйвера: ") + string.Join(", ", noDriver.Distinct().ToArray())
                    + L.T(". Установите драйвер сканера с сайта производителя и нажмите «Обновить».");
                F<TextBlock>("NoticeTitle").Text = found.Count == 0 ? L.T("Сканер не найден") : L.T("Не хватает драйвера");
                F<TextBlock>("NoticeText").Text = driver.Length > 0 ? driver : L.T("Включите сканер, подключите кабель или сеть и нажмите «Обновить».");
                F<UIElement>("NoticeBox").Visibility = found.Count == 0 || driver.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                Status(problems.Count > 0 ? string.Join(" ", problems.ToArray())
                    : found.Count > 0 ? L.T("Найдено сканеров: ") + found.Count : L.T("Сканеры не найдены"));
            });
        }

        void AddNetworkScanner()
        {
            string url = EsclBackend.NormalizeAddress(F<TextBox>("IpBox").Text);
            if (url == null) { Status(L.T("Введите адрес, например 192.168.1.20")); return; }
            Run(L.T("Проверяю ") + url, delegate { EsclBackend.Model(url); }, delegate(Exception e)
            {
                if (e != null) { Status(L.T("По этому адресу нет сканера с поддержкой eSCL (AirScan).")); return; }
                if (!escl.Manual.Contains(url)) escl.Manual.Add(url);
                config.Set("scanner", url);
                F<StackPanel>("IpPanel").Visibility = Visibility.Collapsed;
                Window.Dispatcher.BeginInvoke(new Action(Refresh));
            });
        }

        public void StartScan(bool isPreview, bool append)
        {
            var scanner = Scanner.SelectedItem as ScannerInfo;
            if (scanner == null || busy) return;
            int paper = F<ComboBox>("PaperBox").SelectedIndex;
            var mode = (ColorMode)F<ComboBox>("ModeBox").SelectedIndex;
            var s = new ScanSettings
            {
                Dpi = isPreview ? 100 : Dpis[F<ComboBox>("DpiBox").SelectedIndex],
                Mode = mode,
                Source = isPreview ? PaperSource.Flatbed : Source
            };
            sheet = new Size(8.5, 11.69);
            if (!isPreview)
            {
                s.Width = PaperSizes[paper, 0];
                s.Height = PaperSizes[paper, 1];
                if (preview != null && !selection.IsEmpty)
                {
                    double w = preview.PixelWidth / previewDpi, h = preview.PixelHeight / previewDpi;
                    s.X = selection.X * w; s.Y = selection.Y * h;
                    s.Width = selection.Width * w; s.Height = selection.Height * h;
                }
                if (s.Width > 0) sheet = new Size(s.Width, s.Height);
            }
            active = s;
            liveImage = null;
            selection = Rect.Empty;
            zoom = 1;
            task = isPreview ? L.T("Делаю предпросмотр…") : L.T("Сканирую…");
            F<Image>("Picture").Source = null;
            foreach (string n in new[] { "Sheet", "Beam" }) F<UIElement>(n).Visibility = Visibility.Visible;
            F<UIElement>("CancelButton").IsEnabled = true;
            var adjust = new Adjust { Mode = mode, Clean = Checked("CleanBox") };
            bool deskew = Checked("DeskewBox"), crop = Checked("CropBox"), blank = Checked("BlankBox") && s.Source != PaperSource.Flatbed;
            int skipped = 0;
            var added = new List<ScanPage>();
            BitmapSource shown = null;
            Run(task, delegate
            {
                scanner.Scan(s, delegate(BitmapSource image)
                {
                    if (isPreview) { shown = image; return; }
                    if (deskew || crop || blank)
                    {
                        Raw r = Raw.From(image), before = r;
                        if (blank && r.IsBlank()) { skipped++; return; }
                        if (deskew) r = r.Deskew(r.FindSkew());
                        if (crop) r = r.AutoCrop();
                        if (!ReferenceEquals(r, before)) image = r.ToBitmap();
                    }
                    var p = ScanPage.Create(image, temp, adjust.Clone());
                    p.Thumb = p.Display(140);
                    bool first = added.Count == 0;
                    added.Add(p);
                    Window.Dispatcher.Invoke(new Action(delegate
                    {
                        if (first && !append)
                        {
                            foreach (var old in pages) DeleteFiles(old);
                            pages.Clear();
                        }
                        preview = null;
                        pages.Add(p);
                        PagesList.SelectedItem = p;
                        PagesList.ScrollIntoView(p);
                        task = L.T("Отсканировано страниц: ") + added.Count + L.T(". Жду следующую…");
                    }));
                });
            }, delegate(Exception e)
            {
                live.Stop();
                active = null;
                liveImage = null;
                F<UIElement>("Beam").Visibility = Visibility.Collapsed;
                config.Set("scanner", scanner.Id);
                if (shown != null)
                {
                    PagesList.SelectedItem = null;
                    preview = shown;
                    previewDpi = shown.DpiX;
                }
                PageChanged();
                if (e != null) { Status(Explain(e)); return; }
                if (shown != null) Status(L.T("Предпросмотр готов"));
                else if (added.Count == 0) Status(skipped > 0 ? L.T("Все страницы пустые, ничего не добавлено") : L.T("Сканирование остановлено"));
                else if (Checked("AutoSaveBox")) { var list = added; Window.Dispatcher.BeginInvoke(new Action(delegate { Save(list); })); }
                else Status(L.T("Готово. Отсканировано страниц: ") + added.Count + (skipped > 0 ? L.T(", пустых пропущено: ") + skipped : ""));
            });
            Fit();
            ShowLive();
            live.Start();
        }
        // ---------- страницы ----------

        void Edit(Func<Raw, Raw> change)
        {
            ScanPage p = Page;
            if (p == null) return;
            p.Saved = false;
            Run(L.T("Обрабатываю…"), delegate
            {
                Raw r = Raw.From(Files.Load(p.Current));
                r.Dpi = p.Dpi;
                Raw n = change(r);
                if (!ReferenceEquals(n, r)) p.Store(n.ToBitmap(), temp);
                p.Thumb = p.Display(140);
            }, delegate(Exception e) { Status(e == null ? L.T("Готово") : Explain(e)); PageChanged(); });
        }

        void ResetPage()
        {
            ScanPage p = Page;
            if (p == null) return;
            p.Adjust = new Adjust();
            p.Saved = false;
            Run(L.T("Возвращаю исходное изображение…"), delegate
            {
                if (p.Current != p.Original)
                {
                    BitmapSource b = Files.Load(p.Original);
                    string old = p.Current;
                    p.Current = p.Original;
                    p.Dpi = b.DpiX;
                    p.Proxy = Files.Jpeg(Files.Scale(b, 2000), 90);
                    File.Delete(old);
                }
                p.Thumb = p.Display(140);
            }, delegate(Exception e) { Status(e == null ? L.T("Исходное изображение возвращено") : Explain(e)); PageChanged(); });
        }

        void MovePage(int delta)
        {
            int i = PagesList.SelectedIndex, n = i + delta;
            if (busy || i < 0 || n < 0 || n >= pages.Count) return;
            pages.Move(i, n);
            UpdateState();
        }

        void DeletePage()
        {
            ScanPage p = Page;
            if (p == null || busy) return;
            int i = pages.IndexOf(p);
            pages.Remove(p);
            DeleteFiles(p);
            PagesList.SelectedIndex = Math.Min(i, pages.Count - 1);
            PageChanged();
            Status(L.T("Страница удалена из списка"));
        }

        void Import()
        {
            var d = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Filter = L.T("Изображения|*.jpg;*.jpeg;*.png;*.tif;*.tiff;*.bmp;*.gif") };
            if (d.ShowDialog(Window) == true) ImportFiles(d.FileNames);
        }

        public void ImportFiles(string[] files)
        {
            var added = new List<ScanPage>();
            Run(L.T("Открываю изображения…"), delegate
            {
                foreach (string f in files)
                    using (var s = File.OpenRead(f))
                        foreach (var frame in BitmapDecoder.Create(s, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames)
                        {
                            var p = ScanPage.Create(frame, temp, new Adjust());
                            p.Thumb = p.Display(140);
                            added.Add(p);
                        }
            }, delegate(Exception e)
            {
                foreach (var p in added) pages.Add(p);
                if (added.Count > 0) { preview = null; PagesList.SelectedItem = added[0]; }
                Status(e == null ? L.T("Добавлено страниц: ") + added.Count : Explain(e));
            });
        }

        void AdjustChanged()
        {
            if (loading || Page == null) return;
            Adjust a = Page.Adjust;
            Page.Saved = false;
            a.Mode = (ColorMode)F<ComboBox>("PageModeBox").SelectedIndex;
            a.Brightness = (int)F<Slider>("BrightnessSlider").Value;
            a.Contrast = (int)F<Slider>("ContrastSlider").Value;
            a.AutoLevels = Checked("LevelsBox");
            a.Invert = Checked("InvertBox");
            a.Clean = Checked("CleanPageBox");
            AdjustLabels(a);
            redraw.Start();
        }

        void AdjustLabels(Adjust a)
        {
            F<TextBlock>("BrightnessLabel").Text = L.T("Яркость: ") + a.Brightness;
            F<TextBlock>("ContrastLabel").Text = L.T("Контраст: ") + a.Contrast;
        }

        void ApplyToAll()
        {
            if (Page == null) return;
            Adjust a = Page.Adjust;
            var list = pages.ToList();
            foreach (var p in list) { p.Adjust = a.Clone(); p.Saved = false; }
            Run(L.T("Применяю ко всем страницам…"), delegate { foreach (var p in list) p.Thumb = p.Display(140); },
                delegate(Exception e) { Status(e == null ? L.T("Настройки применены ко всем страницам") : Explain(e)); });
        }

        void PageChanged()
        {
            selection = Rect.Empty;
            zoom = 1;
            if (Page != null)
            {
                Adjust a = Page.Adjust;
                loading = true;
                F<Slider>("BrightnessSlider").Value = a.Brightness;
                F<Slider>("ContrastSlider").Value = a.Contrast;
                F<CheckBox>("LevelsBox").IsChecked = a.AutoLevels;
                F<CheckBox>("InvertBox").IsChecked = a.Invert;
                F<CheckBox>("CleanPageBox").IsChecked = a.Clean;
                F<ComboBox>("PageModeBox").SelectedIndex = (int)a.Mode;
                AdjustLabels(a);
                loading = false;
            }
            Draw();
            UpdateState();
        }

        // ---------- просмотр ----------

        void Draw()
        {
            if (active != null && active.Live.HasData) return; // на экране идущий скан
            var image = preview ?? (Page == null ? null : Page.Display(2000));
            F<Image>("Picture").Source = image;
            if (image != null) sheet = new Size(image.PixelWidth, image.PixelHeight);
            F<Grid>("Sheet").Visibility = image == null && active == null ? Visibility.Collapsed : Visibility.Visible;
            Fit();
        }

        void Fit()
        {
            var v = F<ScrollViewer>("Viewer");
            if (sheet.Width <= 0 || v.ActualWidth < 20 || v.ActualHeight < 20) return;
            double k = Math.Min((v.ActualWidth - 4) / sheet.Width, (v.ActualHeight - 4) / sheet.Height) * zoom;
            var grid = F<Grid>("Sheet");
            grid.Width = Math.Max(1, sheet.Width * k);
            grid.Height = Math.Max(1, sheet.Height * k);
            var r = F<System.Windows.Shapes.Rectangle>("Selection");
            r.Visibility = selection.IsEmpty ? Visibility.Collapsed : Visibility.Visible;
            if (selection.IsEmpty) return;
            Canvas.SetLeft(r, selection.X * grid.Width);
            Canvas.SetTop(r, selection.Y * grid.Height);
            r.Width = selection.Width * grid.Width;
            r.Height = selection.Height * grid.Height;
        }

        void SetupViewer()
        {
            var sheet = F<Grid>("Sheet");
            var v = F<ScrollViewer>("Viewer");
            v.SizeChanged += delegate { Fit(); };
            v.PreviewMouseWheel += delegate(object o, MouseWheelEventArgs e)
            {
                if (Keyboard.Modifiers != ModifierKeys.Control) return;
                zoom = Math.Max(1, Math.Min(6, zoom * (e.Delta > 0 ? 1.2 : 1 / 1.2)));
                Fit();
                e.Handled = true;
            };
            sheet.MouseLeftButtonDown += delegate(object o, MouseButtonEventArgs e)
            {
                if (busy) return;
                dragStart = e.GetPosition(sheet);
                selection = Rect.Empty;
                sheet.CaptureMouse();
                Fit();
            };
            sheet.MouseMove += delegate(object o, MouseEventArgs e)
            {
                if (!sheet.IsMouseCaptured) return;
                Point p = e.GetPosition(sheet);
                double x = Math.Max(0, Math.Min(sheet.ActualWidth, p.X)), y = Math.Max(0, Math.Min(sheet.ActualHeight, p.Y));
                selection = new Rect(new Point(dragStart.X / sheet.ActualWidth, dragStart.Y / sheet.ActualHeight),
                                     new Point(x / sheet.ActualWidth, y / sheet.ActualHeight));
                Fit();
            };
            sheet.MouseLeftButtonUp += delegate
            {
                sheet.ReleaseMouseCapture();
                if (!selection.IsEmpty && (selection.Width < 0.01 || selection.Height < 0.01)) selection = Rect.Empty;
                Fit();
                UpdateState();
            };
        }

        void UpdateState()
        {
            bool page = Page != null, scanner = Scanner.SelectedItem != null;
            Action<string, bool> enable = (n, on) => F<UIElement>(n).IsEnabled = on && !busy;
            foreach (string n in new[] { "LeftButton", "RightButton", "MirrorButton", "DeskewButton", "AutoCropButton", "ResetButton", "DeleteButton", "TextButton", "AdjustPanel" })
                enable(n, page);
            enable("CropButton", page && !selection.IsEmpty);
            enable("UpButton", page && PagesList.SelectedIndex > 0);
            enable("DownButton", page && PagesList.SelectedIndex < pages.Count - 1);
            foreach (string n in new[] { "PreviewButton", "ScanButton" }) enable(n, scanner);
            enable("ScanMoreButton", scanner && pages.Count > 0);
            foreach (string n in new[] { "SaveButton", "SendButton" }) enable(n, pages.Count > 0);
            foreach (string n in new[] { "ImportButton", "UpdateButton", "OptionsPanel" }) enable(n, true);
            PagesList.IsEnabled = !busy;
            bool scanning = active != null, look = preview != null;
            F<UIElement>("ActionPanel").Visibility = scanning ? Visibility.Hidden : Visibility.Visible;
            F<UIElement>("CancelButton").Visibility = scanning ? Visibility.Visible : Visibility.Collapsed;
            F<UIElement>("EmptyPanel").Visibility = !scanning && !look && !page ? Visibility.Visible : Visibility.Collapsed;
            F<UIElement>("Tools").Visibility = page && !scanning ? Visibility.Visible : Visibility.Collapsed;
            F<TextBlock>("ViewHint").Text = scanning || !look ? "" : selection.IsEmpty
                ? L.T("Предпросмотр. Выделите мышью нужную область или сканируйте лист целиком.") : L.T("Будет отсканирована выделенная область.");
            PagesList.Visibility = pages.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        }

        void Keys(object sender, KeyEventArgs e)
        {
            bool ctrl = Keyboard.Modifiers == ModifierKeys.Control;
            if (ctrl && e.Key == Key.S) { if (pages.Count > 0) Save(pages.ToList()); e.Handled = true; }
            else if (ctrl && e.Key == Key.O) { if (!busy) Import(); e.Handled = true; }
            else if (e.Key == Key.F5) { Refresh(); e.Handled = true; }
            else if (e.Key == Key.Delete && !(e.OriginalSource is TextBox)) { DeletePage(); e.Handled = true; }
        }

        // ---------- профили, текст, почта ----------

        static readonly Dictionary<string, string> Flags = new Dictionary<string, string>
            { { "ocr", "OcrBox" }, { "deskew", "DeskewBox" }, { "crop", "CropBox" }, { "blank", "BlankBox" }, { "clean", "CleanBox" } };
        // название | разрешение | размер | цвет | формат | качество | отдельно | текст | наклон | поля | пустые | фон
        static readonly string[] BuiltIn =
        {
            "Документ|4|1|1|0|75|0|1|1|0|1|1", "Цветной документ|4|1|0|0|80|0|1|1|0|1|0",
            "Чёрно-белый текст|4|1|2|0|85|0|1|1|0|1|0", "Фото|6|0|0|1|92|0|0|0|1|0|0"
        };
        static readonly string[] ProfileBoxes = { "DpiBox", "PaperBox", "ModeBox", "FormatBox" };
        static readonly string[] ProfileChecks = { "SeparateBox", "OcrBox", "DeskewBox", "CropBox", "BlankBox", "CleanBox" };
        readonly List<string> profiles = new List<string>(); // свои
        bool applying;

        void FillProfiles(int select)
        {
            var names = new List<string> { L.T("Свои настройки") };
            foreach (string p in BuiltIn.Concat(profiles)) names.Add(L.T(p.Split('|')[0]));
            applying = true;
            F<ComboBox>("ProfileBox").ItemsSource = names;
            F<ComboBox>("ProfileBox").SelectedIndex = select;
            applying = false;
            ProfileChanged(false);
        }

        void ProfileChanged(bool apply)
        {
            int i = F<ComboBox>("ProfileBox").SelectedIndex;
            F<UIElement>("ProfileDeleteButton").Visibility = i > BuiltIn.Length ? Visibility.Visible : Visibility.Collapsed;
            if (!apply || i <= 0) return;
            string[] v = BuiltIn.Concat(profiles).ElementAt(i - 1).Split('|');
            if (v.Length < 12) return;
            applying = true;
            int n;
            for (int k = 0; k < 4; k++)
            {
                var box = F<ComboBox>(ProfileBoxes[k]);
                if (int.TryParse(v[1 + k], out n) && n >= 0 && n < box.Items.Count) box.SelectedIndex = n;
            }
            if (int.TryParse(v[5], out n)) F<Slider>("QualitySlider").Value = n;
            for (int k = 0; k < 6; k++) F<CheckBox>(ProfileChecks[k]).IsChecked = v[6 + k] == "1";
            applying = false;
            SaveOptionsChanged();
            Status(L.T("Профиль «") + L.T(v[0]) + L.T("» применён"));
        }

        /// <summary>Настройку поменяли вручную: это уже не выбранный профиль.</summary>
        void OwnSettings()
        {
            if (applying || loading || F<ComboBox>("ProfileBox").SelectedIndex <= 0) return;
            applying = true;
            F<ComboBox>("ProfileBox").SelectedIndex = 0;
            applying = false;
            ProfileChanged(false);
        }

        void SaveProfile()
        {
            string name = F<TextBox>("ProfileNameBox").Text.Replace("|", " ").Replace(";", " ").Trim();
            if (name.Length == 0) { Status(L.T("Введите название профиля")); return; }
            var v = new List<string> { name };
            foreach (string b in ProfileBoxes) v.Add(F<ComboBox>(b).SelectedIndex.ToString());
            v.Add(((int)F<Slider>("QualitySlider").Value).ToString());
            foreach (string b in ProfileChecks) v.Add(Checked(b) ? "1" : "0");
            profiles.RemoveAll(p => p.Split('|')[0] == name);
            profiles.Add(string.Join("|", v.ToArray()));
            F<TextBox>("ProfileNameBox").Text = "";
            F<UIElement>("ProfilePanel").Visibility = Visibility.Collapsed;
            FillProfiles(BuiltIn.Length + profiles.Count);
            Status(L.T("Профиль «") + name + L.T("» сохранён"));
        }

        void DeleteProfile()
        {
            int i = F<ComboBox>("ProfileBox").SelectedIndex - 1 - BuiltIn.Length;
            if (i < 0 || i >= profiles.Count) return;
            profiles.RemoveAt(i);
            FillProfiles(0);
            Status(L.T("Профиль удалён"));
        }

        void SetEngine(string engine)
        {
            Ocr.Kind = engine;
            applying = true;
            F<ComboBox>("OcrEngineBox").SelectedIndex = engine == "tesseract" ? 1 : 0;
            applying = false;
            SaveOptionsChanged();
        }

        /// <summary>Tesseract при первом выборе скачивается; без согласия или при сбое остаётся распознавание Windows.</summary>
        void EngineChanged()
        {
            if (F<ComboBox>("OcrEngineBox").SelectedIndex != 1)
            {
                SetEngine("windows");
                Status(Ocr.WindowsAvailable ? L.T("Распознавание: Windows") : L.T("В этой Windows нет встроенного распознавания. Выберите Tesseract."));
                return;
            }
            const string done = "Tesseract установлен: распознаются казахский, русский и английский";
            if (Tess.Installed) { SetEngine("tesseract"); Status(L.T(done)); return; }
            if (busy || MessageBox.Show(Window, L.T("Tesseract распознаёт казахский, русский и английский текст, но работает медленнее.\n\nНужно один раз скачать около 21 МБ с nuget.org и github.com. Скачать?"),
                "Scan Tool", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) { SetEngine("windows"); return; }
            Run(L.T("Загружаю Tesseract… ") + "0%", delegate
            {
                int shown = -1;
                Tess.Install(delegate(int p)
                {
                    if (p == shown) return;
                    shown = p;
                    Window.Dispatcher.BeginInvoke(new Action(delegate { if (busy) F<TextBlock>("StatusText").Text = L.T("Загружаю Tesseract… ") + p + "%"; }));
                });
            }, delegate(Exception e)
            {
                SetEngine(e == null ? "tesseract" : "windows");
                Status(e == null ? L.T(done) : L.T("Не удалось загрузить Tesseract: ") + e.Message);
            });
        }

        void CopyText()
        {
            ScanPage p = Page;
            if (p == null) return;
            List<OcrLine> lines = null;
            Run(L.T("Распознаю текст…"), delegate { lines = Ocr.Read(p.Render().ToBitmap()); }, delegate(Exception e)
            {
                if (e != null) { Status(Explain(e)); return; }
                string text = string.Join("\r\n", lines.Select(l => l.Text).ToArray());
                if (text.Trim().Length == 0) { Status(L.T("Текст на странице не найден")); return; }
                try
                {
                    Clipboard.SetText(text);
                    Status(L.T("Текст скопирован в буфер обмена, строк: ") + lines.Count);
                }
                catch (System.Runtime.InteropServices.ExternalException) { Status(L.T("Буфер обмена занят. Нажмите «Текст» ещё раз.")); }
            });
        }

        /// <summary>Открывает письмо с сохранёнными файлами; адресата и отправку выбирает человек.</summary>
        void Send(List<string> files)
        {
            Status(L.T("Файл сохранён. Открываю письмо в почтовой программе…"));
            var t = new Thread(delegate()
            {
                bool ok;
                try { ok = Mail.Compose(files); }
                catch (Exception) { ok = false; }
                Window.Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (ok) { Status(L.T("Письмо с вложением передано почтовой программе: ") + files[0]); return; }
                    Status(L.T("Почтовая программа не открыла письмо. Файл сохранён, показываю его в папке."));
                    try { Process.Start("explorer.exe", "/select,\"" + files[0] + "\""); }
                    catch (Exception) { }
                }));
            });
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Start();
        }

        // ---------- сохранение ----------

        void SaveOptionsChanged()
        {
            string f = Format;
            int q = (int)F<Slider>("QualitySlider").Value;
            F<Button>("SaveButton").Content = string.Format(L.T("Сохранить {0}"), f);
            F<TextBlock>("QualityLabel").Text = L.T("Качество: ") + q;
            F<UIElement>("QualityPanel").Visibility = f == "PDF" || f == "JPG" ? Visibility.Visible : Visibility.Collapsed;
            F<UIElement>("SeparateBox").Visibility = f == "PDF" || f == "TIFF" ? Visibility.Visible : Visibility.Collapsed;
            F<UIElement>("OcrBox").Visibility = f == "PDF" && Ocr.Available ? Visibility.Visible : Visibility.Collapsed;
            F<UIElement>("TextButton").Visibility = Ocr.Available ? Visibility.Visible : Visibility.Collapsed;
            F<TextBlock>("NameHint").Text = L.T("Получится: ") + Naming.Expand(F<TextBox>("NameBox").Text, DateTime.Now, L.T("Сканер"), 1)
                + Extension(f) + L.T("\nПодстановки: {дата} {время} {номер} {сканер}");
        }

        static string Extension(string format) { return format == "TIFF" ? ".tif" : "." + format.ToLowerInvariant(); }

        public static List<string> SavePages(List<ScanPage> list, string folder, string template, string format, bool separate, int quality, string scanner, bool ocr = false)
        {
            Directory.CreateDirectory(folder);
            var saved = new List<string>();
            DateTime now = DateTime.Now;
            bool multi = format == "PDF" || format == "TIFF";
            int size = multi && !separate ? list.Count : 1;
            for (int start = 0; start < list.Count; start += size)
            {
                int first = start;
                string path = Naming.FreePath(folder, template, Extension(format), now, scanner);
                Func<int, Raw> render = i => list[first + i].Render();
                Func<int, ColorMode> mode = i => list[first + i].Adjust.Mode;
                if (format == "PDF") Files.SavePdf(path, size, render, mode, quality, ocr ? new Func<Raw, List<OcrLine>>(r => Ocr.Read(r.ToBitmap())) : null);
                else if (format == "TIFF") Files.SaveTiff(path, size, render, mode);
                else Files.SaveOne(path, format, render(0), mode(0), quality);
                saved.Add(path);
            }
            return saved;
        }

        void Save(List<ScanPage> list, Action<List<string>> then = null)
        {
            if (busy || list.Count == 0) return;
            string folder = F<TextBox>("FolderBox").Text, template = F<TextBox>("NameBox").Text, format = Format;
            bool separate = Checked("SeparateBox");
            int quality = (int)F<Slider>("QualitySlider").Value;
            var info = Scanner.SelectedItem as ScannerInfo;
            List<string> saved = null;
            bool ocr = format == "PDF" && Checked("OcrBox") && Ocr.Available;
            Run(ocr ? L.T("Распознаю текст и сохраняю…") : L.T("Сохраняю…"), delegate { saved = SavePages(list, folder, template, format, separate, quality, info == null ? "" : info.Name, ocr); },
                delegate(Exception e)
                {
                    Status(e != null ? Explain(e) : saved.Count == 1 ? L.T("Сохранено: ") + saved[0] : L.T("Сохранено файлов: ") + saved.Count + L.T(" в ") + folder);
                    if (e == null) foreach (var p in list) p.Saved = true;
                    if (e == null && then != null) then(saved);
                });
        }

        void ChooseFolder()
        {
            using (var d = new System.Windows.Forms.FolderBrowserDialog { Description = L.T("Куда сохранять сканы"), SelectedPath = F<TextBox>("FolderBox").Text })
                if (d.ShowDialog() == System.Windows.Forms.DialogResult.OK) F<TextBox>("FolderBox").Text = d.SelectedPath;
        }

        void OpenFolder()
        {
            try
            {
                string folder = F<TextBox>("FolderBox").Text;
                Directory.CreateDirectory(folder);
                Process.Start("explorer.exe", "\"" + folder + "\"");
            }
            catch (Exception e) { Status(Explain(e)); }
        }

        void Closing(object sender, CancelEventArgs e)
        {
            if (updating)
            {
                e.Cancel = true;
                Status(L.T("Подождите: программа обновляется."));
                return;
            }
            if (active != null)
            {
                e.Cancel = true;
                Status(L.T("Дождитесь окончания сканирования или нажмите «Остановить»."));
                return;
            }
            int unsaved = pages.Count(p => !p.Saved);
            if (unsaved > 0 && MessageBox.Show(Window, L.T("Не сохранено страниц: ") + unsaved + L.T(". Закрыть программу без сохранения?"), "Scan Tool",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) { e.Cancel = true; return; }
            foreach (var p in new Dictionary<string, string> { { "source", "SourceBox" }, { "mode", "ModeBox" }, { "dpi", "DpiBox" }, { "paper", "PaperBox" }, { "format", "FormatBox" } })
                config.Set(p.Key, F<ComboBox>(p.Value).SelectedIndex);
            config.Set("quality", (int)F<Slider>("QualitySlider").Value);
            config.Set("separate", Checked("SeparateBox") ? "1" : "0");
            config.Set("autosave", Checked("AutoSaveBox") ? "1" : "0");
            foreach (var p in Flags) config.Set(p.Key, Checked(p.Value) ? "1" : "0");
            config.Set("profiles", string.Join(";", profiles.ToArray()));
            config.Set("theme", light ? "light" : "dark");
            config.Set("lang", L.Code);
            config.Set("ocrengine", Ocr.Kind);
            Tess.Reset();
            config.Set("dpilist", "2");
            config.Set("name", F<TextBox>("NameBox").Text);
            config.Set("folder", F<TextBox>("FolderBox").Text);
            config.Set("network", string.Join("|", escl.Manual.ToArray()));
            config.Save();
        }
    }

    public static class Program
    {
        public static readonly string Version = Assembly.GetExecutingAssembly().GetName().Version.ToString(3);

        [STAThread]
        public static void Main(string[] args)
        {
            string temp = Path.Combine(Path.GetTempPath(), "ScanTool-" + Process.GetCurrentProcess().Id + "-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            Directory.CreateDirectory(temp);
            try
            {
                string data = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                string settings = Path.Combine(data, "ScanTool", "settings.txt"), former = Path.Combine(data, "LegkoScan", "settings.txt");
                if (!File.Exists(settings) && File.Exists(former)) // программа раньше называлась «ЛегкоСкан»
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(settings));
                    File.Copy(former, settings);
                }
                Updater.CleanupOld();
                var config = new Config(settings);
                var app = new Application();
                var main = new MainWindow(config, temp, args.Contains("--demo"));
                app.DispatcherUnhandledException += delegate(object o, DispatcherUnhandledExceptionEventArgs e)
                {
                    MessageBox.Show(L.T("Неожиданная ошибка: ") + e.Exception.Message, "Scan Tool", MessageBoxButton.OK, MessageBoxImage.Error);
                    e.Handled = true;
                };
                main.Window.Loaded += delegate { main.Refresh(); if (!args.Contains("--demo")) main.CheckForUpdate(); };
                app.Run(main.Window);
            }
            finally
            {
                try { Directory.Delete(temp, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
    }
}
