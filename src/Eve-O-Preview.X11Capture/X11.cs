using System.Runtime.InteropServices;

namespace EveOPreview.X11Capture;

internal static class X11
{
    private const string Core = "libX11.so.6", Composite = "libXcomposite.so.1", Render = "libXrender.so.1";

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int XErrorHandler(nint display, nint error);

    [StructLayout(LayoutKind.Sequential)]
    internal struct WindowAttributes
    {
        internal int X, Y, Width, Height, BorderWidth, Depth;
        internal nint Visual;
        internal nuint Root;
        internal int Class, BitGravity, WinGravity, BackingStore;
        internal nuint BackingPlanes, BackingPixel;
        internal int SaveUnder;
        internal nuint Colormap;
        internal int MapInstalled, MapState;
        internal nint AllEventMasks, YourEventMask, DoNotPropagateMask;
        internal int OverrideRedirect;
        internal nint Screen;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PictureTransform
    {
        internal int ScaleX, XY, OffsetX, YX, ScaleY, OffsetY, WX, WY, ScaleW;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ClientMessage
    {
        internal int Type;
        internal nuint Serial;
        internal int SendEvent;
        internal nint Display;
        internal nuint Window, MessageType;
        internal int Format;
        internal nint Source, Timestamp, ActiveWindow, Unused1, Unused2;
    }

    // XEvent reserves 24 C longs on the Linux x64 host.
    [StructLayout(LayoutKind.Explicit, Size = 192)]
    internal struct Event
    {
        [FieldOffset(0)] internal ClientMessage Message;
    }

    // Prefix of XImage through bits_per_pixel.
    [StructLayout(LayoutKind.Sequential)]
    internal struct ImageHeader
    {
        internal int Width, Height, XOffset, Format;
        internal nint Data;
        internal int ByteOrder, BitmapUnit, BitmapBitOrder, BitmapPad, Depth, BytesPerLine, BitsPerPixel;
    }

    [DllImport(Core)] internal static extern nint XOpenDisplay(nint name);
    [DllImport(Core)] internal static extern int XCloseDisplay(nint display);
    [DllImport(Core)] internal static extern nint XSetErrorHandler(XErrorHandler handler);
    [DllImport(Core)] internal static extern nint XSetErrorHandler(nint handler);
    [DllImport(Core)] internal static extern int XSync(nint display, int discard);
    [DllImport(Core)] internal static extern int XFlush(nint display);
    [DllImport(Core)] internal static extern int XGetWindowAttributes(nint display, nuint window, out WindowAttributes attributes);
    [DllImport(Core)] internal static extern nuint XCreatePixmap(nint display, nuint drawable, uint width, uint height, uint depth);
    [DllImport(Core)] internal static extern int XFreePixmap(nint display, nuint pixmap);
    [DllImport(Core)] internal static extern nint XGetImage(nint display, nuint drawable, int x, int y, uint width, uint height, nuint planes, int format);
    [DllImport(Core)] internal static extern int XDestroyImage(nint image);
    [DllImport(Core)] internal static extern nuint XInternAtom(nint display, string name, int onlyIfExists);
    [DllImport(Core)] internal static extern int XSendEvent(nint display, nuint window, int propagate, nint eventMask, ref Event message);

    [DllImport(Composite)] internal static extern int XCompositeQueryVersion(nint display, out int major, out int minor);
    [DllImport(Composite)] internal static extern nuint XCompositeNameWindowPixmap(nint display, nuint window);
    [DllImport(Composite)] internal static extern void XCompositeRedirectWindow(nint display, nuint window, int update);

    [DllImport(Render)] internal static extern int XRenderQueryVersion(nint display, out int major, out int minor);
    [DllImport(Render)] internal static extern nint XRenderFindStandardFormat(nint display, int format);
    [DllImport(Render)] internal static extern nint XRenderFindVisualFormat(nint display, nint visual);
    [DllImport(Render)] internal static extern nuint XRenderCreatePicture(nint display, nuint drawable, nint format, nuint mask, nint attributes);
    [DllImport(Render)] internal static extern void XRenderSetPictureTransform(nint display, nuint picture, ref PictureTransform transform);
    [DllImport(Render)] internal static extern void XRenderSetPictureFilter(nint display, nuint picture, string filter, nint parameters, int count);
    [DllImport(Render)] internal static extern void XRenderComposite(nint display, int operation, nuint source, nuint mask, nuint destination,
        int sourceX, int sourceY, int maskX, int maskY, int destinationX, int destinationY, uint width, uint height);
    [DllImport(Render)] internal static extern void XRenderFreePicture(nint display, nuint picture);
}
