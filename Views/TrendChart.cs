using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Testbench.Views
{
    /// <summary>
    /// 轻量实时趋势图：线速度 / 转矩 / 母线电压 / 相电流四条曲线。
    /// 每条曲线独立自动量程（不会把噪声放大成大幅波动），顶部图例显示当前值，
    /// 曲线内侧标注末端值，鼠标悬停显示该采样点各项数值。
    /// </summary>
    public class TrendChart : FrameworkElement
    {
        private static readonly Color SpeedColor = Color.FromRgb(0x1E, 0x54, 0xC2);
        private static readonly Color TorqueColor = Color.FromRgb(0xF7, 0x90, 0x09);
        private static readonly Color VoltColor = Color.FromRgb(0x7A, 0x5A, 0xF8);
        private static readonly Color CurrentColor = Color.FromRgb(0x12, 0xB7, 0x6A);

        private static readonly Brush GridBrush = new SolidColorBrush(Color.FromRgb(0xED, 0xF1, 0xF7));
        private static readonly Brush ZeroBrush = new SolidColorBrush(Color.FromRgb(0xD7, 0xDF, 0xEC));
        private static readonly Brush CaptionBrush = new SolidColorBrush(Color.FromRgb(0x6B, 0x76, 0x88));
        private static readonly Brush PanelBrush = new SolidColorBrush(Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF));
        private static readonly Brush PanelBorder = new SolidColorBrush(Color.FromRgb(0xE2, 0xE8, 0xF2));
        private static readonly Brush HoverBrush = new SolidColorBrush(Color.FromRgb(0x9A, 0xA7, 0xBA));

        private static readonly Typeface Face = new Typeface(new FontFamily("Microsoft YaHei UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        private static readonly Typeface BoldFace = new Typeface(new FontFamily("Microsoft YaHei UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

        private const double LegendHeight = 24;
        private const double PadLeft = 10;
        private const double PadRight = 10;
        private const double PadTop = 6;
        private const double PadBottom = 8;

        #region 依赖属性

        public static readonly DependencyProperty SpeedDataProperty = DependencyProperty.Register(
            nameof(SpeedData), typeof(double[]), typeof(TrendChart),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty TorqueDataProperty = DependencyProperty.Register(
            nameof(TorqueData), typeof(double[]), typeof(TrendChart),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty VoltageDataProperty = DependencyProperty.Register(
            nameof(VoltageData), typeof(double[]), typeof(TrendChart),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        public static readonly DependencyProperty CurrentDataProperty = DependencyProperty.Register(
            nameof(CurrentData), typeof(double[]), typeof(TrendChart),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        /// <summary>线速度序列（km/h，可正可负）。</summary>
        public double[]? SpeedData
        {
            get => (double[]?)GetValue(SpeedDataProperty);
            set => SetValue(SpeedDataProperty, value);
        }

        /// <summary>转矩序列（% 额定）。</summary>
        public double[]? TorqueData
        {
            get => (double[]?)GetValue(TorqueDataProperty);
            set => SetValue(TorqueDataProperty, value);
        }

        /// <summary>母线电压序列（V）。</summary>
        public double[]? VoltageData
        {
            get => (double[]?)GetValue(VoltageDataProperty);
            set => SetValue(VoltageDataProperty, value);
        }

        /// <summary>相电流序列（A）。</summary>
        public double[]? CurrentData
        {
            get => (double[]?)GetValue(CurrentDataProperty);
            set => SetValue(CurrentDataProperty, value);
        }

        #endregion

        private int _hoverIndex = -1;

        public TrendChart()
        {
            SnapsToDevicePixels = true;
            UseLayoutRounding = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);

            int n = SeriesCount();
            Rect plot = PlotRect();
            if (n <= 1 || plot.Width <= 1)
            {
                return;
            }

            double x = e.GetPosition(this).X;
            int idx;
            if (x <= plot.Left)
            {
                idx = 0;
            }
            else if (x >= plot.Right)
            {
                idx = n - 1;
            }
            else
            {
                idx = (int)Math.Round((x - plot.Left) / (plot.Width / (n - 1)));
            }
            idx = Math.Clamp(idx, 0, n - 1);

            if (idx != _hoverIndex)
            {
                _hoverIndex = idx;
                InvalidateVisual();
            }
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoverIndex >= 0)
            {
                _hoverIndex = -1;
                InvalidateVisual();
            }
        }

        private int SeriesCount()
        {
            int n = 0;
            if (SpeedData != null) n = Math.Max(n, SpeedData.Length);
            if (TorqueData != null) n = Math.Max(n, TorqueData.Length);
            if (VoltageData != null) n = Math.Max(n, VoltageData.Length);
            if (CurrentData != null) n = Math.Max(n, CurrentData.Length);
            return n;
        }

        private Rect PlotRect()
        {
            double w = ActualWidth - PadLeft - PadRight;
            double h = ActualHeight - LegendHeight - PadTop - PadBottom;
            if (w < 4) w = 4;
            if (h < 4) h = 4;
            return new Rect(PadLeft, LegendHeight + PadTop, w, h);
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);

            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            Rect plot = PlotRect();

            // 参与命中测试的透明底
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));

            // ---------- 网格 ----------
            for (int i = 1; i <= 3; i++)
            {
                double y = plot.Top + plot.Height * i / 4.0;
                dc.DrawLine(new Pen(GridBrush, 1), new Point(plot.Left, y), new Point(plot.Right, y));
            }

            var speed = SpeedData ?? Array.Empty<double>();
            var torque = TorqueData ?? Array.Empty<double>();
            var volt = VoltageData ?? Array.Empty<double>();
            var current = CurrentData ?? Array.Empty<double>();

            int n = SeriesCount();

            // ---------- 各曲线量程 ----------
            var rSpeed = SymmetricRange(speed, 5, 5);
            var rTorque = SymmetricRange(torque, 10, 5);
            var rVolt = AbsRange(volt, 100, 10, 540, 640);
            var rCurrent = AbsRange(current, 5, 1, 0, 5);

            // 转矩零线
            if (rTorque.Lo < 0 && rTorque.Hi > 0)
            {
                double y0 = MapY(0, rTorque, plot);
                dc.DrawLine(new Pen(ZeroBrush, 1) { DashStyle = new DashStyle(new double[] { 4, 3 }, 0) },
                    new Point(plot.Left, y0), new Point(plot.Right, y0));
            }

            var series = new List<Series>
            {
                new Series("线速度", "km/h", SpeedColor, speed, rSpeed, "F1"),
                new Series("转矩", "%", TorqueColor, torque, rTorque, "F1"),
                new Series("母线", "V", VoltColor, volt, rVolt, "F0"),
                new Series("相电流", "A", CurrentColor, current, rCurrent, "F1"),
            };

            // ---------- 曲线 ----------
            foreach (var s in series)
            {
                if (s.Data.Length == 0) continue;

                var pen = new Pen(new SolidColorBrush(s.Color), s.Label == "转矩" ? 1.6 : 2.0)
                {
                    LineJoin = PenLineJoin.Round,
                    StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round,
                };
                if (s.Label == "转矩")
                {
                    pen.DashStyle = new DashStyle(new double[] { 3, 2.5 }, 0);
                }

                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    bool started = false;
                    for (int i = 0; i < s.Data.Length; i++)
                    {
                        double x = MapX(i, s.Data.Length, plot);
                        double y = MapY(s.Data[i], s.Range, plot);
                        var p = new Point(x, y);
                        if (!started)
                        {
                            ctx.BeginFigure(p, false, false);
                            started = true;
                        }
                        else
                        {
                            ctx.LineTo(p, true, false);
                        }
                    }
                }
                geo.Freeze();
                dc.DrawGeometry(null, pen, geo);
            }

            // ---------- 曲线内侧末端标注 ----------
            DrawEndLabels(dc, series, plot, dpi);

            // ---------- 悬停十字线 + 数值面板 ----------
            if (n > 1 && _hoverIndex >= 0)
            {
                DrawHover(dc, series, plot, dpi);
            }

            // ---------- 顶部图例（曲线顶部：名称 + 实时值 + 量程） ----------
            DrawLegend(dc, series, dpi);
        }

        private static void DrawLegend(DrawingContext dc, List<Series> series, double dpi)
        {
            double x = 2;
            const double y = 8;

            foreach (var s in series)
            {
                var bar = new Rect(x, y + 2, 10, 3);
                dc.DrawRoundedRectangle(new SolidColorBrush(s.Color), null, bar, 1.5, 1.5);
                x += 14;

                string text = s.Data.Length == 0
                    ? $"{s.Label} —"
                    : $"{s.Label} {Format(s.Data[s.Data.Length - 1], s.Format)} {s.Unit}";

                var ft = Text(text, 11.5, new SolidColorBrush(s.Color), BoldFace, dpi);
                dc.DrawText(ft, new Point(x, y - 3));
                x += ft.WidthIncludingTrailingWhitespace + 6;

                // 量程提示，灰字
                string range = $"[{Format(s.Range.Lo, s.Format)}~{Format(s.Range.Hi, s.Format)}]";
                var rf = Text(range, 10.0, CaptionBrush, Face, dpi);
                dc.DrawText(rf, new Point(x, y - 1));
                x += rf.WidthIncludingTrailingWhitespace + 16;
            }
        }

        private void DrawEndLabels(DrawingContext dc, List<Series> series, Rect plot, double dpi)
        {
            var labels = new List<(double Y, string Text, Color Color)>();

            foreach (var s in series)
            {
                if (s.Data.Length == 0) continue;
                int last = s.Data.Length - 1;
                double y = MapY(s.Data[last], s.Range, plot);
                string text = $"{Format(s.Data[last], s.Format)}{s.Unit}";
                labels.Add((y, text, s.Color));

                dc.DrawEllipse(new SolidColorBrush(s.Color), new Pen(Brushes.White, 1.2),
                    new Point(MapX(last, s.Data.Length, plot), y), 2.6, 2.6);
            }

            if (labels.Count == 0) return;

            // 按 y 排序后强制最小行距，避免标签互相压住
            labels.Sort((a, b) => a.Y.CompareTo(b.Y));
            const double gap = 14;
            double prev = double.NegativeInfinity;
            var ys = new double[labels.Count];
            for (int i = 0; i < labels.Count; i++)
            {
                double y = labels[i].Y;
                if (y < prev + gap) y = prev + gap;
                ys[i] = y;
                prev = y;
            }
            // 底部溢出回收
            double overflow = prev - (plot.Bottom - 2);
            if (overflow > 0)
            {
                for (int i = 0; i < ys.Length; i++) ys[i] -= overflow;
            }

            for (int i = 0; i < labels.Count; i++)
            {
                var ft = Text(labels[i].Text, 10.5, new SolidColorBrush(labels[i].Color), BoldFace, dpi);
                double tx = plot.Right - ft.WidthIncludingTrailingWhitespace - 2;
                double ty = Math.Clamp(ys[i] - ft.Height / 2, plot.Top, plot.Bottom - ft.Height);

                // 白色描边衬底，保证压在曲线上也看得清
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF)), null,
                    new Rect(tx - 3, ty - 1, ft.WidthIncludingTrailingWhitespace + 6, ft.Height + 2), 3, 3);
                dc.DrawText(ft, new Point(tx, ty));
            }
        }

        private void DrawHover(DrawingContext dc, List<Series> series, Rect plot, double dpi)
        {
            int n = MaxLength(series);
            if (n <= 0) return;

            int idx = Math.Clamp(_hoverIndex, 0, n - 1);
            double x = MapX(idx, n, plot);

            dc.DrawLine(new Pen(HoverBrush, 1) { DashStyle = new DashStyle(new double[] { 3, 3 }, 0) },
                new Point(x, plot.Top), new Point(x, plot.Bottom));

            // 各曲线在光标处的点
            foreach (var s in series)
            {
                if (s.Data.Length == 0) continue;
                int i = Math.Min(idx, s.Data.Length - 1);
                double y = MapY(s.Data[i], s.Range, plot);
                dc.DrawEllipse(new SolidColorBrush(s.Color), new Pen(Brushes.White, 1.4), new Point(x, y), 3.4, 3.4);
            }

            // 数值面板
            const double w = 138;
            double lineH = 16;
            double h = 20 + lineH * series.Count;
            double px = x + 12;
            if (px + w > plot.Right) px = x - 12 - w;
            px = Math.Max(plot.Left + 2, px);
            double py = plot.Top + 4;

            dc.DrawRoundedRectangle(PanelBrush, new Pen(PanelBorder, 1), new Rect(px, py, w, h), 6, 6);

            string head = idx == n - 1 ? "最新采样" : $"-{n - 1 - idx} 采样点";
            var hf = Text(head, 10.5, CaptionBrush, Face, dpi);
            dc.DrawText(hf, new Point(px + 8, py + 4));

            double ty2 = py + 20;
            foreach (var s in series)
            {
                string v = s.Data.Length == 0 ? "—" : $"{Format(s.Data[Math.Min(idx, s.Data.Length - 1)], s.Format)} {s.Unit}";
                var key = Text(s.Label, 10.5, CaptionBrush, Face, dpi);
                dc.DrawText(key, new Point(px + 8, ty2));
                var val = Text(v, 10.5, new SolidColorBrush(s.Color), BoldFace, dpi);
                dc.DrawText(val, new Point(px + w - 8 - val.WidthIncludingTrailingWhitespace, ty2));
                ty2 += lineH;
            }
        }

        private static FormattedText Text(string text, double size, Brush brush, Typeface face, double dpi)
        {
            return new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                face, size, brush, dpi)
            {
                TextAlignment = TextAlignment.Left,
            };
        }

        private static string Format(double v, string fmt)
            => fmt == "F0" ? v.ToString("F0", CultureInfo.InvariantCulture) : v.ToString("F1", CultureInfo.InvariantCulture);

        private static double MapX(int i, int count, Rect plot)
        {
            if (count <= 1) return plot.Right;
            return plot.Left + i * plot.Width / (count - 1);
        }

        private static double MapY(double v, (double Lo, double Hi) range, Rect plot)
        {
            double span = range.Hi - range.Lo;
            if (Math.Abs(span) < 1e-9) span = 1;
            double r = (v - range.Lo) / span;
            r = Math.Clamp(r, -0.02, 1.02);
            return plot.Bottom - r * plot.Height;
        }

        /// <summary>以 0 为中心的对称量程（速度、转矩用），带最小跨度。</summary>
        private static (double Lo, double Hi) SymmetricRange(double[] data, double minHalf, double roundTo)
        {
            double maxAbs = 0;
            foreach (double v in data)
            {
                if (double.IsNaN(v) || double.IsInfinity(v)) continue;
                maxAbs = Math.Max(maxAbs, Math.Abs(v));
            }
            if (maxAbs < 1e-6) maxAbs = minHalf;

            double half = Math.Max(minHalf, Math.Ceiling(maxAbs * 1.15 / roundTo) * roundTo);
            return (-half, half);
        }

        /// <summary>非负量程（电压、电流用），保证最小跨度，避免噪声被放大。</summary>
        private static (double Lo, double Hi) AbsRange(double[] data, double minSpan, double roundTo, double defLo, double defHi)
        {
            double mn = double.MaxValue, mx = double.MinValue;
            foreach (double v in data)
            {
                if (double.IsNaN(v) || double.IsInfinity(v) || v <= 0) continue;
                mn = Math.Min(mn, v);
                mx = Math.Max(mx, v);
            }
            if (mn == double.MaxValue)
            {
                return (defLo, defHi);
            }

            double span = Math.Max(minSpan, mx - mn);
            double lo = Math.Floor((mn - span * 0.10) / roundTo) * roundTo;
            double hi = Math.Ceiling((mx + span * 0.10) / roundTo) * roundTo;
            if (hi - lo < minSpan)
            {
                double mid = (hi + lo) / 2;
                lo = Math.Floor((mid - minSpan / 2) / roundTo) * roundTo;
                hi = lo + minSpan;
            }
            if (lo < 0) lo = 0;
            return (lo, hi);
        }

        private sealed class Series
        {
            public Series(string label, string unit, Color color, double[] data, (double Lo, double Hi) range, string format)
            {
                Label = label;
                Unit = unit;
                Color = color;
                Data = data;
                Range = range;
                Format = format;
            }

            public string Label { get; }
            public string Unit { get; }
            public Color Color { get; }
            public double[] Data { get; }
            public (double Lo, double Hi) Range { get; }
            public string Format { get; }
        }

        private static int MaxLength(List<Series> list)
        {
            int n = 0;
            foreach (var s in list) n = Math.Max(n, s.Data.Length);
            return n;
        }
    }
}

