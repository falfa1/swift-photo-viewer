using System;
using System.Runtime.InteropServices;

namespace SwiftPhoto
{
    // Hand-written declarations for the Windows Imaging Component (WIC), the codec system
    // built into Windows. Method ORDER matters: it must match the native vtable. Methods named
    // _xxx are never called and only hold their slot.

    [ComImport, Guid("ec5ec8a9-c395-4314-9c77-54d7a935ff70"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IWICImagingFactory
    {
        [PreserveSig] int CreateDecoderFromFilename([MarshalAs(UnmanagedType.LPWStr)] string file, IntPtr vendor, uint access, int options, out IWICBitmapDecoder decoder);
        void _CreateDecoderFromStream();
        [PreserveSig] int CreateDecoderFromFileHandle(IntPtr file, IntPtr vendor, int options, out IWICBitmapDecoder decoder);
        void _CreateComponentInfo();
        void _CreateDecoder();
        void _CreateEncoder();
        void _CreatePalette();
        [PreserveSig] int CreateFormatConverter(out IWICFormatConverter converter);
        [PreserveSig] int CreateBitmapScaler(out IWICBitmapScaler scaler);
        void _CreateBitmapClipper();
        void _CreateBitmapFlipRotator();
        void _CreateStream();
        [PreserveSig] int CreateColorContext(out IWICColorContext context);
        [PreserveSig] int CreateColorTransformer(out IWICColorTransform transform);
    }

    [ComImport, Guid("9edde9e7-8dee-47ea-99df-e6faf2ed44bf"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IWICBitmapDecoder
    {
        void _QueryCapability();
        void _Initialize();
        [PreserveSig] int GetContainerFormat(out Guid format);
        void _GetDecoderInfo();
        void _CopyPalette();
        void _GetMetadataQueryReader();
        void _GetPreview();
        void _GetColorContexts();
        void _GetThumbnail();
        [PreserveSig] int GetFrameCount(out uint count);
        [PreserveSig] int GetFrame(uint index, out IWICBitmapFrameDecode frame);
    }

    [ComImport, Guid("00000120-a8f2-4877-ba0a-fd2b6645fb94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IWICBitmapSource
    {
        [PreserveSig] int GetSize(out uint w, out uint h);
        [PreserveSig] int GetPixelFormat(out Guid format);
        void _GetResolution();
        void _CopyPalette();
        [PreserveSig] int CopyPixels(IntPtr rect, uint stride, uint size, IntPtr buffer);
    }

    [ComImport, Guid("3b16811b-6a43-4ec9-a813-3d930c13b940"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IWICBitmapFrameDecode
    {
        [PreserveSig] int GetSize(out uint w, out uint h);
        [PreserveSig] int GetPixelFormat(out Guid format);
        void _GetResolution();
        void _CopyPalette();
        void _CopyPixels();
        [PreserveSig] int GetMetadataQueryReader(out IWICMetadataQueryReader reader);
        [PreserveSig] int GetColorContexts(uint count, [In, MarshalAs(UnmanagedType.LPArray)] IntPtr[] contexts, out uint actual);
        void _GetThumbnail();
    }

    [ComImport, Guid("00000301-a8f2-4877-ba0a-fd2b6645fb94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IWICFormatConverter
    {
        void _GetSize();
        void _GetPixelFormat();
        void _GetResolution();
        void _CopyPalette();
        void _CopyPixels();
        [PreserveSig] int Initialize(IWICBitmapSource source, ref Guid format, int dither, IntPtr palette, double alphaThreshold, int paletteType);
        void _CanConvert();
    }

    [ComImport, Guid("00000302-a8f2-4877-ba0a-fd2b6645fb94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IWICBitmapScaler
    {
        void _GetSize();
        void _GetPixelFormat();
        void _GetResolution();
        void _CopyPalette();
        void _CopyPixels();
        [PreserveSig] int Initialize(IWICBitmapSource source, uint w, uint h, int mode);
    }

    [ComImport, Guid("B66F034F-D0E2-40ab-B436-6DE39E321A94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IWICColorTransform
    {
        void _GetSize();
        void _GetPixelFormat();
        void _GetResolution();
        void _CopyPalette();
        void _CopyPixels();
        [PreserveSig] int Initialize(IWICBitmapSource source, IWICColorContext from, IWICColorContext to, ref Guid format);
    }

    [ComImport, Guid("3C613A02-34B2-44ea-9A7C-45AEA9C6FD6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IWICColorContext
    {
        void _InitializeFromFilename();
        void _InitializeFromMemory();
        [PreserveSig] int InitializeFromExifColorSpace(uint value);
        [PreserveSig] int GetContextType(out int type);
        [PreserveSig] int GetProfileBytes(uint size, [Out, MarshalAs(UnmanagedType.LPArray)] byte[] buffer, out uint actual);
        [PreserveSig] int GetExifColorSpace(out uint value);
    }

    [ComImport, Guid("30989668-E1C9-4597-B395-458EEDB808DF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IWICMetadataQueryReader
    {
        void _GetContainerFormat();
        void _GetLocation();
        [PreserveSig] int GetMetadataByName([MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr value);
    }

    internal static class Wic
    {
        public static readonly Guid ClsidFactory = new Guid("cacaf262-9370-4615-a13b-9f5539da4c0a");

        public static readonly Guid Pbgra32 = new Guid("6fddc324-4e03-4bfe-b185-3d77768dc910");
        public static readonly Guid Bgra32 = new Guid("6fddc324-4e03-4bfe-b185-3d77768dc90f");
        public static readonly Guid Bgr32 = new Guid("6fddc324-4e03-4bfe-b185-3d77768dc90e");
        public static readonly Guid Bgr24 = new Guid("6fddc324-4e03-4bfe-b185-3d77768dc90c");
        public static readonly Guid Rgb24 = new Guid("6fddc324-4e03-4bfe-b185-3d77768dc90d");
        public static readonly Guid Gray8 = new Guid("6fddc324-4e03-4bfe-b185-3d77768dc908");
        public static readonly Guid Cmyk32 = new Guid("6fddc324-4e03-4bfe-b185-3d77768dc91c");

        public static readonly Guid Bmp = new Guid("0af1d87e-fcfe-4188-bdeb-a7906471cbe3");
        public static readonly Guid Png = new Guid("1b7cfaf4-713f-473c-bbcd-6137425faeaf");
        public static readonly Guid Ico = new Guid("a3a860c4-338f-4c17-919a-fba4b5628f21");
        public static readonly Guid Jpeg = new Guid("19e4a5aa-5662-4fc5-a0c0-1758028e1057");
        public static readonly Guid Tiff = new Guid("163bcc30-e2e9-4f0b-961d-a3e9fdb788a3");
        public static readonly Guid Gif = new Guid("1f8a5601-7d4d-4cbd-9c82-1bc8d4eeb9a5");
        public static readonly Guid Wmp = new Guid("57a37caa-367a-4540-916b-f183c5093a4b");
        public static readonly Guid Dds = new Guid("9967cb95-2e85-4ac8-8ca2-83d7ccd425c9");
        public static readonly Guid Heif = new Guid("e1e62521-6787-405b-a339-500715b5763f");
        public static readonly Guid Webp = new Guid("e094b0e2-67f2-45b3-b0ea-115337ca7cf3");

        public static string FormatName(Guid g)
        {
            if (g == Jpeg) return "JPEG";
            if (g == Png) return "PNG";
            if (g == Gif) return "GIF";
            if (g == Bmp) return "BMP";
            if (g == Tiff) return "TIFF";
            if (g == Ico) return "Icon";
            if (g == Webp) return "WebP";
            if (g == Heif) return "HEIF";
            if (g == Wmp) return "JPEG XR";
            if (g == Dds) return "DDS";
            return "";
        }

        // HRESULTs the viewer turns into plain messages
        public const int E_FILE_NOT_FOUND = unchecked((int)0x80070002);
        public const int E_PATH_NOT_FOUND = unchecked((int)0x80070003);
        public const int E_ACCESS_DENIED = unchecked((int)0x80070005);
        public const int E_SHARING = unchecked((int)0x80070020);
        public const int E_OUTOFMEMORY = unchecked((int)0x8007000E);
        public const int E_BAD_IMAGE = unchecked((int)0x88982F60);
        public const int E_UNKNOWN_FORMAT = unchecked((int)0x88982F07);
        public const int E_NO_CODEC = unchecked((int)0x88982F50);
        public const int E_EMPTY_FILE = unchecked((int)0xA0000001);
        public const int E_DECODER_DIED = unchecked((int)0xA0000002);
        public const int E_TIMEOUT = unchecked((int)0xA0000003);
        public const int E_CANCELLED = unchecked((int)0xA0000004);
    }

    internal sealed class WicException : Exception
    {
        public readonly int Code;
        public WicException(int code) : base("Imaging error 0x" + code.ToString("X8")) { Code = code; }
    }
}
