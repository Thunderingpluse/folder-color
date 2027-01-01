// Folder Color v2.1.0.0 — Production (132x105 Live Vector Fluent Folder Hero with Frosted Glass Flap Blur)

using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace FolderColor.Flyout.V1
{
    internal sealed class BigFluentFolderControl : Grid
    {
        private readonly Ellipse _ambientGlow;
        private readonly Canvas _canvas;
        private readonly Path _backPlate;
        private readonly Path _backRim;
        private readonly Path _innerPocket;
        private readonly Canvas _sharpThumbLayer;
        private readonly Canvas _blurredThumbLayer;
        private readonly Grid _thumbSheetBlurred;
        private readonly Geometry _aboveFrontOpenClip;
        private readonly Path _frontClosed;
        private readonly Path _frontOpen;
        private readonly Path _sheenClosed;
        private readonly Path _sheenOpen;
        private readonly Path _topHighlightClosed;
        private readonly Path _topHighlightOpen;
        private readonly bool _showGlow;
        private BlurEffect _frostBlur; // Lazily created only when Glass frost > 0 (zero Solid / frame-1 cost)

        private static readonly Geometry BackGeom = FrozenGeom("M 7,1 L 34,1 C 39.5,1 42,10.5 48,10.5 L 93,10.5 C 96.8,10.5 100,13.5 100,17.5 L 100,73 C 100,76.8 96.8,80 93,80 L 7,80 C 3.2,80 0,76.8 0,73 L 0,8 C 0,4.2 3.2,1 7,1 Z");
        private static readonly Geometry InnerGeom = FrozenGeom("M 7.5,14.5 L 92.5,14.5 C 95.2,14.5 97,16.4 97,19 L 97,73 L 3,73 L 3,19 C 3,16.4 4.8,14.5 7.5,14.5 Z");
        private static readonly Geometry FrontClosedGeom = FrozenGeom("M 7,19.5 L 35.5,19.5 C 40.5,19.5 43.2,13 48.5,13 L 93,13 C 96.8,13 100,16.2 100,20 L 100,73 C 100,76.8 96.8,80 93,80 L 7,80 C 3.2,80 0,76.8 0,73 L 0,26.5 C 0,22.7 3.2,19.5 7,19.5 Z");
        private static readonly Geometry FrontOpenGeom = FrozenGeom("M 7,44.5 L 35.5,44.5 C 40.5,44.5 43.2,39 48.5,39 L 93,39 C 96.8,39 100,42.2 100,46 L 100,73 C 100,76.8 96.8,80 93,80 L 7,80 C 3.2,80 0,76.8 0,73 L 0,51.5 C 0,47.7 3.2,44.5 7,44.5 Z");
        private static readonly Geometry TopHlClosedGeom = FrozenGeom("M 3,23.5 C 4.2,21.2 5.5,20.5 7.5,20.5 L 35.5,20.5 C 40.5,20.5 43.4,14 48.5,14 L 92.8,14 C 95.5,14 97.5,15.5 98.5,17.5");
        private static readonly Geometry TopHlOpenGeom = FrozenGeom("M 3,48.5 C 4.2,46.2 5.5,45.5 7.5,45.5 L 35.5,45.5 C 40.5,45.5 43.4,40 48.5,40 L 92.8,40 C 95.5,40 97.5,41.5 98.5,43.5");

        private static Geometry FrozenGeom(string data)
        {
            var g = Geometry.Parse(data);
            g.Freeze();
            return g;
        }

        private static Grid BuildThumbSheet(double sx, double sy)
        {
            var sheet = new Grid { Width = 66 * sx, Height = 46 * sy, IsHitTestVisible = false };
            sheet.Children.Add(new Border
            {
                Background = ColorMath.FrozenSolid(Color.FromArgb(0x26, 0x00, 0x00, 0x00)),
                CornerRadius = new CornerRadius(Math.Max(2.5, 4 * sx)),
                Margin = new Thickness(1, 2, -1, -2),
                IsHitTestVisible = false
            });
            var docCard = new Border
            {
                Background = ColorMath.Frozen(new LinearGradientBrush(Color.FromRgb(0xFC, 0xFD, 0xFF), Color.FromRgb(0xE8, 0xEE, 0xF6), 90)),
                CornerRadius = new CornerRadius(Math.Max(2.5, 4 * sx)),
                BorderBrush = ColorMath.FrozenSolid(Color.FromArgb(0x35, 0x00, 0x00, 0x00)),
                BorderThickness = new Thickness(0.75),
                Padding = new Thickness(5 * sx, 4.5 * sy, 5 * sx, 4 * sy)
            };
            var docContent = new Grid();
            docContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
            docContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4 * sx) });
            docContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });

            var photoBox = new Border
            {
                CornerRadius = new CornerRadius(Math.Max(2, 2.5 * sx)),
                Background = ColorMath.Frozen(new LinearGradientBrush(Color.FromRgb(0x63, 0xB3, 0xED), Color.FromRgb(0x3B, 0x82, 0xF6), 45)),
                ClipToBounds = true
            };
            var photoCanvas = new Grid();
            photoCanvas.Children.Add(new Ellipse
            {
                Width = 8 * sx,
                Height = 8 * sx,
                Fill = ColorMath.FrozenSolid(Color.FromRgb(0xFE, 0xF0, 0x8A)),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 3 * sy, 4 * sx, 0)
            });
            photoCanvas.Children.Add(new Polygon
            {
                Points = new PointCollection { new Point(0, 30 * sy), new Point(12 * sx, 13 * sy), new Point(24 * sx, 30 * sy) },
                Fill = ColorMath.FrozenSolid(Color.FromArgb(0xD5, 0x1E, 0x3A, 0x8A)),
                VerticalAlignment = VerticalAlignment.Bottom
            });
            photoBox.Child = photoCanvas;
            Grid.SetColumn(photoBox, 0);
            docContent.Children.Add(photoBox);

            var lines = new StackPanel { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2 * sy, 0, 0) };
            lines.Children.Add(new Border { Height = Math.Max(2, 3.2 * sy), CornerRadius = new CornerRadius(1.5), Background = ColorMath.FrozenSolid(Color.FromRgb(0x94, 0xA3, 0xB8)), Margin = new Thickness(0, 0, 2 * sx, 3.5 * sy) });
            lines.Children.Add(new Border { Height = Math.Max(1.5, 2.4 * sy), CornerRadius = new CornerRadius(1.2), Background = ColorMath.FrozenSolid(Color.FromRgb(0xCB, 0xD5, 0xE1)), Margin = new Thickness(0, 0, 6 * sx, 3 * sy) });
            lines.Children.Add(new Border { Height = Math.Max(1.5, 2.4 * sy), CornerRadius = new CornerRadius(1.2), Background = ColorMath.FrozenSolid(Color.FromRgb(0xCB, 0xD5, 0xE1)), Margin = new Thickness(0, 0, 1 * sx, 3 * sy) });
            lines.Children.Add(new Border { Height = Math.Max(1.5, 2.4 * sy), CornerRadius = new CornerRadius(1.2), Background = ColorMath.FrozenSolid(Color.FromRgb(0xE2, 0xE8, 0xF0)), Margin = new Thickness(0, 0, 9 * sx, 0) });
            Grid.SetColumn(lines, 2);
            docContent.Children.Add(lines);

            docCard.Child = docContent;
            sheet.Children.Add(docCard);
            return sheet;
        }

        public BigFluentFolderControl(double width, double height, bool showAmbientGlow = true)
        {
            _showGlow = showAmbientGlow;
            Width = width;
            Height = height;
            ClipToBounds = false;

            // Fast zero-BlurEffect ambient glow using smooth multi-stop RadialGradientBrush
            double gw = width * 1.48, gh = height * 1.38;
            var glowCanvas = new Canvas { Width = width, Height = height, IsHitTestVisible = false, ClipToBounds = false };
            _ambientGlow = new Ellipse
            {
                Width = gw,
                Height = gh,
                IsHitTestVisible = false,
                Opacity = showAmbientGlow ? 0.65 : 0.0
            };
            Canvas.SetLeft(_ambientGlow, (width - gw) / 2.0);
            Canvas.SetTop(_ambientGlow, (height - gh) / 2.0);
            glowCanvas.Children.Add(_ambientGlow);

            // Soft zero-shader contact shadow under folder base
            var contactShadow = new Ellipse
            {
                Width = width * 0.96,
                Height = height * 0.24,
                IsHitTestVisible = false,
                Fill = ColorMath.Frozen(new RadialGradientBrush(new GradientStopCollection
                {
                    new GradientStop(Color.FromArgb(0x52, 0x00, 0x00, 0x00), 0.0),
                    new GradientStop(Color.FromArgb(0x24, 0x00, 0x00, 0x00), 0.52),
                    new GradientStop(Color.FromArgb(0x00, 0x00, 0x00, 0x00), 1.0)
                }))
            };
            Canvas.SetLeft(contactShadow, width * 0.02);
            Canvas.SetTop(contactShadow, height * 0.88);
            glowCanvas.Children.Add(contactShadow);
            Children.Add(glowCanvas);

            _canvas = new Canvas
            {
                Width = width,
                Height = height,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            double sx = width / 100.0;
            double sy = height / 80.0;
            var scale = new ScaleTransform(sx, sy);
            scale.Freeze();

            // Pre-build frozen clip geometries matching the open front glass flap
            var frontOpenScaled = FrontOpenGeom.Clone();
            frontOpenScaled.Transform = scale;
            frontOpenScaled.Freeze();

            var fullRect = new RectangleGeometry(new Rect(0, 0, width, height));
            fullRect.Freeze();
            var aboveClip = new CombinedGeometry(GeometryCombineMode.Exclude, fullRect, frontOpenScaled);
            aboveClip.Freeze();
            _aboveFrontOpenClip = aboveClip;

            _backPlate = new Path { Data = BackGeom, RenderTransform = scale };
            _backRim = new Path { Data = BackGeom, RenderTransform = scale, Fill = Brushes.Transparent, IsHitTestVisible = false };
            _innerPocket = new Path { Data = InnerGeom, RenderTransform = scale };

            // Sharp thumbnail layer (clipped above front flap when Glass frost > 0)
            _sharpThumbLayer = new Canvas { Width = width, Height = height, IsHitTestVisible = false };
            var thumbSharp = BuildThumbSheet(sx, sy);
            Canvas.SetLeft(thumbSharp, 17 * sx);
            Canvas.SetTop(thumbSharp, 17.5 * sy);
            _sharpThumbLayer.Children.Add(thumbSharp);

            // Frosted-blur thumbnail layer clipped strictly behind the open front glass flap
            _blurredThumbLayer = new Canvas
            {
                Width = width,
                Height = height,
                Clip = frontOpenScaled,
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false
            };
            _thumbSheetBlurred = BuildThumbSheet(sx, sy);
            Canvas.SetLeft(_thumbSheetBlurred, 17 * sx);
            Canvas.SetTop(_thumbSheetBlurred, 17.5 * sy);
            _blurredThumbLayer.Children.Add(_thumbSheetBlurred);

            _frontClosed = new Path { Data = FrontClosedGeom, RenderTransform = scale };
            _frontOpen = new Path { Data = FrontOpenGeom, RenderTransform = scale };
            _sheenClosed = new Path { Data = FrontClosedGeom, RenderTransform = scale, IsHitTestVisible = false };
            _sheenOpen = new Path { Data = FrontOpenGeom, RenderTransform = scale, IsHitTestVisible = false };
            _topHighlightClosed = new Path { Data = TopHlClosedGeom, RenderTransform = scale, StrokeThickness = 1.25, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, IsHitTestVisible = false };
            _topHighlightOpen = new Path { Data = TopHlOpenGeom, RenderTransform = scale, StrokeThickness = 1.25, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, IsHitTestVisible = false };

            _canvas.Children.Add(_backPlate);
            _canvas.Children.Add(_backRim);
            _canvas.Children.Add(_innerPocket);
            _canvas.Children.Add(_sharpThumbLayer);
            _canvas.Children.Add(_blurredThumbLayer);
            _canvas.Children.Add(_frontClosed);
            _canvas.Children.Add(_frontOpen);
            _canvas.Children.Add(_sheenClosed);
            _canvas.Children.Add(_sheenOpen);
            _canvas.Children.Add(_topHighlightClosed);
            _canvas.Children.Add(_topHighlightOpen);

            Children.Add(_canvas);
        }

        public void Update(Color mid, bool glassEnabled, int glassFrost, bool dynamicEnabled)
        {
            double h, s, v;
            ColorMath.RgbToHsv(mid.R, mid.G, mid.B, out h, out s, out v);

            Color backTop = ColorMath.HsvToColor(h, Math.Min(1.0, s * 1.05), Math.Max(0.08, v * 0.84));
            Color backBot = ColorMath.HsvToColor(h, Math.Min(1.0, s * 1.15), Math.Max(0.05, v * 0.64));
            Color innerC  = ColorMath.HsvToColor(h, s * 0.35, Math.Min(1.0, Math.Max(0.55, v * 0.45 + 0.52)));
            Color fTop    = ColorMath.HsvToColor(h, s * 0.82, Math.Min(1.0, v * 1.12 + 0.05));
            Color fMid    = ColorMath.HsvToColor(h, Math.Min(1.0, s * 0.98), Math.Max(0.10, v * 0.96));
            Color fBot    = ColorMath.HsvToColor(h, Math.Min(1.0, s * 1.12), Math.Max(0.06, v * 0.78));

            if (_showGlow)
                _ambientGlow.Fill = FlyoutTokens.CreateFastAmbientGlow(mid, glassEnabled);

            if (glassEnabled)
            {
                double ff = glassFrost / 100.0;
                byte aBack = (byte)Math.Max(46, Math.Min(232, (int)Math.Round((0.20 + 0.62 * ff) * 255.0)));
                byte aTop  = (byte)Math.Max(40, Math.Min(226, (int)Math.Round((0.16 + 0.66 * ff) * 255.0)));
                byte aBot  = (byte)Math.Max(66, Math.Min(240, (int)Math.Round((0.26 + 0.62 * ff) * 255.0)));
                double frostMix = 0.05 + 0.48 * ff;

                Func<Color, Color> lift = c => Color.FromRgb(
                    (byte)(c.R * (1.0 - frostMix) + 255.0 * frostMix),
                    (byte)(c.G * (1.0 - frostMix) + 255.0 * frostMix),
                    (byte)(c.B * (1.0 - frostMix) + 255.0 * frostMix));

                Color bT = lift(backTop), bB = lift(backBot);
                Color fT = lift(fTop), fB = lift(fBot);

                _backPlate.Fill = ColorMath.Frozen(new LinearGradientBrush(
                    Color.FromArgb(aBack, bT.R, bT.G, bT.B),
                    Color.FromArgb((byte)Math.Min(245, aBack + 18), bB.R, bB.G, bB.B), 90));
                _backRim.Stroke = ColorMath.FrozenSolid(Color.FromArgb((byte)(150 + 60 * (1 - ff)), 255, 255, 255));
                _backRim.StrokeThickness = 1.25;
                _innerPocket.Fill = ColorMath.FrozenSolid(Color.FromArgb((byte)(30 + 70 * ff), 255, 255, 255));

                var fgGlass = ColorMath.Frozen(new LinearGradientBrush(
                    Color.FromArgb(aTop, fT.R, fT.G, fT.B),
                    Color.FromArgb(aBot, fB.R, fB.G, fB.B), 90));
                var rimBrush = ColorMath.Frozen(new LinearGradientBrush(
                    Color.FromArgb(235, 255, 255, 255),
                    Color.FromArgb(110, 255, 255, 255), 90));

                _frontClosed.Fill = fgGlass; _frontClosed.Stroke = rimBrush; _frontClosed.StrokeThickness = 1.6;
                _frontOpen.Fill = fgGlass;   _frontOpen.Stroke = rimBrush;   _frontOpen.StrokeThickness = 1.6;

                byte sheenPeak = (byte)Math.Round(108 - 46 * ff);
                var sheenBrush = ColorMath.Frozen(new LinearGradientBrush(new GradientStopCollection
                {
                    new GradientStop(Color.FromArgb(sheenPeak, 255, 255, 255), 0.00),
                    new GradientStop(Color.FromArgb((byte)(sheenPeak / 3), 255, 255, 255), 0.36),
                    new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.56),
                    new GradientStop(Color.FromArgb((byte)(sheenPeak / 4), 255, 255, 255), 1.00)
                }, new Point(0, 0), new Point(0.85, 1)));
                _sheenClosed.Fill = sheenBrush;
                _sheenOpen.Fill = sheenBrush;

                var hlGlass = ColorMath.FrozenSolid(Color.FromArgb(215, 255, 255, 255));
                _topHighlightClosed.Stroke = hlGlass;
                _topHighlightOpen.Stroke = hlGlass;
            }
            else
            {
                _backPlate.Fill = ColorMath.Frozen(new LinearGradientBrush(backTop, backBot, 90));
                _backRim.Stroke = null;
                _innerPocket.Fill = ColorMath.FrozenSolid(innerC);

                var fg = ColorMath.Frozen(new LinearGradientBrush(new GradientStopCollection
                {
                    new GradientStop(fTop, 0.0),
                    new GradientStop(fMid, 0.45),
                    new GradientStop(fBot, 1.0)
                }, 90));
                _frontClosed.Fill = fg; _frontClosed.Stroke = null;
                _frontOpen.Fill = fg;   _frontOpen.Stroke = null;

                var subtleSheen = ColorMath.Frozen(new LinearGradientBrush(
                    Color.FromArgb(46, 255, 255, 255),
                    Color.FromArgb(0, 255, 255, 255),
                    new Point(0.5, 0), new Point(0.5, 0.45)));
                _sheenClosed.Fill = subtleSheen;
                _sheenOpen.Fill = subtleSheen;

                var hlSolid = ColorMath.FrozenSolid(Color.FromArgb(95, 255, 255, 255));
                _topHighlightClosed.Stroke = hlSolid;
                _topHighlightOpen.Stroke = hlSolid;
            }

            // Apply real frosted glass blur ONLY behind the open front flap when Glass frost > 0 (lazy BlurEffect)
            bool showFrostedBlur = dynamicEnabled && glassEnabled && glassFrost > 0;
            if (showFrostedBlur)
            {
                if (_frostBlur == null)
                {
                    _frostBlur = new BlurEffect { RenderingBias = RenderingBias.Performance };
                    _thumbSheetBlurred.Effect = _frostBlur;
                }
                _frostBlur.Radius = Math.Max(1.2, 15.0 * (glassFrost / 100.0));
                _sharpThumbLayer.Clip = _aboveFrontOpenClip;
                _blurredThumbLayer.Visibility = Visibility.Visible;
            }
            else
            {
                _sharpThumbLayer.Clip = null;
                _blurredThumbLayer.Visibility = Visibility.Collapsed;
            }

            Visibility ov = dynamicEnabled ? Visibility.Visible : Visibility.Collapsed;
            Visibility cv = dynamicEnabled ? Visibility.Collapsed : Visibility.Visible;
            _innerPocket.Visibility = ov;
            _sharpThumbLayer.Visibility = ov;
            _frontOpen.Visibility = ov;
            _sheenOpen.Visibility = ov;
            _topHighlightOpen.Visibility = ov;
            _frontClosed.Visibility = cv;
            _sheenClosed.Visibility = cv;
            _topHighlightClosed.Visibility = cv;
        }
    }
}
