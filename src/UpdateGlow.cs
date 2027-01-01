using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace ScanTool
{
    /// <summary>
    /// Пока обновление скачивается, рамка становится оранжевой, а по её краю скользит звёздочка. Взято из Disk Duplicator.
    /// </summary>
    sealed class UpdateGlow
    {
        readonly Border box;
        readonly Canvas canvas;
        readonly Path star;
        readonly Ellipse halo;
        readonly MatrixTransform starMove = new MatrixTransform(), haloMove = new MatrixTransform();
        bool on;

        static readonly Color Orange = Color.FromRgb(0xF5, 0x9E, 0x0B), Amber = Color.FromRgb(0xFF, 0xC8, 0x57);

        public UpdateGlow(Border box, Canvas canvas)
        {
            this.box = box;
            this.canvas = canvas;
            star = new Path
            {
                Data = Geometry.Parse("M0,-7 L1.9,-2.4 L6.7,-2.2 L3,0.9 L4.2,5.7 L0,3 L-4.2,5.7 L-3,0.9 L-6.7,-2.2 L-1.9,-2.4 Z"),
                Fill = new SolidColorBrush(Color.FromRgb(0xFF, 0xE0, 0x8A)),
                Stroke = new SolidColorBrush(Orange),
                StrokeThickness = 0.8,
                RenderTransform = starMove
            };
            var g = new RadialGradientBrush();
            g.GradientStops.Add(new GradientStop(Color.FromArgb(0xB0, 0xFF, 0xC8, 0x57), 0));
            g.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 0xF5, 0x9E, 0x0B), 1));
            halo = new Ellipse { Width = 22, Height = 22, Margin = new Thickness(-11, -11, 0, 0), Fill = g, RenderTransform = haloMove };
            canvas.Children.Add(halo);
            canvas.Children.Add(star);
            canvas.SizeChanged += delegate { if (on) Animate(); };
        }

        public void Start(bool light)
        {
            if (on) return;
            on = true;
            var line = new SolidColorBrush(Orange);
            box.Background = new SolidColorBrush(light ? Color.FromRgb(0xFF, 0xF1, 0xD6) : Color.FromRgb(0x3B, 0x2A, 0x10));
            box.BorderBrush = line;
            if (!SystemParameters.ClientAreaAnimation) return;
            line.BeginAnimation(SolidColorBrush.ColorProperty, Forever(new ColorAnimation(Orange, Amber, TimeSpan.FromSeconds(0.9)) { AutoReverse = true }));
            canvas.Visibility = Visibility.Visible;
            Animate();
        }

        public void Stop()
        {
            if (!on) return;
            on = false;
            foreach (var t in new[] { starMove, haloMove }) t.BeginAnimation(MatrixTransform.MatrixProperty, null);
            foreach (UIElement e in new UIElement[] { star, halo }) e.BeginAnimation(UIElement.OpacityProperty, null);
            canvas.Visibility = Visibility.Collapsed;
            box.SetResourceReference(Border.BackgroundProperty, "AccentSoft");
            box.SetResourceReference(Border.BorderBrushProperty, "Accent");
        }

        static T Forever<T>(T a) where T : AnimationTimeline
        {
            a.RepeatBehavior = RepeatBehavior.Forever;
            Timeline.SetDesiredFrameRate(a, 30);
            return a;
        }

        void Animate()
        {
            double w = canvas.ActualWidth, h = canvas.ActualHeight;
            if (w < 30 || h < 30) return;
            var outline = PathGeometry.CreateFromGeometry(new RectangleGeometry(new Rect(0, 0, w, h), 10, 10));
            outline.Freeze();
            var time = TimeSpan.FromSeconds(Math.Max(3, 2 * (w + h) / 90)); // около 90 точек в секунду
            foreach (var t in new[] { starMove, haloMove })
                t.BeginAnimation(MatrixTransform.MatrixProperty, Forever(new MatrixAnimationUsingPath { PathGeometry = outline, Duration = time }));
            star.BeginAnimation(UIElement.OpacityProperty, Forever(new DoubleAnimation(0.55, 1, TimeSpan.FromSeconds(0.45)) { AutoReverse = true }));
            halo.BeginAnimation(UIElement.OpacityProperty, Forever(new DoubleAnimation(0.35, 1, TimeSpan.FromSeconds(0.8)) { AutoReverse = true }));
        }
    }
}
