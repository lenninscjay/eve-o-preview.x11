using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using EveOPreview.Preview;
using EveOPreview.Services;
using EveOPreview.Services.Interop;

namespace EveOPreview.View.Rendering;

/// <summary>Captured previews retain one bitmap in an input-transparent Avalonia image.</summary>
public sealed class WindowsStaticPreviewBackend(
    IWindowManager windows, Canvas destination, Func<PreviewClientId, IntPtr> source) : IPreviewBackend
{
    public PreviewCapabilities Capabilities => PreviewCapabilities.CapturedImage;
    public IPreviewSession CreateSession(PreviewClientId client) => new Session(windows, destination, () => source(client));
    private sealed class Session : IPreviewSession
    {
        private readonly IWindowManager _windows;
        private readonly Canvas _destination;
        private readonly Func<IntPtr> _source;
        private readonly Image _image = new() { IsHitTestVisible = false, Stretch = Stretch.Fill };
        private readonly CancellationTokenSource _captureLifetime;
        private readonly DispatcherTimer _captureTimer;
        private PreviewRect _bounds;
        private TopLevel _topLevel;
        private Task _capture;
        private bool _disposed;
        public PreviewCapabilities Capabilities => PreviewCapabilities.CapturedImage;
        public Session(IWindowManager windows, Canvas destination, Func<IntPtr> source)
        {
            _windows = windows; _destination = destination; _source = source;
            if (WineX11Capture.IsEnabled)
            {
                RenderOptions.SetBitmapInterpolationMode(_image, BitmapInterpolationMode.HighQuality);
                // Frame delivery has its own cadence so discovery and input keep their existing schedules.
                _captureLifetime = new CancellationTokenSource();
                _captureTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1d / 30) };
                _captureTimer.Tick += CaptureTick;
            }
            destination.Children.Add(_image);
            _image.AttachedToVisualTree += Attached;
            _image.DetachedFromVisualTree += Detached;
            AttachRoot();
        }
        private void Attached(object sender, Avalonia.VisualTreeAttachmentEventArgs args) => AttachRoot();
        private void Detached(object sender, Avalonia.VisualTreeAttachmentEventArgs args)
        {
            _captureTimer?.Stop();
            if (_topLevel != null) _topLevel.ScalingChanged -= ScalingChanged;
            _topLevel = null;
        }
        private void AttachRoot()
        {
            var root = TopLevel.GetTopLevel(_destination);
            if (_topLevel == root) return;
            if (_topLevel != null) _topLevel.ScalingChanged -= ScalingChanged;
            _topLevel = root;
            if (_topLevel != null) _topLevel.ScalingChanged += ScalingChanged;
            ApplyBounds();
        }
        private void ScalingChanged(object sender, EventArgs args) => ApplyBounds();
        public void SetBounds(PreviewRect bounds)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _bounds = bounds; ApplyBounds();
        }
        private void ApplyBounds()
        {
            double scale = _topLevel?.RenderScaling ?? 1;
            Canvas.SetLeft(_image, _bounds.X / scale); Canvas.SetTop(_image, _bounds.Y / scale);
            _image.Width = Math.Max(0, _bounds.Width) / scale; _image.Height = Math.Max(0, _bounds.Height) / scale;
        }
        public void Refresh(bool maintenance)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_captureTimer != null)
            {
                if (!_captureTimer.IsEnabled && _topLevel?.IsVisible == true) _captureTimer.Start();
                return;
            }
            if (!maintenance) return;
            using var captured = _windows.GetStaticThumbnail(_source());
            if (captured == null) return;
            using var converted = captured is System.Drawing.Bitmap ? null : new System.Drawing.Bitmap(captured);
            ReplaceImage(WindowsBitmap.Copy(captured as System.Drawing.Bitmap ?? converted));
        }
        private void CaptureTick(object sender, EventArgs args)
        {
            if (_topLevel?.IsVisible != true)
            {
                _captureTimer.Stop();
                return;
            }
            // Drop timer ticks while a frame is pending so slow clients cannot queue stale frames.
            if (_capture == null || _capture.IsCompleted) _capture = RefreshX11Async(_captureLifetime.Token);
        }
        private async Task RefreshX11Async(CancellationToken stopping)
        {
            var window = WineX11Capture.GetSourceWindow(_source());
            var frame = await WineX11Capture.CaptureAsync(window, _bounds, stopping);
            if (!_disposed && _topLevel?.IsVisible == true && frame is { } captured && WineX11Capture.GetSourceWindow(_source()) == window)
                ReplaceImage(captured.ToBitmap());
        }
        private void ReplaceImage(Bitmap replacement)
        {
            var previous = _image.Source as Bitmap;
            _image.Source = replacement; previous?.Dispose();
        }
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_captureTimer != null)
            {
                _captureTimer.Stop();
                _captureTimer.Tick -= CaptureTick;
                _captureLifetime.Cancel();
                _captureLifetime.Dispose();
            }
            if (_topLevel != null) _topLevel.ScalingChanged -= ScalingChanged;
            _image.AttachedToVisualTree -= Attached; _image.DetachedFromVisualTree -= Detached;
            (_image.Source as Bitmap)?.Dispose(); _image.Source = null;
            _destination.Children.Remove(_image);
        }
    }
}
