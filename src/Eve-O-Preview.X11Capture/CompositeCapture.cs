using System.Runtime.InteropServices;
using static EveOPreview.X11Capture.X11;

namespace EveOPreview.X11Capture;

internal sealed class CompositeCapture : IDisposable
{
    private const int Automatic = 0, Viewable = 2, ZPixmap = 2, Rgb24 = 1, CopySource = 1;
    private readonly nint _display;
    private readonly nint _rgb24;
    private readonly XErrorHandler _errorHandler;
    private readonly nint _previousErrorHandler;
    private bool _xError;

    internal CompositeCapture()
    {
        _display = XOpenDisplay(0);
        if (_display == 0) throw new InvalidOperationException("Could not open DISPLAY. Launch from the same X11/XWayland session as Wine.");

        // This helper owns its Xlib connection and handles requests serially. XIDs can
        // vanish during a capture, so record protocol errors instead of exiting Xlib.
        _errorHandler = (_, _) => { _xError = true; return 0; };
        _previousErrorHandler = XSetErrorHandler(_errorHandler);
        try
        {
            if (XCompositeQueryVersion(_display, out int major, out int minor) == 0 || (major == 0 && minor < 2))
                throw new InvalidOperationException("The display needs XComposite 0.2 or later.");
            if (XRenderQueryVersion(_display, out _, out _) == 0 || (_rgb24 = XRenderFindStandardFormat(_display, Rgb24)) == 0)
                throw new InvalidOperationException("The display needs XRender with an RGB24 format.");
        }
        catch
        {
            XCloseDisplay(_display);
            XSetErrorHandler(_previousErrorHandler);
            throw;
        }
    }

    internal readonly record struct Frame(int Width, int Height, byte[] Pixels);

    internal bool RequestActivation(uint window)
    {
        if (window == 0 || XGetWindowAttributes(_display, window, out var attrs) == 0 || attrs.Root == window)
            return false;
        nuint activeWindow = XInternAtom(_display, "_NET_ACTIVE_WINDOW", onlyIfExists: 1);
        if (activeWindow == 0) return false;

        const int ClientMessageType = 33, PagerSource = 2;
        const int SubstructureNotify = 1 << 19, SubstructureRedirect = 1 << 20;
        // A task switcher asks the window manager to activate the exact XID.
        var message = new Event
        {
            Message = new ClientMessage { Type = ClientMessageType, Display = _display, Window = window,
                MessageType = activeWindow, Format = 32, Source = PagerSource }
        };
        _xError = false;
        bool sent = XSendEvent(_display, attrs.Root, 0, SubstructureNotify | SubstructureRedirect, ref message) != 0;
        XSync(_display, 0);
        return sent && !_xError;
    }

    internal Frame? TryCapture(uint window, int maxWidth, int maxHeight)
    {
        if (window == 0 || maxWidth is < 1 or > CaptureProtocol.MaxDimension || maxHeight is < 1 or > CaptureProtocol.MaxDimension)
            return null;
        if (XGetWindowAttributes(_display, window, out var attrs) == 0 || attrs.MapState != Viewable
            || attrs.Root == window || attrs.Width <= 1 || attrs.Height <= 1) return null;
        nint format = XRenderFindVisualFormat(_display, attrs.Visual);
        if (format == 0) return null;

        // Verify the window has its own backing storage before reading its drawable.
        // This keeps occluding windows out of the capture.
        nuint source = NamePixmap(window);
        if (source == 0)
        {
            XCompositeRedirectWindow(_display, window, Automatic);
            XSync(_display, 0);
            source = NamePixmap(window);
            if (source == 0) return null;
        }

        try
        {
            // Match the thumbnail canvas, which fills its configured bounds.
            int width = Math.Min(maxWidth, attrs.Width);
            int height = Math.Min(maxHeight, attrs.Height);
            // Let XRender resolve the drawable at composite time. DXVK's Present
            // flip may replace the backing pixmap between naming and sampling it.
            return ScaleAndRead(window, format, attrs, width, height);
        }
        finally
        {
            XFreePixmap(_display, source);
            XFlush(_display);
        }
    }

    private nuint NamePixmap(uint window)
    {
        _xError = false;
        nuint pixmap = XCompositeNameWindowPixmap(_display, window);
        XSync(_display, 0);
        return _xError ? 0 : pixmap;
    }

    private Frame? ScaleAndRead(nuint drawable, nint format, WindowAttributes attrs, int width, int height)
    {
        nuint target = XCreatePixmap(_display, attrs.Root, (uint)width, (uint)height, 24);
        nuint sourcePicture = XRenderCreatePicture(_display, drawable, format, 0, 0);
        nuint targetPicture = XRenderCreatePicture(_display, target, _rgb24, 0, 0);
        try
        {
            if (attrs.Width > width * 2 || attrs.Height > height * 2)
                Downsample(sourcePicture, targetPicture, attrs, width, height);
            else
                ScalePicture(sourcePicture, targetPicture, attrs.Width, attrs.Height, width, height);

            // Read back only the thumbnail-sized pixmap. The root is used solely
            // to allocate it on the right screen and is never read as a source.
            nint image = XGetImage(_display, target, 0, 0, (uint)width, (uint)height, nuint.MaxValue, ZPixmap);
            if (image == 0) return null;
            try
            {
                if (_xError) return null;
                var buffer = Marshal.PtrToStructure<ImageHeader>(image);
                int stride = width * CaptureProtocol.BytesPerPixel;
                if (buffer.ByteOrder != 0 || buffer.BitsPerPixel != 32 || buffer.BytesPerLine != stride) return null;
                var pixels = new byte[stride * height];
                Marshal.Copy(buffer.Data, pixels, 0, pixels.Length);
                uint colors = 0;
                foreach (ref uint pixel in MemoryMarshal.Cast<byte, uint>(pixels.AsSpan()))
                {
                    colors |= pixel;
                    // XRender's RGB24 has an unused high byte. Send explicit opaque BGRA.
                    pixel |= 0xff000000;
                }
                return (colors & 0x00ffffff) != 0 ? new Frame(width, height, pixels) : null;
            }
            finally { XDestroyImage(image); }
        }
        finally
        {
            XRenderFreePicture(_display, targetPicture);
            XRenderFreePicture(_display, sourcePicture);
            XFreePixmap(_display, target);
        }
    }

    private void Downsample(nuint source, nuint target, WindowAttributes attrs, int width, int height)
    {
        // A single bilinear lookup misses most source pixels at large scale ratios.
        // Use a server-side intermediate so only the final thumbnail crosses the socket.
        int middleWidth = Math.Min(Math.Min(attrs.Width, width * 2), CaptureProtocol.MaxDimension);
        int middleHeight = Math.Min(Math.Min(attrs.Height, height * 2), CaptureProtocol.MaxDimension);
        nuint pixmap = XCreatePixmap(_display, attrs.Root, (uint)middleWidth, (uint)middleHeight, 24);
        nuint picture = XRenderCreatePicture(_display, pixmap, _rgb24, 0, 0);
        try
        {
            ScalePicture(source, picture, attrs.Width, attrs.Height, middleWidth, middleHeight);
            ScalePicture(picture, target, middleWidth, middleHeight, width, height);
        }
        finally
        {
            XRenderFreePicture(_display, picture);
            XFreePixmap(_display, pixmap);
        }
    }

    private void ScalePicture(nuint source, nuint target, int sourceWidth, int sourceHeight, int width, int height)
    {
        var transform = new PictureTransform
        {
            ScaleX = (int)((long)sourceWidth * 65536 / width),
            ScaleY = (int)((long)sourceHeight * 65536 / height),
            ScaleW = 65536
        };
        XRenderSetPictureTransform(_display, source, ref transform);
        XRenderSetPictureFilter(_display, source, "bilinear", 0, 0);
        XRenderComposite(_display, CopySource, source, 0, target, 0, 0, 0, 0, 0, 0, (uint)width, (uint)height);
    }

    public void Dispose()
    {
        XCloseDisplay(_display);
        XSetErrorHandler(_previousErrorHandler);
        GC.KeepAlive(_errorHandler);
    }
}
