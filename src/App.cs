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
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

[assembly: AssemblyTitle("Scan Tool")]
[assembly: AssemblyProduct("Scan Tool")]
[assembly: AssemblyVersion("1.1.0.0")]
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
            return new List<ScannerInfo> { new ScannerInfo { Id = "demo", Name = "Демо-сканер", Kind = "без устройства", Backend = this } };
        }

        public void Scan(ScannerInfo scanner, ScanSettings s, Action<BitmapSource> onPage)
        {
            int pages = s.Source == PaperSource.Flatbed ? 1 : 3;
            for (int i = 1; i <= pages && !s.Cancelled; i++) onPage(Draw(s.Dpi, i));
        }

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
        static readonly int[] Dpis = { 100, 150, 200, 300, 400, 600 };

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
        int frame, scanned;
        ScanSettings active;

        T F<T>(string name) where T : class { return (T)Window.FindName(name); }
        ListBox Scanner { get { return F<ListBox>("ScannerBox"); } }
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
            Fill("SourceBox", new[] { "Стекло", "Автоподатчик", "Автоподатчик, две стороны" }, config.GetInt("source", 0));
            Fill("ModeBox", new[] { "Цветное", "Оттенки серого", "Чёрно-белое" }, config.GetInt("mode", 0));
            Fill("PageModeBox", new[] { "Цветная", "Оттенки серого", "Чёрно-белая" }, 0);
            Fill("DpiBox", Dpis.Select(d => d + " точек на дюйм").ToArray(), config.GetInt("dpi", 3));
            Fill("PaperBox", PaperNames, config.GetInt("paper", 1));
            Fill("FormatBox", Formats, config.GetInt("format", 0));
            F<Slider>("QualitySlider").Value = config.GetInt("quality", 85);
            F<CheckBox>("SeparateBox").IsChecked = config.Get("separate", "0") == "1";
            F<CheckBox>("AutoSaveBox").IsChecked = config.Get("autosave", "0") == "1";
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
            On("PreviewButton", delegate { StartScan(true); });
            On("ScanButton", delegate { StartScan(false); });
            On("CancelButton", delegate { if (active != null) active.Cancelled = true; F<UIElement>("CancelButton").IsEnabled = false; Status("Останавливаю после текущей страницы…"); });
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
            On("ImportButton2", Import);
            On("ApplyAllButton", ApplyToAll);
            On("FolderButton", ChooseFolder);
            On("SaveButton", delegate { Save(pages.ToList()); });
            On("OpenFolderButton", OpenFolder);
            foreach (string n in new[] { "BrightnessSlider", "ContrastSlider" }) F<Slider>(n).ValueChanged += delegate { AdjustChanged(); };
            foreach (string n in new[] { "LevelsBox", "InvertBox" }) F<CheckBox>(n).Click += delegate { AdjustChanged(); };
            F<Slider>("QualitySlider").ValueChanged += delegate { SaveOptionsChanged(); };
            F<ComboBox>("FormatBox").SelectionChanged += delegate { SaveOptionsChanged(); };
            F<TextBox>("NameBox").TextChanged += delegate { SaveOptionsChanged(); };
            Scanner.SelectionChanged += delegate { UpdateState(); };
            F<ComboBox>("PageModeBox").SelectionChanged += delegate { AdjustChanged(); };
            SetupViewer();
            Window.PreviewKeyDown += Keys;
            Window.Closing += Closing;
            spin.Tick += delegate { Spin(); };
            light = config.Get("theme", "dark") == "light";
            ApplyTheme();
            On("ThemeButton", delegate { light = !light; ApplyTheme(); });
            Window.SourceInitialized += delegate { RoundCorners(); };
            On("MinButton", delegate { Window.WindowState = WindowState.Minimized; });
            On("MaxButton", delegate { Window.WindowState = Window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized; });
            On("CloseButton", delegate { Window.Close(); });
            Window.StateChanged += delegate { F<Grid>("Root").Margin = new Thickness(Window.WindowState == WindowState.Maximized ? 7 : 0); };
            foreach (string n in new[] { "Scan", "Pages", "Save" })
            {
                string panel = n;
                F<RadioButton>("Nav" + n).Checked += delegate { ShowPanel(panel); };
            }
            On("QuickSaveButton", delegate { Save(pages.ToList()); });
            On("ScanMoreButton", delegate { StartScan(false); });
            On("ScanAreaButton", delegate { StartScan(false); });
            On("PreviewBackButton", delegate
            {
                preview = null;
                PagesList.SelectedIndex = pages.Count - 1;
                PageChanged();
                Go("Scan");
            });
            glow = new UpdateGlow(F<Border>("UpdateBox"), F<Canvas>("UpdateCanvas"));
            On("UpdateButton", InstallUpdate);
            F<TextBlock>("VersionText").Text = "v" + Program.Version;            SaveOptionsChanged();
            UpdateState();
        }

        void Fill(string name, string[] items, int selected)
        {
            var b = F<ComboBox>(name);
            b.ItemsSource = items;
            b.SelectedIndex = Math.Max(0, Math.Min(items.Length - 1, selected));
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
            F<Button>("ThemeButton").Content = light ? "Тёмная" : "Светлая";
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

        // ---------- страницы окна ----------

        string panel = "Scan";

        public void ShowPanel(string name)
        {
            panel = name;
            foreach (string n in new[] { "Scan", "Run", "Pages", "Save" })
                F<UIElement>(n + "Panel").Visibility = n == name ? Visibility.Visible : Visibility.Collapsed;
            if (name == "Pages") Window.Dispatcher.BeginInvoke(new Action(Fit), DispatcherPriority.Loaded);
        }

        /// <summary>Открывает страницу и отмечает её в меню.</summary>
        public void Go(string name)
        {
            F<RadioButton>("Nav" + name).IsChecked = true;
            ShowPanel(name);
        }

        void ShowRun(ScannerInfo scanner, ScanSettings s, bool isPreview)
        {
            F<TextBlock>("RunTitle").Text = isPreview ? "Предпросмотр" : "Сканирование";
            F<TextBlock>("RunSource").Text = scanner.Name;
            F<TextBlock>("RunSourceSub").Text = scanner.Kind;
            F<TextBlock>("RunTarget").Text = isPreview ? "Предпросмотр" : "Страница " + (pages.Count + 1);
            F<TextBlock>("RunTargetSub").Text = s.Dpi + " dpi";
            F<UIElement>("CancelButton").IsEnabled = true;
            ShowPanel("Run");
            Window.Dispatcher.BeginInvoke(new Action(BuildFlow), DispatcherPriority.Loaded);
        }

        /// <summary>Пиксели летят от сканера к странице, как блоки в Disk Duplicator.</summary>
        void BuildFlow()
        {
            var flow = F<Canvas>("Flow");
            flow.Children.Clear();
            double w = flow.ActualWidth, mid = 38;
            if (active == null || w < 20) return;
            for (double x = 6; x < w; x += 12)
            {
                var dot = new System.Windows.Shapes.Ellipse { Width = 2, Height = 2 };
                dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Muted");
                dot.Opacity = 0.5;
                Canvas.SetLeft(dot, x);
                Canvas.SetTop(dot, mid - 1);
                flow.Children.Add(dot);
            }
            if (!SystemParameters.ClientAreaAnimation) return;
            var r = new Random(7);
            for (int i = 0; i < 9; i++)
            {
                double size = r.Next(7, 13);
                var move = new TranslateTransform(-20, 0);
                var bit = new Border { Width = size, Height = size, CornerRadius = new CornerRadius(3), Opacity = r.Next(3) == 0 ? 0.5 : 1, RenderTransform = move };
                bit.SetResourceReference(Border.BackgroundProperty, "Accent");
                Canvas.SetTop(bit, mid - size / 2 + r.Next(-14, 15));
                flow.Children.Add(bit);
                var a = new DoubleAnimation(-20, w + 8, TimeSpan.FromSeconds(1.9 + r.NextDouble() * 1.3))
                    { BeginTime = TimeSpan.FromSeconds(i * 0.28), RepeatBehavior = RepeatBehavior.Forever };
                Timeline.SetDesiredFrameRate(a, 30);
                move.BeginAnimation(TranslateTransform.XProperty, a);
            }
        }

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
                UpdateInfo u;
                try { u = Updater.Check(); }
                catch (Exception) { return; } // нет сети или релизов: не отвлекаем
                if (u != null) Window.Dispatcher.BeginInvoke(new Action(delegate { ShowUpdate(u); }));
            });
        }

        public void ShowUpdate(UpdateInfo u)
        {
            update = u;
            UpdateNote("Доступна версия " + u.Version, "Обновить");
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
                UpdateNote("Сначала сохраните страницы: обновление перезапустит программу.", "Обновить до " + update.Version);
                return;
            }
            UpdateInfo u = update;
            updating = true;
            UpdateNote("Загрузка обновления… 0%", null);
            glow.Start(light);
            Run("Обновляю программу…", delegate
            {
                Updater.Apply(u, delegate(int p)
                {
                    Window.Dispatcher.BeginInvoke(new Action(delegate { if (updating) UpdateNote("Загрузка обновления… " + p + "%", null); }));
                });
            }, delegate(Exception e)
            {
                updating = false;
                glow.Stop();
                if (e != null)
                {
                    UpdateNote("Не удалось обновить: " + e.Message, "Повторить");
                    Status("Обновление не установлено");
                    return;
                }
                UpdateNote("Перезапуск…", null);
                Status("Обновлено до версии " + u.Version);
                Window.Dispatcher.BeginInvoke(new Action(delegate
                {
                    Window.Close(); // сохраняет настройки до запуска новой версии
                    try { Updater.StartNew(); } catch (Exception) { }
                }));
            });
        }

        void Spin()
        {
            const string frames = "·✢✳✶✻✽✻✶✳✢";
            if (SystemParameters.ClientAreaAnimation) frame = (frame + 1) % frames.Length; else frame = 4;
            Mark(frames[frame].ToString(), "Accent");
            int s = (int)(DateTime.Now - started).TotalSeconds;
            F<TextBlock>("RunLine").Text = s + " с" + (scanned > 0 ? "  ·  страниц: " + scanned : "");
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
            if (e is OutOfMemoryException || e is OverflowException) return "Не хватило памяти. Уменьшите разрешение или число страниц.";
            if (e is UnauthorizedAccessException) return "Нет доступа к папке или файлу. Выберите другую папку.";
            return "Не получилось: " + e.Message;
        }

        public void Refresh()
        {
            var found = new List<ScannerInfo>();
            var problems = new List<string>();
            List<string> noDriver = null;
            Run("Ищу сканеры…", delegate
            {
                foreach (var b in backends)
                    try { found.AddRange(b.List()); }
                    catch (Exception e) { problems.Add(Explain(e)); }
                noDriver = DriverCheck.DevicesWithoutDriver();
            }, delegate(Exception error)
            {
                string last = config.Get("scanner", "");
                Scanner.ItemsSource = found;
                Scanner.SelectedItem = found.FirstOrDefault(s => s.Id == last) ?? found.FirstOrDefault();
                warn = problems.Count > 0 || found.Count == 0;
                string driver = noDriver == null || noDriver.Count == 0 ? "" :
                    "Подключено, но без драйвера: " + string.Join(", ", noDriver.Distinct().ToArray())
                    + ". Установите драйвер сканера с сайта производителя и нажмите «Обновить».";
                F<TextBlock>("NoticeTitle").Text = found.Count == 0 ? "Сканер не найден" : "Не хватает драйвера";
                F<TextBlock>("NoticeText").Text = driver.Length > 0 ? driver : "Включите сканер, подключите кабель или сеть и нажмите «Обновить».";
                F<UIElement>("NoticeBox").Visibility = found.Count == 0 || driver.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                Status(problems.Count > 0 ? string.Join(" ", problems.ToArray())
                    : found.Count > 0 ? "Найдено сканеров: " + found.Count : "Сканеры не найдены");
            });
        }

        void AddNetworkScanner()
        {
            string url = EsclBackend.NormalizeAddress(F<TextBox>("IpBox").Text);
            if (url == null) { Status("Введите адрес, например 192.168.1.20"); return; }
            Run("Проверяю " + url, delegate { EsclBackend.Model(url); }, delegate(Exception e)
            {
                if (e != null) { Status("По этому адресу нет сканера с поддержкой eSCL (AirScan)."); return; }
                if (!escl.Manual.Contains(url)) escl.Manual.Add(url);
                config.Set("scanner", url);
                F<StackPanel>("IpPanel").Visibility = Visibility.Collapsed;
                Window.Dispatcher.BeginInvoke(new Action(Refresh));
            });
        }

        public void StartScan(bool isPreview)
        {
            var scanner = Scanner.SelectedItem as ScannerInfo;
            if (scanner == null || busy) return;
            int paper = F<ComboBox>("PaperBox").SelectedIndex;
            var mode = (ColorMode)F<ComboBox>("ModeBox").SelectedIndex;
            var s = new ScanSettings
            {
                Dpi = isPreview ? 100 : Dpis[F<ComboBox>("DpiBox").SelectedIndex],
                Mode = mode,
                Source = isPreview ? PaperSource.Flatbed : (PaperSource)F<ComboBox>("SourceBox").SelectedIndex,
                ShowDriverUi = !isPreview && Checked("DriverUiBox"),
                Owner = new WindowInteropHelper(Window).Handle
            };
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
            }
            active = s;
            scanned = 0;
            ShowRun(scanner, s, isPreview);
            // С окном драйвера цвет выбирают в нём, поэтому результат не меняем.
            var adjust = new Adjust { Mode = s.ShowDriverUi ? ColorMode.Color : mode };
            var added = new List<ScanPage>();
            BitmapSource shown = null;
            Run(isPreview ? "Делаю предпросмотр…" : "Сканирую…", delegate
            {
                scanner.Backend.Scan(scanner, s, delegate(BitmapSource image)
                {
                    if (isPreview) { shown = image; return; }
                    var p = ScanPage.Create(image, temp, adjust.Clone());
                    p.Thumb = p.Display(140);
                    added.Add(p);
                    Window.Dispatcher.BeginInvoke(new Action(delegate
                    {
                        preview = null;
                        pages.Add(p);
                        PagesList.SelectedItem = p;
                        PagesList.ScrollIntoView(p);
                        scanned++;
                        F<TextBlock>("RunTarget").Text = "Страница " + (pages.Count + 1);
                        Status("Отсканировано страниц: " + added.Count);
                    }));
                });
            }, delegate(Exception e)
            {
                active = null;
                F<Canvas>("Flow").Children.Clear();
                Go(shown != null || pages.Count > 0 && (added.Count > 0 || e == null) ? "Pages" : "Scan");
                config.Set("scanner", scanner.Id);
                if (shown != null)
                {
                    PagesList.SelectedItem = null;
                    preview = shown;
                    previewDpi = shown.DpiX;
                    PageChanged();
                    Status("Выделите мышью нужную область или сразу нажмите «Сканировать».");
                }
                if (e != null) { Status(Explain(e)); return; }
                if (isPreview) return;
                if (added.Count == 0) Status("Сканирование отменено.");
                else if (Checked("AutoSaveBox")) { var list = added; Window.Dispatcher.BeginInvoke(new Action(delegate { Save(list); })); }
                else Status("Готово. Отсканировано страниц: " + added.Count);
            });
        }

        // ---------- страницы ----------

        void Edit(Func<Raw, Raw> change)
        {
            ScanPage p = Page;
            if (p == null) return;
            p.Saved = false;
            Run("Обрабатываю…", delegate
            {
                Raw r = Raw.From(Files.Load(p.Current));
                r.Dpi = p.Dpi;
                Raw n = change(r);
                if (!ReferenceEquals(n, r)) p.Store(n.ToBitmap(), temp);
                p.Thumb = p.Display(140);
            }, delegate(Exception e) { Status(e == null ? "Готово" : Explain(e)); PageChanged(); });
        }

        void ResetPage()
        {
            ScanPage p = Page;
            if (p == null) return;
            p.Adjust = new Adjust();
            p.Saved = false;
            Run("Возвращаю исходное изображение…", delegate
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
            }, delegate(Exception e) { Status(e == null ? "Исходное изображение возвращено" : Explain(e)); PageChanged(); });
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
            File.Delete(p.Current);
            if (p.Original != p.Current) File.Delete(p.Original);
            PagesList.SelectedIndex = Math.Min(i, pages.Count - 1);
            PageChanged();
            Status("Страница удалена из списка");
        }

        void Import()
        {
            var d = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Filter = "Изображения|*.jpg;*.jpeg;*.png;*.tif;*.tiff;*.bmp;*.gif" };
            if (d.ShowDialog(Window) == true) ImportFiles(d.FileNames);
        }

        public void ImportFiles(string[] files)
        {
            var added = new List<ScanPage>();
            Run("Открываю изображения…", delegate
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
                if (added.Count > 0) { PagesList.SelectedItem = added[0]; Go("Pages"); }
                Status(e == null ? "Добавлено страниц: " + added.Count : Explain(e));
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
            AdjustLabels(a);
            redraw.Start();
        }

        void AdjustLabels(Adjust a)
        {
            F<TextBlock>("BrightnessLabel").Text = "Яркость: " + a.Brightness;
            F<TextBlock>("ContrastLabel").Text = "Контраст: " + a.Contrast;
        }

        void ApplyToAll()
        {
            if (Page == null) return;
            Adjust a = Page.Adjust;
            var list = pages.ToList();
            foreach (var p in list) { p.Adjust = a.Clone(); p.Saved = false; }
            Run("Применяю ко всем страницам…", delegate { foreach (var p in list) p.Thumb = p.Display(140); },
                delegate(Exception e) { Status(e == null ? "Настройки применены ко всем страницам" : Explain(e)); });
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
            var image = preview ?? (Page == null ? null : Page.Display(2000));
            F<Image>("Picture").Source = image;
            F<Grid>("Sheet").Visibility = image == null ? Visibility.Collapsed : Visibility.Visible;
            Fit();
        }

        void Fit()
        {
            var image = F<Image>("Picture").Source as BitmapSource;
            var v = F<ScrollViewer>("Viewer");
            if (image == null || v.ActualWidth < 20 || v.ActualHeight < 20) return;
            double k = Math.Min((v.ActualWidth - 4) / image.PixelWidth, (v.ActualHeight - 4) / image.PixelHeight) * zoom;
            var sheet = F<Grid>("Sheet");
            sheet.Width = Math.Max(1, image.PixelWidth * k);
            sheet.Height = Math.Max(1, image.PixelHeight * k);
            var r = F<System.Windows.Shapes.Rectangle>("Selection");
            r.Visibility = selection.IsEmpty ? Visibility.Collapsed : Visibility.Visible;
            if (selection.IsEmpty) return;
            Canvas.SetLeft(r, selection.X * sheet.Width);
            Canvas.SetTop(r, selection.Y * sheet.Height);
            r.Width = selection.Width * sheet.Width;
            r.Height = selection.Height * sheet.Height;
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
            foreach (string n in new[] { "LeftButton", "RightButton", "MirrorButton", "DeskewButton", "AutoCropButton", "ResetButton", "DeleteButton", "AdjustPanel" })
                enable(n, page);
            enable("CropButton", page && !selection.IsEmpty);
            enable("UpButton", page && PagesList.SelectedIndex > 0);
            enable("DownButton", page && PagesList.SelectedIndex < pages.Count - 1);
            foreach (string n in new[] { "PreviewButton", "ScanButton", "ScanMoreButton", "ScanAreaButton" }) enable(n, scanner);
            foreach (string n in new[] { "SaveButton", "QuickSaveButton" }) enable(n, pages.Count > 0);
            foreach (string n in new[] { "RefreshButton", "AddIpButton", "IpOkButton", "ImportButton", "ImportButton2", "PreviewBackButton", "UpdateButton" }) enable(n, true);
            PagesList.IsEnabled = !busy;
            bool empty = pages.Count == 0 && preview == null;
            foreach (string n in new[] { "NavScan", "NavSave" }) F<UIElement>(n).IsEnabled = active == null;
            F<UIElement>("NavPages").IsEnabled = active == null && !empty;
            if (empty && panel == "Pages") Go("Scan");
            bool look = preview != null;
            F<TextBlock>("PagesTitle").Text = look ? "Предпросмотр" : "Страницы";
            F<Button>("ScanAreaButton").Content = selection.IsEmpty ? "Сканировать" : "Сканировать область";
            foreach (string n in new[] { "PreviewHint", "PreviewActions" }) F<UIElement>(n).Visibility = look ? Visibility.Visible : Visibility.Collapsed;
            foreach (string n in new[] { "Tools", "PageActions", "AdjustScroll" }) F<UIElement>(n).Visibility = look ? Visibility.Collapsed : Visibility.Visible;
            PagesList.Visibility = look || pages.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            F<TextBlock>("SaveSubtitle").Text = pages.Count == 0 ? "Пока нет страниц. Отсканируйте документ или откройте изображения."
                : "Страниц к сохранению: " + pages.Count + ". Готовые файлы не перезаписываются.";
        }

        void Keys(object sender, KeyEventArgs e)
        {
            bool ctrl = Keyboard.Modifiers == ModifierKeys.Control;
            if (ctrl && e.Key == Key.S) { if (pages.Count > 0) Save(pages.ToList()); e.Handled = true; }
            else if (ctrl && e.Key == Key.O) { if (!busy) Import(); e.Handled = true; }
            else if (e.Key == Key.F5) { Refresh(); e.Handled = true; }
            else if (e.Key == Key.Delete && !(e.OriginalSource is TextBox)) { DeletePage(); e.Handled = true; }
        }

        // ---------- сохранение ----------

        void SaveOptionsChanged()
        {
            string f = Format;
            int q = (int)F<Slider>("QualitySlider").Value;
            F<Button>("QuickSaveButton").Content = "Сохранить " + f;
            F<TextBlock>("QualityLabel").Text = "Качество: " + q;
            F<UIElement>("QualityPanel").Visibility = f == "PDF" || f == "JPG" ? Visibility.Visible : Visibility.Collapsed;
            F<UIElement>("SeparateBox").Visibility = f == "PDF" || f == "TIFF" ? Visibility.Visible : Visibility.Collapsed;
            F<TextBlock>("NameHint").Text = "Получится: " + Naming.Expand(F<TextBox>("NameBox").Text, DateTime.Now, "Сканер", 1)
                + Extension(f) + "\nМожно вставить {дата}, {время}, {номер}, {сканер}";
        }

        static string Extension(string format) { return format == "TIFF" ? ".tif" : "." + format.ToLowerInvariant(); }

        public static List<string> SavePages(List<ScanPage> list, string folder, string template, string format, bool separate, int quality, string scanner)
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
                if (format == "PDF") Files.SavePdf(path, size, render, mode, quality);
                else if (format == "TIFF") Files.SaveTiff(path, size, render, mode);
                else Files.SaveOne(path, format, render(0), mode(0), quality);
                saved.Add(path);
            }
            return saved;
        }

        void Save(List<ScanPage> list)
        {
            if (busy || list.Count == 0) return;
            string folder = F<TextBox>("FolderBox").Text, template = F<TextBox>("NameBox").Text, format = Format;
            bool separate = Checked("SeparateBox");
            int quality = (int)F<Slider>("QualitySlider").Value;
            var info = Scanner.SelectedItem as ScannerInfo;
            List<string> saved = null;
            Run("Сохраняю…", delegate { saved = SavePages(list, folder, template, format, separate, quality, info == null ? "" : info.Name); },
                delegate(Exception e)
                {
                    Status(e != null ? Explain(e) : saved.Count == 1 ? "Сохранено: " + saved[0] : "Сохранено файлов: " + saved.Count + " в " + folder);
                    if (e == null) foreach (var p in list) p.Saved = true;
                });
        }

        void ChooseFolder()
        {
            using (var d = new System.Windows.Forms.FolderBrowserDialog { Description = "Куда сохранять сканы", SelectedPath = F<TextBox>("FolderBox").Text })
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
                Status("Подождите: программа обновляется.");
                return;
            }
            if (active != null)
            {
                e.Cancel = true;
                Status("Дождитесь окончания сканирования или нажмите «Остановить».");
                return;
            }
            int unsaved = pages.Count(p => !p.Saved);
            if (unsaved > 0 && MessageBox.Show(Window, "Не сохранено страниц: " + unsaved + ". Закрыть программу без сохранения?", "Scan Tool",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) { e.Cancel = true; return; }
            foreach (var p in new Dictionary<string, string> { { "source", "SourceBox" }, { "mode", "ModeBox" }, { "dpi", "DpiBox" }, { "paper", "PaperBox" }, { "format", "FormatBox" } })
                config.Set(p.Key, F<ComboBox>(p.Value).SelectedIndex);
            config.Set("quality", (int)F<Slider>("QualitySlider").Value);
            config.Set("separate", Checked("SeparateBox") ? "1" : "0");
            config.Set("autosave", Checked("AutoSaveBox") ? "1" : "0");
            config.Set("theme", light ? "light" : "dark");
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
                    MessageBox.Show("Неожиданная ошибка: " + e.Exception.Message, "Scan Tool", MessageBoxButton.OK, MessageBoxImage.Error);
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
