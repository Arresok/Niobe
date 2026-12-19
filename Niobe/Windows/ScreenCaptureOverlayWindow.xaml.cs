using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Niobe.Helpers;
using Niobe.Native;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Path = System.IO.Path;
using Point = System.Windows.Point;
using Rectangle = System.Windows.Shapes.Rectangle;

namespace Niobe.Windows
{
    public enum CaptureOverlayMode
    {
        Region,
        Ocr,
        RecordRegion
    }

    public enum CaptureOverlayAction
    {
        Cancelled,
        Copied,
        Saved,
        Pin,
        Ocr,
        Record
    }

    public sealed class CaptureOverlayResult
    {
        public CaptureOverlayAction Action { get; init; } = CaptureOverlayAction.Cancelled;
        public BitmapSource? CroppedBitmap { get; init; }
        public Rect SelectedDipBounds { get; init; }
        public Int32Rect SelectedPhysicalRect { get; init; }
        public string? SavedFilePath { get; init; }
    }

    public partial class ScreenCaptureOverlayWindow : Window
    {
        private enum AnnotationTool { None, Arrow, Rect, Pen, Blur }
        private enum DragMode { None, NewSelection, MoveSelection, ResizeHandle, Drawing }

        private readonly CaptureOverlayMode _mode;
        private readonly Color _accentColor;
        private readonly string _screenshotsFolder;
        private readonly int _virtLeftPx;
        private readonly int _virtTopPx;
        private readonly int _virtWidthPx;
        private readonly int _virtHeightPx;
        private HwndSource? _hwndSource;
        private BitmapSource? _frozenBitmap;

        private double _dpiScaleX = 1.0;
        private double _dpiScaleY = 1.0;
        private double _canvasWidthDip;
        private double _canvasHeightDip;

        private Rect _selectionRect = Rect.Empty;
        private bool _hasSelection = false;
        private DragMode _dragMode = DragMode.None;
        private string _activeHandle = "";
        private Point _dragStart;
        private Rect _initialSelectionAtDrag;

        private AnnotationTool _activeTool = AnnotationTool.None;
        private Color _drawColor = Color.FromRgb(255, 69, 58);
        private readonly Stack<UIElement> _undoStack = new();
        private UIElement? _activeAnnotationElement;
        private Polyline? _activePolyline;
        private Grid? _activeArrowGrid;
        private DateTime _lastInnerClickUtc = DateTime.MinValue;
        private bool _selectionVisualDirty = false;
        private bool _renderHookAttached = false;
        private bool _isCommitted = false;
        private int _lastBadgeW = -1;
        private int _lastBadgeH = -1;

        public CaptureOverlayResult Result { get; private set; } = new() { Action = CaptureOverlayAction.Cancelled };

        public ScreenCaptureOverlayWindow(CaptureOverlayMode mode, Color accentColor, string? screenshotsFolder = null)
        {
            InitializeComponent();

            _mode = mode;
            _screenshotsFolder = !string.IsNullOrWhiteSpace(screenshotsFolder)
                ? screenshotsFolder
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");
            _accentColor = mode switch
            {
                CaptureOverlayMode.Ocr => Color.FromRgb(191, 90, 242),
                CaptureOverlayMode.RecordRegion => Color.FromRgb(255, 69, 58),
                _ => accentColor
            };

            Win32.RECT virt = Win32.GetVirtualScreenBounds();
            _virtLeftPx = virt.Left;
            _virtTopPx = virt.Top;
            _virtWidthPx = virt.Width;
            _virtHeightPx = virt.Height;

            CaptureVirtualDesktop();
            ApplyModeChrome();

            SourceInitialized += OnSourceInitialized;
            Loaded += OnLoaded;
            SizeChanged += OnOverlaySizeChanged;
        }

        private void CaptureVirtualDesktop()
        {
            try
            {
                using var screenBmp = new Bitmap(_virtWidthPx, _virtHeightPx, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(screenBmp))
                {
                    g.CopyFromScreen(_virtLeftPx, _virtTopPx, 0, 0,
                        new System.Drawing.Size(_virtWidthPx, _virtHeightPx), CopyPixelOperation.SourceCopy);
                }

                IntPtr hBitmap = screenBmp.GetHbitmap();
                try
                {
                    var bmp = Imaging.CreateBitmapSourceFromHBitmap(
                        hBitmap,
                        IntPtr.Zero,
                        Int32Rect.Empty,
                        BitmapSizeOptions.FromEmptyOptions());
                    bmp.Freeze();
                    _frozenBitmap = bmp;
                    FrozenScreenImage.Source = bmp;
                }
                finally
                {
                    Win32.DeleteObject(hBitmap);
                }
            }
            catch { }
        }

        private void ApplyModeChrome()
        {
            var modeBrush = UiBrushes.Get(_accentColor);
            SelectionBorder.BorderBrush = modeBrush;
            HintAccentDot.Fill = modeBrush;

            var handleEllipses = new[] { H_NW, H_N, H_NE, H_E, H_SE, H_S, H_SW, H_W };
            foreach (var h in handleEllipses)
                h.Stroke = modeBrush;

            HintText.Text = _mode switch
            {
                CaptureOverlayMode.Ocr => "Выделите область с текстом · Отпустите ЛКМ для распознавания · Esc — отмена",
                CaptureOverlayMode.RecordRegion => "Выделите область для записи видео (60 FPS) · Esc — отмена",
                _ => "Выделите область · Двойной клик / Enter — копировать · Esc — отмена"
            };
        }

        private IntPtr OverlayWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == Win32.WM_GETMINMAXINFO && lParam != IntPtr.Zero)
            {
                var mmi = System.Runtime.InteropServices.Marshal.PtrToStructure<Win32.MINMAXINFO>(lParam);
                mmi.ptMaxPosition.X = _virtLeftPx;
                mmi.ptMaxPosition.Y = _virtTopPx;
                mmi.ptMaxSize.X = _virtWidthPx + 256;
                mmi.ptMaxSize.Y = _virtHeightPx + 256;
                mmi.ptMaxTrackSize.X = _virtWidthPx + 256;
                mmi.ptMaxTrackSize.Y = _virtHeightPx + 256;
                System.Runtime.InteropServices.Marshal.StructureToPtr(mmi, lParam, true);
                handled = true;
            }
            else if (msg == Win32.WM_DPICHANGED)
            {
                Win32.SetWindowPos(hwnd, Win32.HWND_TOPMOST,
                    _virtLeftPx, _virtTopPx, _virtWidthPx, _virtHeightPx,
                    Win32.SWP_NOACTIVATE | Win32.SWP_NOOWNERZORDER);
                handled = true;
            }
            return IntPtr.Zero;
        }

        private void OnOverlaySizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (ActualWidth > 0 && ActualHeight > 0)
            {
                _canvasWidthDip = ActualWidth;
                _canvasHeightDip = ActualHeight;
                UpdateDimGeometry();
            }
        }

        private (double scaleX, double scaleY) GetEffectiveScale()
        {
            double wDip = _canvasWidthDip > 0 ? _canvasWidthDip : (_virtWidthPx / Math.Max(0.5, _dpiScaleX));
            double hDip = _canvasHeightDip > 0 ? _canvasHeightDip : (_virtHeightPx / Math.Max(0.5, _dpiScaleY));
            double sx = _frozenBitmap != null && wDip > 0 ? _frozenBitmap.PixelWidth / wDip : _dpiScaleX;
            double sy = _frozenBitmap != null && hDip > 0 ? _frozenBitmap.PixelHeight / hDip : _dpiScaleY;
            return (sx > 0 ? sx : 1.0, sy > 0 ? sy : 1.0);
        }

        private void OnSourceInitialized(object? sender, EventArgs e)
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            _hwndSource = HwndSource.FromHwnd(hwnd);
            if (_hwndSource != null)
            {
                if (_hwndSource.CompositionTarget != null)
                {
                    _hwndSource.CompositionTarget.RenderMode = System.Windows.Interop.RenderMode.Default;
                }
                _hwndSource.AddHook(OverlayWndProc);
            }

            var source = PresentationSource.FromVisual(this);
            if (source?.CompositionTarget != null)
            {
                var m = source.CompositionTarget.TransformToDevice;
                _dpiScaleX = m.M11 > 0 ? m.M11 : 1.0;
                _dpiScaleY = m.M22 > 0 ? m.M22 : 1.0;
            }

            Left = _virtLeftPx / _dpiScaleX;
            Top = _virtTopPx / _dpiScaleY;
            Width = _virtWidthPx / _dpiScaleX;
            Height = _virtHeightPx / _dpiScaleY;
            _canvasWidthDip = Width;
            _canvasHeightDip = Height;

            Win32.SetWindowPos(hwnd, Win32.HWND_TOPMOST,
                _virtLeftPx, _virtTopPx, _virtWidthPx, _virtHeightPx,
                Win32.SWP_SHOWWINDOW | Win32.SWP_NOOWNERZORDER);
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            var source = PresentationSource.FromVisual(this);
            if (source?.CompositionTarget != null)
            {
                var m = source.CompositionTarget.TransformToDevice;
                _dpiScaleX = m.M11 > 0 ? m.M11 : 1.0;
                _dpiScaleY = m.M22 > 0 ? m.M22 : 1.0;
            }

            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                Win32.SetWindowPos(hwnd, Win32.HWND_TOPMOST,
                    _virtLeftPx, _virtTopPx, _virtWidthPx, _virtHeightPx,
                    Win32.SWP_SHOWWINDOW | Win32.SWP_NOOWNERZORDER);
            }

            _canvasWidthDip = ActualWidth > 0 ? ActualWidth : (_virtWidthPx / Math.Max(0.5, _dpiScaleX));
            _canvasHeightDip = ActualHeight > 0 ? ActualHeight : (_virtHeightPx / Math.Max(0.5, _dpiScaleY));

            Activate();
            Focus();

            HintBanner.UpdateLayout();
            var (sx, sy) = GetEffectiveScale();
            var monitors = Win32.GetMonitors();
            Win32.MonitorDisplayInfo? activeMon = null;
            if (Win32.GetCursorPos(out var cur))
            {
                activeMon = monitors.Find(m =>
                    cur.X >= m.Bounds.Left && cur.X < m.Bounds.Right &&
                    cur.Y >= m.Bounds.Top && cur.Y < m.Bounds.Bottom);
            }
            activeMon ??= monitors.Find(m => m.IsPrimary) ?? (monitors.Count > 0 ? monitors[0] : null);

            double hintLeft;
            double hintTop = 24;
            if (activeMon != null)
            {
                double monLeftDip = (activeMon.Bounds.Left - _virtLeftPx) / sx;
                double monTopDip = (activeMon.Bounds.Top - _virtTopPx) / sy;
                double monWidthDip = activeMon.Bounds.Width / sx;
                hintLeft = monLeftDip + (monWidthDip - HintBanner.ActualWidth) / 2.0;
                hintTop = monTopDip + 24;
            }
            else
            {
                double primaryWidthDip = SystemParameters.PrimaryScreenWidth;
                double primaryOriginX = Math.Max(0, -_virtLeftPx / sx);
                hintLeft = primaryOriginX + (primaryWidthDip - HintBanner.ActualWidth) / 2.0;
            }

            double maxHintLeft = Math.Max(16, _canvasWidthDip - HintBanner.ActualWidth - 16);
            Canvas.SetLeft(HintBanner, Math.Clamp(hintLeft, 16, maxHintLeft));
            Canvas.SetTop(HintBanner, Math.Clamp(hintTop, 12, Math.Max(12, _canvasHeightDip - HintBanner.ActualHeight - 12)));

            UpdateDimGeometry();

            Dispatcher.BeginInvoke(new Action(() =>
            {
                var h = new WindowInteropHelper(this).Handle;
                if (h != IntPtr.Zero)
                {
                    Win32.SetWindowPos(h, Win32.HWND_TOPMOST,
                        _virtLeftPx, _virtTopPx, _virtWidthPx, _virtHeightPx,
                        Win32.SWP_SHOWWINDOW | Win32.SWP_NOOWNERZORDER);
                }
                if (ActualWidth > 0 && ActualHeight > 0)
                {
                    _canvasWidthDip = ActualWidth;
                    _canvasHeightDip = ActualHeight;
                    UpdateDimGeometry();
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        private void UpdateDimGeometry()
        {
            double fullW = Math.Max(1, _canvasWidthDip);
            double fullH = Math.Max(1, _canvasHeightDip);

            if (!_hasSelection || _selectionRect.Width < 1 || _selectionRect.Height < 1)
            {
                Canvas.SetLeft(DimTop, 0);
                Canvas.SetTop(DimTop, 0);
                DimTop.Width = fullW;
                DimTop.Height = fullH;
                DimBottom.Width = DimBottom.Height = 0;
                DimLeft.Width = DimLeft.Height = 0;
                DimRight.Width = DimRight.Height = 0;
                return;
            }

            double l = _selectionRect.Left;
            double t = _selectionRect.Top;
            double r = _selectionRect.Right;
            double b = _selectionRect.Bottom;
            double selH = Math.Max(0, b - t);

            Canvas.SetLeft(DimTop, 0);
            Canvas.SetTop(DimTop, 0);
            DimTop.Width = fullW;
            DimTop.Height = Math.Max(0, t);

            Canvas.SetLeft(DimBottom, 0);
            Canvas.SetTop(DimBottom, b);
            DimBottom.Width = fullW;
            DimBottom.Height = Math.Max(0, fullH - b);

            Canvas.SetLeft(DimLeft, 0);
            Canvas.SetTop(DimLeft, t);
            DimLeft.Width = Math.Max(0, l);
            DimLeft.Height = selH;

            Canvas.SetLeft(DimRight, r);
            Canvas.SetTop(DimRight, t);
            DimRight.Width = Math.Max(0, fullW - r);
            DimRight.Height = selH;
        }

        private void UpdateSelectionVisuals(bool showToolbarAndHandles)
        {
            if (!_hasSelection || _selectionRect.Width < 1 || _selectionRect.Height < 1)
            {
                SelectionBorder.Visibility = Visibility.Collapsed;
                SizeBadgeBorder.Visibility = Visibility.Collapsed;
                ActionToolbarBorder.Visibility = Visibility.Collapsed;
                SetHandlesVisibility(Visibility.Collapsed);
                AnnotationCanvas.Clip = null;
                UpdateDimGeometry();
                return;
            }

            UpdateDimGeometry();

            SelectionBorder.Visibility = Visibility.Visible;
            SelectionBorder.Width = _selectionRect.Width;
            SelectionBorder.Height = _selectionRect.Height;
            Canvas.SetLeft(SelectionBorder, _selectionRect.Left);
            Canvas.SetTop(SelectionBorder, _selectionRect.Top);

            if (showToolbarAndHandles || AnnotationCanvas.Children.Count > 0)
            {
                AnnotationCanvas.Clip = new RectangleGeometry(_selectionRect);
            }
            else if (AnnotationCanvas.Clip != null)
            {
                AnnotationCanvas.Clip = null;
            }

            var (sx, sy) = GetEffectiveScale();
            int physW = Math.Max(1, (int)Math.Round(_selectionRect.Width * sx));
            int physH = Math.Max(1, (int)Math.Round(_selectionRect.Height * sy));
            if (physW != _lastBadgeW || physH != _lastBadgeH)
            {
                _lastBadgeW = physW;
                _lastBadgeH = physH;
                SizeBadgeText.Text = $"{physW} × {physH}";
            }
            SizeBadgeBorder.Visibility = Visibility.Visible;

            double badgeW = SizeBadgeBorder.ActualWidth > 0 ? SizeBadgeBorder.ActualWidth : 80.0;
            double badgeH = SizeBadgeBorder.ActualHeight > 0 ? SizeBadgeBorder.ActualHeight : 22.0;
            double badgeTop = _selectionRect.Top - badgeH - 6;
            if (badgeTop < 6) badgeTop = _selectionRect.Top + 6;
            double badgeLeft = Math.Clamp(_selectionRect.Left, 6, Math.Max(6, _canvasWidthDip - badgeW - 6));
            Canvas.SetLeft(SizeBadgeBorder, badgeLeft);
            Canvas.SetTop(SizeBadgeBorder, badgeTop);

            bool showHandles = showToolbarAndHandles && _mode == CaptureOverlayMode.Region && _activeTool == AnnotationTool.None;
            if (showHandles)
            {
                PositionHandles();
                SetHandlesVisibility(Visibility.Visible);
            }
            else
            {
                SetHandlesVisibility(Visibility.Collapsed);
            }

            if (showToolbarAndHandles && _mode == CaptureOverlayMode.Region)
            {
                ActionToolbarBorder.Visibility = Visibility.Visible;
                ActionToolbarBorder.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
                ActionToolbarBorder.UpdateLayout();
                double tbW = ActionToolbarBorder.ActualWidth > 10
                    ? ActionToolbarBorder.ActualWidth
                    : (ActionToolbarBorder.DesiredSize.Width > 10 ? ActionToolbarBorder.DesiredSize.Width : 440.0);
                double tbH = ActionToolbarBorder.ActualHeight > 10
                    ? ActionToolbarBorder.ActualHeight
                    : (ActionToolbarBorder.DesiredSize.Height > 10 ? ActionToolbarBorder.DesiredSize.Height : 38.0);

                var monDip = GetMonitorDipBoundsForPoint(
                    new Point((_selectionRect.Left + _selectionRect.Right) * 0.5, (_selectionRect.Top + _selectionRect.Bottom) * 0.5),
                    sx, sy);

                double maxTbLeft = Math.Max(monDip.Left + 8, monDip.Right - tbW - 8);
                double tbLeft = Math.Clamp(_selectionRect.Right - tbW, monDip.Left + 8, maxTbLeft);
                double tbTop = _selectionRect.Bottom + 8;
                if (tbTop + tbH > monDip.Bottom - 8)
                {
                    tbTop = _selectionRect.Top - tbH - 8;
                    if (tbTop < monDip.Top + 8)
                    {
                        double maxTbTop = Math.Max(monDip.Top + 8, monDip.Bottom - tbH - 8);
                        tbTop = Math.Clamp(_selectionRect.Bottom - tbH - 8, monDip.Top + 8, maxTbTop);
                    }
                }

                Canvas.SetLeft(ActionToolbarBorder, tbLeft);
                Canvas.SetTop(ActionToolbarBorder, tbTop);
            }
            else
            {
                ActionToolbarBorder.Visibility = Visibility.Collapsed;
            }
        }

        private Rect GetMonitorDipBoundsForPoint(Point dipPoint, double sx, double sy)
        {
            double fullW = Math.Max(1.0, _canvasWidthDip);
            double fullH = Math.Max(1.0, _canvasHeightDip);
            try
            {
                int physX = _virtLeftPx + (int)Math.Round(dipPoint.X * sx);
                int physY = _virtTopPx + (int)Math.Round(dipPoint.Y * sy);
                var monitors = Win32.GetMonitors();
                var mon = monitors.Find(m =>
                    physX >= m.Bounds.Left && physX < m.Bounds.Right &&
                    physY >= m.Bounds.Top && physY < m.Bounds.Bottom)
                    ?? monitors.Find(m => m.IsPrimary)
                    ?? (monitors.Count > 0 ? monitors[0] : null);

                if (mon != null)
                {
                    double l = Math.Clamp((mon.Bounds.Left - _virtLeftPx) / sx, 0, fullW);
                    double t = Math.Clamp((mon.Bounds.Top - _virtTopPx) / sy, 0, fullH);
                    double r = Math.Clamp((mon.Bounds.Right - _virtLeftPx) / sx, l + 1, fullW);
                    double b = Math.Clamp((mon.Bounds.Bottom - _virtTopPx) / sy, t + 1, fullH);
                    return new Rect(new Point(l, t), new Point(r, b));
                }
            }
            catch { }
            return new Rect(0, 0, fullW, fullH);
        }

        private void SetHandlesVisibility(Visibility vis)
        {
            H_NW.Visibility = vis;
            H_N.Visibility = vis;
            H_NE.Visibility = vis;
            H_E.Visibility = vis;
            H_SE.Visibility = vis;
            H_S.Visibility = vis;
            H_SW.Visibility = vis;
            H_W.Visibility = vis;
        }

        private void PositionHandles()
        {
            double l = _selectionRect.Left;
            double t = _selectionRect.Top;
            double r = _selectionRect.Right;
            double b = _selectionRect.Bottom;
            double cx = (l + r) * 0.5;
            double cy = (t + b) * 0.5;
            const double half = 4.5;

            PlaceHandle(H_NW, l - half, t - half);
            PlaceHandle(H_N, cx - half, t - half);
            PlaceHandle(H_NE, r - half, t - half);
            PlaceHandle(H_E, r - half, cy - half);
            PlaceHandle(H_SE, r - half, b - half);
            PlaceHandle(H_S, cx - half, b - half);
            PlaceHandle(H_SW, l - half, b - half);
            PlaceHandle(H_W, l - half, cy - half);
        }

        private static void PlaceHandle(UIElement el, double x, double y)
        {
            Canvas.SetLeft(el, x);
            Canvas.SetTop(el, y);
        }

        private string HitTestHandle(Point p)
        {
            if (!_hasSelection || _mode != CaptureOverlayMode.Region || _activeTool != AnnotationTool.None)
                return "";

            double l = _selectionRect.Left;
            double t = _selectionRect.Top;
            double r = _selectionRect.Right;
            double b = _selectionRect.Bottom;
            double cx = (l + r) * 0.5;
            double cy = (t + b) * 0.5;
            const double tol = 8.0;

            bool nearL = Math.Abs(p.X - l) <= tol;
            bool nearR = Math.Abs(p.X - r) <= tol;
            bool nearCx = Math.Abs(p.X - cx) <= tol;
            bool nearT = Math.Abs(p.Y - t) <= tol;
            bool nearB = Math.Abs(p.Y - b) <= tol;
            bool nearCy = Math.Abs(p.Y - cy) <= tol;

            if (nearL && nearT) return "NW";
            if (nearR && nearT) return "NE";
            if (nearL && nearB) return "SW";
            if (nearR && nearB) return "SE";
            if (nearCx && nearT) return "N";
            if (nearCx && nearB) return "S";
            if (nearL && nearCy) return "W";
            if (nearR && nearCy) return "E";
            return "";
        }

        private void UpdateHoverCursor(Point p)
        {
            if (_dragMode != DragMode.None) return;

            if (_hasSelection && _mode == CaptureOverlayMode.Region)
            {
                if (_activeTool != AnnotationTool.None)
                {
                    Cursor = _selectionRect.Contains(p) ? Cursors.Cross : Cursors.Arrow;
                    return;
                }

                string h = HitTestHandle(p);
                if (!string.IsNullOrEmpty(h))
                {
                    Cursor = h switch
                    {
                        "NW" or "SE" => Cursors.SizeNWSE,
                        "NE" or "SW" => Cursors.SizeNESW,
                        "N" or "S" => Cursors.SizeNS,
                        "E" or "W" => Cursors.SizeWE,
                        _ => Cursors.Cross
                    };
                    return;
                }

                if (_selectionRect.Contains(p))
                {
                    Cursor = Cursors.SizeAll;
                    return;
                }
            }

            Cursor = Cursors.Cross;
        }

        #region Mouse Interaction

        private void Overlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            Point p = e.GetPosition(SelectionUiCanvas);
            HintBanner.Visibility = Visibility.Collapsed;

            if (_hasSelection && _mode == CaptureOverlayMode.Region)
            {
                if (_activeTool != AnnotationTool.None && _selectionRect.Contains(p))
                {
                    StartAnnotationDraw(p);
                    return;
                }

                string handle = HitTestHandle(p);
                if (!string.IsNullOrEmpty(handle))
                {
                    _dragMode = DragMode.ResizeHandle;
                    _activeHandle = handle;
                    _dragStart = p;
                    _initialSelectionAtDrag = _selectionRect;
                    ActionToolbarBorder.Visibility = Visibility.Collapsed;
                    Mouse.Capture(this);
                    e.Handled = true;
                    return;
                }

                if (_selectionRect.Contains(p))
                {
                    var now = DateTime.UtcNow;
                    if ((now - _lastInnerClickUtc).TotalMilliseconds < 320 && _activeTool == AnnotationTool.None)
                    {
                        CommitResult(CaptureOverlayAction.Copied);
                        e.Handled = true;
                        return;
                    }
                    _lastInnerClickUtc = now;

                    _dragMode = DragMode.MoveSelection;
                    _dragStart = p;
                    _initialSelectionAtDrag = _selectionRect;
                    ActionToolbarBorder.Visibility = Visibility.Collapsed;
                    Mouse.Capture(this);
                    e.Handled = true;
                    return;
                }
            }

            // Start fresh selection
            ClearAnnotations();
            SelectTool(AnnotationTool.None);
            _dragMode = DragMode.NewSelection;
            _dragStart = p;
            _selectionRect = new Rect(p, p);
            _hasSelection = true;
            UpdateSelectionVisuals(false);
            Mouse.Capture(this);
            e.Handled = true;
        }

        private void EnsureRenderHook()
        {
            if (_renderHookAttached) return;
            CompositionTarget.Rendering += OnOverlayRenderFrame;
            _renderHookAttached = true;
        }

        private void DetachRenderHook()
        {
            if (!_renderHookAttached) return;
            CompositionTarget.Rendering -= OnOverlayRenderFrame;
            _renderHookAttached = false;
        }

        private void OnOverlayRenderFrame(object? sender, EventArgs e)
        {
            if (_selectionVisualDirty)
            {
                _selectionVisualDirty = false;
                UpdateSelectionVisuals(false);
            }
            else if (_dragMode == DragMode.None)
            {
                DetachRenderHook();
            }
        }

        private void Overlay_MouseMove(object sender, MouseEventArgs e)
        {
            Point p = e.GetPosition(SelectionUiCanvas);
            p = new Point(Math.Clamp(p.X, 0, _canvasWidthDip), Math.Clamp(p.Y, 0, _canvasHeightDip));

            if (_dragMode == DragMode.None)
            {
                UpdateHoverCursor(p);
                return;
            }

            if (_dragMode == DragMode.NewSelection)
            {
                _selectionRect = new Rect(_dragStart, p);
                _selectionVisualDirty = true;
                EnsureRenderHook();
            }
            else if (_dragMode == DragMode.MoveSelection)
            {
                double dx = p.X - _dragStart.X;
                double dy = p.Y - _dragStart.Y;
                double newLeft = Math.Clamp(_initialSelectionAtDrag.Left + dx, 0, Math.Max(0, _canvasWidthDip - _initialSelectionAtDrag.Width));
                double newTop = Math.Clamp(_initialSelectionAtDrag.Top + dy, 0, Math.Max(0, _canvasHeightDip - _initialSelectionAtDrag.Height));

                double shiftX = newLeft - _selectionRect.Left;
                double shiftY = newTop - _selectionRect.Top;
                _selectionRect = new Rect(newLeft, newTop, _initialSelectionAtDrag.Width, _initialSelectionAtDrag.Height);
                ShiftAnnotations(shiftX, shiftY);
                _selectionVisualDirty = true;
                EnsureRenderHook();
            }
            else if (_dragMode == DragMode.ResizeHandle)
            {
                double l = _initialSelectionAtDrag.Left;
                double t = _initialSelectionAtDrag.Top;
                double r = _initialSelectionAtDrag.Right;
                double b = _initialSelectionAtDrag.Bottom;

                if (_activeHandle.Contains('W')) l = Math.Min(p.X, r - 16);
                if (_activeHandle.Contains('E')) r = Math.Max(p.X, l + 16);
                if (_activeHandle.Contains('N')) t = Math.Min(p.Y, b - 16);
                if (_activeHandle.Contains('S')) b = Math.Max(p.Y, t + 16);

                _selectionRect = new Rect(new Point(l, t), new Point(r, b));
                _selectionVisualDirty = true;
                EnsureRenderHook();
            }
            else if (_dragMode == DragMode.Drawing)
            {
                ContinueAnnotationDraw(p);
            }
        }

        private void FinalizeSelectionAfterDrag(Point? releasePoint = null)
        {
            if (_isCommitted || _dragMode == DragMode.None) return;

            DetachRenderHook();
            _selectionVisualDirty = false;

            DragMode finishedMode = _dragMode;
            _dragMode = DragMode.None;

            if (finishedMode == DragMode.Drawing)
            {
                FinishAnnotationDraw(releasePoint ?? Mouse.GetPosition(SelectionUiCanvas));
                UpdateSelectionVisuals(true);
                SelectionUiCanvas.InvalidateVisual();
                InvalidateVisual();
                return;
            }

            if (finishedMode == DragMode.NewSelection && releasePoint.HasValue)
            {
                Point clamped = new(
                    Math.Clamp(releasePoint.Value.X, 0, _canvasWidthDip),
                    Math.Clamp(releasePoint.Value.Y, 0, _canvasHeightDip));
                _selectionRect = new Rect(_dragStart, clamped);
            }

            double minSize = _mode == CaptureOverlayMode.RecordRegion ? 20.0 : 6.0;
            if (_selectionRect.Width < minSize || _selectionRect.Height < minSize)
            {
                _hasSelection = false;
                _selectionRect = Rect.Empty;
                HintBanner.Visibility = Visibility.Visible;
                UpdateSelectionVisuals(false);
                SelectionUiCanvas.InvalidateVisual();
                return;
            }

            if (_mode == CaptureOverlayMode.Ocr)
            {
                CommitResult(CaptureOverlayAction.Ocr);
                return;
            }

            if (_mode == CaptureOverlayMode.RecordRegion)
            {
                CommitResult(CaptureOverlayAction.Record);
                return;
            }

            UpdateSelectionVisuals(true);
            SelectionUiCanvas.InvalidateVisual();
            InvalidateVisual();

            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_hasSelection && _dragMode == DragMode.None && _mode == CaptureOverlayMode.Region)
                {
                    UpdateSelectionVisuals(true);
                    SelectionUiCanvas.InvalidateVisual();
                }
            }), System.Windows.Threading.DispatcherPriority.Render);
        }

        private void Overlay_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_isCommitted || _dragMode == DragMode.None) return;

            Point releasePos = e.GetPosition(SelectionUiCanvas);
            if (_dragMode == DragMode.Drawing)
            {
                FinalizeSelectionAfterDrag(releasePos);
                if (Mouse.Captured == this)
                    Mouse.Capture(null);
                e.Handled = true;
                return;
            }

            FinalizeSelectionAfterDrag(releasePos);
            if (Mouse.Captured == this)
                Mouse.Capture(null);
        }

        private void Overlay_LostMouseCapture(object sender, MouseEventArgs e)
        {
            if (_dragMode != DragMode.None && (Win32.GetAsyncKeyState(Win32.VK_LBUTTON) & 0x8000) == 0)
            {
                FinalizeSelectionAfterDrag();
            }
        }

        private void Overlay_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_hasSelection && _mode == CaptureOverlayMode.Region && _dragMode == DragMode.None)
            {
                ClearAnnotations();
                SelectTool(AnnotationTool.None);
                _hasSelection = false;
                _selectionRect = Rect.Empty;
                HintBanner.Visibility = Visibility.Visible;
                UpdateSelectionVisuals(false);
                e.Handled = true;
                return;
            }

            CancelAndClose();
            e.Handled = true;
        }

        private void Toolbar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => e.Handled = true;
        private void Toolbar_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) => e.Handled = true;

        #endregion

        #region Annotations

        private void ClearAnnotations()
        {
            AnnotationCanvas.Children.Clear();
            _undoStack.Clear();
            BlurDraftRect.Visibility = Visibility.Collapsed;
        }

        private void ShiftAnnotations(double dx, double dy)
        {
            if (Math.Abs(dx) < 0.01 && Math.Abs(dy) < 0.01) return;
            foreach (UIElement child in AnnotationCanvas.Children)
            {
                double x = Canvas.GetLeft(child);
                double y = Canvas.GetTop(child);
                Canvas.SetLeft(child, (double.IsNaN(x) ? 0.0 : x) + dx);
                Canvas.SetTop(child, (double.IsNaN(y) ? 0.0 : y) + dy);
            }
        }

        private void StartAnnotationDraw(Point p)
        {
            _dragMode = DragMode.Drawing;
            _dragStart = p;
            var brush = UiBrushes.Get(_drawColor);

            switch (_activeTool)
            {
                case AnnotationTool.Pen:
                    _activePolyline = new Polyline
                    {
                        Stroke = brush,
                        StrokeThickness = 3.0,
                        StrokeStartLineCap = PenLineCap.Round,
                        StrokeEndLineCap = PenLineCap.Round,
                        StrokeLineJoin = PenLineJoin.Round
                    };
                    _activePolyline.Points.Add(p);
                    Canvas.SetLeft(_activePolyline, 0);
                    Canvas.SetTop(_activePolyline, 0);
                    AnnotationCanvas.Children.Add(_activePolyline);
                    _activeAnnotationElement = _activePolyline;
                    break;

                case AnnotationTool.Rect:
                    var rect = new Rectangle
                    {
                        Stroke = brush,
                        StrokeThickness = 2.8,
                        RadiusX = 3,
                        RadiusY = 3,
                        Width = 0,
                        Height = 0
                    };
                    Canvas.SetLeft(rect, p.X);
                    Canvas.SetTop(rect, p.Y);
                    AnnotationCanvas.Children.Add(rect);
                    _activeAnnotationElement = rect;
                    break;

                case AnnotationTool.Arrow:
                    _activeArrowGrid = new Grid();
                    Canvas.SetLeft(_activeArrowGrid, 0);
                    Canvas.SetTop(_activeArrowGrid, 0);
                    AnnotationCanvas.Children.Add(_activeArrowGrid);
                    _activeAnnotationElement = _activeArrowGrid;
                    break;

                case AnnotationTool.Blur:
                    BlurDraftRect.Width = 0;
                    BlurDraftRect.Height = 0;
                    Canvas.SetLeft(BlurDraftRect, p.X);
                    Canvas.SetTop(BlurDraftRect, p.Y);
                    BlurDraftRect.Visibility = Visibility.Visible;
                    _activeAnnotationElement = null;
                    break;
            }

            ActionToolbarBorder.Visibility = Visibility.Collapsed;
            Mouse.Capture(this);
        }

        private void ContinueAnnotationDraw(Point p)
        {
            Point clamped = new(
                Math.Clamp(p.X, _selectionRect.Left, _selectionRect.Right),
                Math.Clamp(p.Y, _selectionRect.Top, _selectionRect.Bottom));

            switch (_activeTool)
            {
                case AnnotationTool.Pen:
                    _activePolyline?.Points.Add(clamped);
                    break;

                case AnnotationTool.Rect:
                    if (_activeAnnotationElement is Rectangle rect)
                    {
                        var r = new Rect(_dragStart, clamped);
                        Canvas.SetLeft(rect, r.Left);
                        Canvas.SetTop(rect, r.Top);
                        rect.Width = r.Width;
                        rect.Height = r.Height;
                    }
                    break;

                case AnnotationTool.Arrow:
                    if (_activeArrowGrid != null)
                    {
                        UpdateArrowVisual(_activeArrowGrid, _dragStart, clamped, UiBrushes.Get(_drawColor));
                    }
                    break;

                case AnnotationTool.Blur:
                    var br = new Rect(_dragStart, clamped);
                    Canvas.SetLeft(BlurDraftRect, br.Left);
                    Canvas.SetTop(BlurDraftRect, br.Top);
                    BlurDraftRect.Width = br.Width;
                    BlurDraftRect.Height = br.Height;
                    break;
            }
        }

        private void FinishAnnotationDraw(Point p)
        {
            Point clamped = new(
                Math.Clamp(p.X, _selectionRect.Left, _selectionRect.Right),
                Math.Clamp(p.Y, _selectionRect.Top, _selectionRect.Bottom));

            if (_activeTool == AnnotationTool.Blur)
            {
                BlurDraftRect.Visibility = Visibility.Collapsed;
                var blurDipRect = new Rect(_dragStart, clamped);
                if (blurDipRect.Width >= 6 && blurDipRect.Height >= 6)
                {
                    var mosaicImg = CreateMosaicElement(blurDipRect);
                    if (mosaicImg != null)
                    {
                        AnnotationCanvas.Children.Add(mosaicImg);
                        _undoStack.Push(mosaicImg);
                    }
                }
            }
            else if (_activeAnnotationElement != null)
            {
                bool keep = _activeTool switch
                {
                    AnnotationTool.Pen => _activePolyline != null && _activePolyline.Points.Count > 1,
                    AnnotationTool.Rect => _activeAnnotationElement is Rectangle r && r.Width >= 4 && r.Height >= 4,
                    AnnotationTool.Arrow => (_dragStart - clamped).Length >= 8,
                    _ => false
                };

                if (keep)
                {
                    _undoStack.Push(_activeAnnotationElement);
                }
                else
                {
                    AnnotationCanvas.Children.Remove(_activeAnnotationElement);
                }
            }

            _activeAnnotationElement = null;
            _activePolyline = null;
            _activeArrowGrid = null;
        }

        private static void UpdateArrowVisual(Grid container, Point start, Point end, SolidColorBrush brush)
        {
            container.Children.Clear();
            double dx = end.X - start.X;
            double dy = end.Y - start.Y;
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 3) return;

            double ux = dx / len;
            double uy = dy / len;
            double headLen = Math.Min(18.0, Math.Max(10.0, len * 0.25));
            double headHalfW = headLen * 0.48;

            Point basePt = new(end.X - ux * (headLen * 0.7), end.Y - uy * (headLen * 0.7));
            Point wing1 = new(end.X - ux * headLen + uy * headHalfW, end.Y - uy * headLen - ux * headHalfW);
            Point wing2 = new(end.X - ux * headLen - uy * headHalfW, end.Y - uy * headLen + ux * headHalfW);

            container.Children.Add(new Line
            {
                X1 = start.X,
                Y1 = start.Y,
                X2 = basePt.X,
                Y2 = basePt.Y,
                Stroke = brush,
                StrokeThickness = 3.2,
                StrokeStartLineCap = PenLineCap.Round
            });

            container.Children.Add(new Polygon
            {
                Fill = brush,
                Points = new PointCollection { end, wing1, wing2 }
            });
        }

        private UIElement? CreateMosaicElement(Rect dipRect)
        {
            if (_frozenBitmap == null) return null;
            try
            {
                Int32Rect phys = DipRectToPhysicalRect(dipRect);
                if (phys.Width < 4 || phys.Height < 4) return null;

                var crop = new CroppedBitmap(_frozenBitmap, phys);
                int smallW = Math.Clamp(phys.Width / 14, 2, 120);
                int smallH = Math.Clamp(phys.Height / 14, 2, 120);
                var tiny = new TransformedBitmap(crop, new ScaleTransform((double)smallW / phys.Width, (double)smallH / phys.Height));
                tiny.Freeze();

                var img = new System.Windows.Controls.Image
                {
                    Width = dipRect.Width,
                    Height = dipRect.Height,
                    Source = tiny,
                    Stretch = Stretch.Fill
                };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
                Canvas.SetLeft(img, dipRect.Left);
                Canvas.SetTop(img, dipRect.Top);
                return img;
            }
            catch
            {
                return null;
            }
        }

        private void SelectTool(AnnotationTool tool)
        {
            _activeTool = _activeTool == tool ? AnnotationTool.None : tool;

            var activeBg = UiBrushes.Get(38, 42, 62);
            var activeBorder = UiBrushes.Get(_accentColor);

            void StyleBtn(Button btn, bool active)
            {
                btn.Background = active ? activeBg : Brushes.Transparent;
                btn.BorderBrush = active ? activeBorder : Brushes.Transparent;
            }

            StyleBtn(ToolArrowBtn, _activeTool == AnnotationTool.Arrow);
            StyleBtn(ToolRectBtn, _activeTool == AnnotationTool.Rect);
            StyleBtn(ToolPenBtn, _activeTool == AnnotationTool.Pen);
            StyleBtn(ToolBlurBtn, _activeTool == AnnotationTool.Blur);

            if (_hasSelection)
            {
                UpdateSelectionVisuals(true);
            }
        }

        private void ToolArrow_Click(object sender, RoutedEventArgs e) => SelectTool(AnnotationTool.Arrow);
        private void ToolRect_Click(object sender, RoutedEventArgs e) => SelectTool(AnnotationTool.Rect);
        private void ToolPen_Click(object sender, RoutedEventArgs e) => SelectTool(AnnotationTool.Pen);
        private void ToolBlur_Click(object sender, RoutedEventArgs e) => SelectTool(AnnotationTool.Blur);

        private void ToolUndo_Click(object sender, RoutedEventArgs e)
        {
            if (_undoStack.Count > 0)
            {
                var last = _undoStack.Pop();
                AnnotationCanvas.Children.Remove(last);
            }
        }

        private void ColorDot_Click(object sender, MouseButtonEventArgs e)
        {
            if (sender is Border dot && dot.Tag is string hex)
            {
                try
                {
                    if (System.Windows.Media.ColorConverter.ConvertFromString(hex) is Color c)
                    {
                        _drawColor = c;
                    }
                }
                catch { }

                var dots = new[] { ColorDot0, ColorDot1, ColorDot2, ColorDot3, ColorDot4 };
                foreach (var d in dots)
                {
                    d.BorderBrush = ReferenceEquals(d, dot) ? Brushes.White : Brushes.Transparent;
                }
                e.Handled = true;
            }
        }

        #endregion

        #region Cropping & Final Output

        private Int32Rect DipRectToPhysicalRect(Rect dipRect)
        {
            if (_frozenBitmap == null) return Int32Rect.Empty;

            var (sx, sy) = GetEffectiveScale();
            int x = (int)Math.Round(dipRect.Left * sx);
            int y = (int)Math.Round(dipRect.Top * sy);
            int w = (int)Math.Round(dipRect.Width * sx);
            int h = (int)Math.Round(dipRect.Height * sy);

            x = Math.Clamp(x, 0, Math.Max(0, _frozenBitmap.PixelWidth - 2));
            y = Math.Clamp(y, 0, Math.Max(0, _frozenBitmap.PixelHeight - 2));
            w = Math.Clamp(w, 2, _frozenBitmap.PixelWidth - x);
            h = Math.Clamp(h, 2, _frozenBitmap.PixelHeight - y);

            return new Int32Rect(x, y, w, h);
        }

        private BitmapSource? BuildFinalAnnotatedBitmap(Int32Rect physRect)
        {
            if (_frozenBitmap == null || physRect.Width < 2 || physRect.Height < 2)
                return null;

            var baseCrop = new CroppedBitmap(_frozenBitmap, physRect);
            baseCrop.Freeze();

            if (AnnotationCanvas.Children.Count == 0)
                return baseCrop;

            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawImage(baseCrop, new Rect(0, 0, physRect.Width, physRect.Height));

                var visualBrush = new VisualBrush(AnnotationCanvas)
                {
                    ViewboxUnits = BrushMappingMode.Absolute,
                    Viewbox = _selectionRect,
                    Stretch = Stretch.Fill
                };
                dc.DrawRectangle(visualBrush, null, new Rect(0, 0, physRect.Width, physRect.Height));
            }

            var rtb = new RenderTargetBitmap(physRect.Width, physRect.Height, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }

        private void CommitResult(CaptureOverlayAction action)
        {
            if (_isCommitted) return;

            if (!_hasSelection || _selectionRect.Width < 4 || _selectionRect.Height < 4)
            {
                CancelAndClose();
                return;
            }

            _isCommitted = true;

            try
            {
                Int32Rect physLocalRect = DipRectToPhysicalRect(_selectionRect);
                Int32Rect desktopPhysRect = new(
                    _virtLeftPx + physLocalRect.X,
                    _virtTopPx + physLocalRect.Y,
                    physLocalRect.Width,
                    physLocalRect.Height);

                var (sx, sy) = GetEffectiveScale();
                double screenOriginDipX = _virtLeftPx / sx;
                double screenOriginDipY = _virtTopPx / sy;
                Rect desktopDipBounds = new(
                    screenOriginDipX + _selectionRect.Left,
                    screenOriginDipY + _selectionRect.Top,
                    _selectionRect.Width,
                    _selectionRect.Height);

                BitmapSource? finalBmp = action == CaptureOverlayAction.Record
                    ? null
                    : BuildFinalAnnotatedBitmap(physLocalRect);

                string? savedPath = null;
                if (action == CaptureOverlayAction.Saved && finalBmp != null)
                {
                    try
                    {
                        Directory.CreateDirectory(_screenshotsFolder);
                        savedPath = Path.Combine(_screenshotsFolder, $"Снимок экрана {DateTime.Now:yyyy-MM-dd HH.mm.ss}.png");
                        var enc = new PngBitmapEncoder();
                        enc.Frames.Add(BitmapFrame.Create(finalBmp));
                        using var fs = File.Create(savedPath);
                        enc.Save(fs);
                    }
                    catch { }
                }

                Result = new CaptureOverlayResult
                {
                    Action = action,
                    CroppedBitmap = finalBmp,
                    SelectedDipBounds = desktopDipBounds,
                    SelectedPhysicalRect = desktopPhysRect,
                    SavedFilePath = savedPath
                };
            }
            catch
            {
                Result = new CaptureOverlayResult { Action = CaptureOverlayAction.Cancelled };
            }
            finally
            {
                Hide();
                try { Close(); } catch { }
            }
        }

        private void CancelAndClose()
        {
            if (_isCommitted) return;
            _isCommitted = true;
            Result = new CaptureOverlayResult { Action = CaptureOverlayAction.Cancelled };
            Hide();
            try { Close(); } catch { }
        }

        protected override void OnClosed(EventArgs e)
        {
            DetachRenderHook();
            try { _hwndSource?.RemoveHook(OverlayWndProc); } catch { }
            _hwndSource = null;
            if (Mouse.Captured == this)
            {
                Mouse.Capture(null);
            }
            FrozenScreenImage.Source = null;
            _frozenBitmap = null;
            AnnotationCanvas.Children.Clear();
            _undoStack.Clear();
            base.OnClosed(e);
        }

        private void ActionCopy_Click(object sender, RoutedEventArgs e) => CommitResult(CaptureOverlayAction.Copied);
        private void ActionSave_Click(object sender, RoutedEventArgs e) => CommitResult(CaptureOverlayAction.Saved);
        private void ActionPin_Click(object sender, RoutedEventArgs e) => CommitResult(CaptureOverlayAction.Pin);
        private void ActionOcr_Click(object sender, RoutedEventArgs e) => CommitResult(CaptureOverlayAction.Ocr);
        private void ActionRecord_Click(object sender, RoutedEventArgs e) => CommitResult(CaptureOverlayAction.Record);
        private void ActionCancel_Click(object sender, RoutedEventArgs e) => CancelAndClose();

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                CancelAndClose();
                e.Handled = true;
                return;
            }

            if (!_hasSelection || _mode != CaptureOverlayMode.Region) return;

            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            if (e.Key == Key.Z && ctrl)
            {
                ToolUndo_Click(this, new RoutedEventArgs());
                e.Handled = true;
            }
            else if (e.Key == Key.Enter || (e.Key == Key.C && ctrl))
            {
                CommitResult(CaptureOverlayAction.Copied);
                e.Handled = true;
            }
            else if (e.Key == Key.S && ctrl)
            {
                CommitResult(CaptureOverlayAction.Saved);
                e.Handled = true;
            }
            else if (e.Key == Key.P)
            {
                CommitResult(CaptureOverlayAction.Pin);
                e.Handled = true;
            }
            else if (e.Key == Key.T)
            {
                CommitResult(CaptureOverlayAction.Ocr);
                e.Handled = true;
            }
        }

        #endregion
    }
}
