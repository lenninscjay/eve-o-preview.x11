namespace EveOPreview.X11Capture;

// Little-endian request: token, XID, maximum dimensions. Reply: dimensions and opaque BGRA, or zero dimensions.
internal static class CaptureProtocol
{
    internal const string PortVariable = "EVEO_X11_CAPTURE_PORT";
    internal const string TokenVariable = "EVEO_X11_CAPTURE_TOKEN";
    internal const int TokenSize = 16;
    internal const int RequestSize = TokenSize + 8;
    internal const int ResponseSize = 4;
    internal const int MaxDimension = 2048;
    internal const int BytesPerPixel = 4;
}
