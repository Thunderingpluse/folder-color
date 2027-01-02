// Folder Color v2.4.0.0 — DPI-Aware Win32 Screen Eyedropper with 11x11 Live Pixel Loupe
// Blood Architecture (02_effects_and_state_machines):
//   - Self-contained modal effect boundary: returns Color? (null on Esc / Right-Click cancel)
//     and never mutates FlyoutState directly.
//   - Uses physical screen coordinates via GetCursorPos + BitBlt from Desktop DC so it works
//     accurately across multi-monitor mixed-DPI Windows 10/11 setups with zero handle leaks.
//   - Compiled strictly under .NET Framework 4.x csc.exe (C# 5.0 syntax ceiling, /warn:4 clean).

using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace FolderColor.Flyout.V1
{
    public static class ScreenEyedropperMath
    {
        public const int SampleGridSize = 11; // Odd number so exact center pixel is (5, 5)
        public const int SampleRadius = SampleGridSize / 2;

        /// <summary>Extract center pixel RGB from a top-down 32-bit BGRA buffer.</summary>
        public static Color ExtractCenterColor(byte[] bgra, int width, int height)
        {
            if (bgra == null || width <= 0 || height <= 0)
                return Color.FromRgb(0x4F, 0x46, 0xE5);
            int cx = width / 2;
            int cy = height / 2;
            int off = (cy * width + cx) * 4;
            if (off + 2 >= bgra.Length)
                return Color.FromRgb(0x4F, 0x46, 0xE5);
            byte b = bgra[off];
            byte g = bgra[off + 1];
            byte r = bgra[off + 2];
            return Color.FromRgb(r, g, b);
        }

        /// <summary>
        /// Position the floating loupe offset from the cursor, flipping cleanly away
        /// from screen edges so it never clips off-monitor.
        /// </summary>
        public static Point ComputeLoupePosition(
            double cursorX, double cursorY,
            double loupeW, double loupeH,
            double screenLeft, double screenTop,
            double screenWidth, double screenHeight)
        {
            const double offset = 22.0;
            double x = cursorX + offset;
            double y = cursorY + offset;
            if (x + loupeW > screenLeft + screenWidth - 8.0)
                x = cursorX - loupeW - offset;
            if (y + loupeH > screenTop + screenHeight - 8.0)
                y = cursorY - loupeH - offset;
            if (x < screenLeft + 4.0) x = screenLeft + 4.0;
            if (y < screenTop + 4.0) y = screenTop + 4.0;
            return new Point(x, y);
        }
    }

    internal static class ScreenCaptureNative
    {
        public const int SRCCOPY = 0x00CC0020;
        public const uint DIB_RGB_COLORS = 0;
        public const uint BI_RGB = 0;

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        public struct BITMAPINFOHEADER
        {
            public uint biSize;
            public int biWidth;
            public int biHeight;
            public ushort biPlanes;
            public ushort biBitCount;
            public uint biCompression;
            public uint biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public uint biClrUsed;
            public uint biClrImportant;
        }

        [DllImport("user32.dll")]
        public static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        public static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("gdi32.dll")]
        public static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        public static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        public static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int nWidth, int nHeight);

        [DllImport("gdi32.dll")]
        public static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

        [DllImport("gdi32.dll")]
        public static extern bool DeleteObject(IntPtr hObject);

        [DllImport("gdi32.dll")]
        public static extern bool BitBlt(
            IntPtr hdcDest, int nXDest, int nYDest, int nWidth, int nHeight,
            IntPtr hdcSrc, int nXSrc, int nYSrc, int dwRop);

        [DllImport("gdi32.dll")]
        public static extern int GetDIBits(
            IntPtr hdc, IntPtr hbmp, uint uStartScan, uint cScanLines,
            byte[] lpvBits, ref BITMAPINFOHEADER lpbi, uint uUsage);

        /// <summary>
        /// Capture a (size x size) physical-pixel BGRA patch centered at (physX, physY).
        /// Always frees every GDI handle deterministically in finally blocks.
        /// </summary>
        public static bool CapturePatchBgra(int physX, int physY, int size, byte[] destBgra)
        {
            if (destBgra == null || destBgra.Length < size * size * 4) return false;
            int half = size / 2;
            IntPtr hScreenDc = IntPtr.Zero;
            IntPtr hMemDc = IntPtr.Zero;
            IntPtr hBmp = IntPtr.Zero;
            IntPtr hOld = IntPtr.Zero;
            try
            {
                hScreenDc = GetDC(IntPtr.Zero);
                if (hScreenDc == IntPtr.Zero) return false;
                hMemDc = CreateCompatibleDC(hScreenDc);
                if (hMemDc == IntPtr.Zero) return false;
                hBmp = CreateCompatibleBitmap(hScreenDc, size, size);
                if (hBmp == IntPtr.Zero) return false;
                hOld = SelectObject(hMemDc, hBmp);

                if (!BitBlt(hMemDc, 0, 0, size, size, hScreenDc, physX - half, physY - half, SRCCOPY))
                    return false;

                var bmi = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf(typeof(BITMAPINFOHEADER)),
                    biWidth = size,
                    biHeight = -size, // Top-down DIB
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = BI_RGB
                };
                int rows = GetDIBits(hMemDc, hBmp, 0, (uint)size, destBgra, ref bmi, DIB_RGB_COLORS);
                if (rows <= 0) return false;

                // Force opaque alpha so WPF WriteableBitmap renders cleanly on transparent overlay
                for (int i = 3; i < size * size * 4; i += 4)
                    destBgra[i] = 255;
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (hMemDc != IntPtr.Zero && hOld != IntPtr.Zero) SelectObject(hMemDc, hOld);
                if (hBmp != IntPtr.Zero) DeleteObject(hBmp);
                if (hMemDc != IntPtr.Zero) DeleteDC(hMemDc);
                if (hScreenDc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, hScreenDc);
            }
        }
    }

    /// <summary>
    /// Full-virtual-screen transparent modal capture overlay with floating 11x11 live
    /// magnified pixel loupe. Left-click picks; Right-click or Esc cancels.
    /// </summary>
    public sealed class ScreenEyedropperWindow : Window
    {
        private const int GridN = ScreenEyedropperMath.SampleGridSize;
        private const double LoupeImagePx = 99.0; // 11 * 9px per magnified pixel
        private const double LoupeCardW = 112.0;
        private const double LoupeCardH = 136.0;

        private readonly byte[] _patchBuf = new byte[GridN * GridN * 4];
        private readonly WriteableBitmap _loupeBmp;
        private readonly Canvas _rootCanvas;
        private readonly Border _loupeCard;
        private readonly Border _swatchDot;
        private readonly TextBlock _hexLabel;
        private readonly DispatcherTimer _pollTimer;

        private Color _currentColor = Color.FromRgb(0x4F, 0x46, 0xE5);
        private bool _hasSample;
        private bool _done;

        public Color? PickedColor { get; private set; }

        public ScreenEyedropperWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            Cursor = Cursors.Cross;
            // Alpha=1 captures mouse clicks across the entire virtual desktop while remaining invisible
            Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));

            Left = SystemParameters.VirtualScreenLeft;
            Top = SystemParameters.VirtualScreenTop;
            Width = SystemParameters.VirtualScreenWidth;
            Height = SystemParameters.VirtualScreenHeight;

            _loupeBmp = new WriteableBitmap(GridN, GridN, 96, 96, PixelFormats.Bgra32, null);

            _rootCanvas = new Canvas { Background = Brushes.Transparent, IsHitTestVisible = false };

            // Floating 11x11 magnified loupe card
            var loupeStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };

            var imgHost = new Grid
            {
                Width = LoupeImagePx,
                Height = LoupeImagePx,
                Clip = new RectangleGeometry(new Rect(0, 0, LoupeImagePx, LoupeImagePx), 7, 7)
            };
            var loupeImg = new Image
            {
                Source = _loupeBmp,
                Width = LoupeImagePx,
                Height = LoupeImagePx,
                Stretch = Stretch.Fill
            };
            RenderOptions.SetBitmapScalingMode(loupeImg, BitmapScalingMode.NearestNeighbor);
            imgHost.Children.Add(loupeImg);

            // Crisp center-pixel reticle (9x9 box around pixel [5,5])
            double cellPx = LoupeImagePx / GridN;
            var reticle = new Border
            {
                Width = cellPx + 2.0,
                Height = cellPx + 2.0,
                BorderBrush = Brushes.White,
                BorderThickness = new Thickness(1.5),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new Border
                {
                    BorderBrush = Brushes.Black,
                    BorderThickness = new Thickness(1)
                }
            };
            imgHost.Children.Add(reticle);

            var imgBorder = new Border
            {
                CornerRadius = new CornerRadius(8),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x88, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                Child = imgHost
            };
            loupeStack.Children.Add(imgBorder);

            var footer = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 6, 0, 0)
            };
            _swatchDot = new Border
            {
                Width = 12,
                Height = 12,
                CornerRadius = new CornerRadius(6),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0xAA, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 6, 0),
                Background = new SolidColorBrush(_currentColor)
            };
            _hexLabel = new TextBlock
            {
                Text = "#4F46E5",
                Foreground = Brushes.White,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                FontFamily = new FontFamily("Cascadia Mono, Consolas, Segoe UI"),
                VerticalAlignment = VerticalAlignment.Center
            };
            footer.Children.Add(_swatchDot);
            footer.Children.Add(_hexLabel);
            loupeStack.Children.Add(footer);

            _loupeCard = new Border
            {
                Width = LoupeCardW,
                Height = LoupeCardH,
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(5),
                Background = new SolidColorBrush(Color.FromArgb(0xE8, 0x18, 0x18, 0x1C)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                Child = loupeStack
            };
            _rootCanvas.Children.Add(_loupeCard);
            Content = _rootCanvas;

            _pollTimer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(16)
            };
            _pollTimer.Tick += (s, e) => SampleUnderCursor();

            Loaded += (s, e) =>
            {
                Activate();
                Focus();
                SampleUnderCursor();
                _pollTimer.Start();
            };

            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    Finish(null);
                    e.Handled = true;
                }
                else if (e.Key == Key.Enter && _hasSample)
                {
                    Finish(_currentColor);
                    e.Handled = true;
                }
            };

            MouseLeftButtonDown += (s, e) =>
            {
                SampleUnderCursor();
                Finish(_hasSample ? (Color?)_currentColor : null);
                e.Handled = true;
            };

            MouseRightButtonDown += (s, e) =>
            {
                Finish(null);
                e.Handled = true;
            };

            Closed += (s, e) => { _pollTimer.Stop(); };
        }

        private void Finish(Color? result)
        {
            if (_done) return;
            _done = true;
            _pollTimer.Stop();
            PickedColor = result;
            try { Close(); } catch { }
        }

        private void SampleUnderCursor()
        {
            if (_done) return;
            ScreenCaptureNative.POINT pt;
            if (!ScreenCaptureNative.GetCursorPos(out pt)) return;

            if (ScreenCaptureNative.CapturePatchBgra(pt.X, pt.Y, GridN, _patchBuf))
            {
                _loupeBmp.WritePixels(new Int32Rect(0, 0, GridN, GridN), _patchBuf, GridN * 4, 0);
                _currentColor = ScreenEyedropperMath.ExtractCenterColor(_patchBuf, GridN, GridN);
                _hasSample = true;
                _swatchDot.Background = new SolidColorBrush(_currentColor);
                _hexLabel.Text = string.Format("#{0:X2}{1:X2}{2:X2}", _currentColor.R, _currentColor.G, _currentColor.B);
            }

            // Convert physical cursor coordinates to overlay DIPs for crisp positioning on any DPI
            Point localDip = PointFromScreen(new Point(pt.X, pt.Y));
            Point pos = ScreenEyedropperMath.ComputeLoupePosition(
                localDip.X, localDip.Y,
                LoupeCardW, LoupeCardH,
                0, 0, ActualWidth > 0 ? ActualWidth : Width, ActualHeight > 0 ? ActualHeight : Height);
            Canvas.SetLeft(_loupeCard, pos.X);
            Canvas.SetTop(_loupeCard, pos.Y);
        }

        /// <summary>Show modal eyedropper and return the picked Color, or null if cancelled.</summary>
        public static Color? Pick(Window owner)
        {
            var win = new ScreenEyedropperWindow();
            if (owner != null && owner.IsVisible)
            {
                try { win.Owner = owner; } catch { }
            }
            win.ShowDialog();
            return win.PickedColor;
        }
    }
}
