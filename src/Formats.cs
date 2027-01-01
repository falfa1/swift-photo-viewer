using System;
using System.Collections.Generic;
using System.IO;

namespace SwiftPhoto
{
    /// <summary>File types the viewer opens. Also used by the installer to register them.</summary>
    internal static class Formats
    {
        public static readonly string[] Extensions = {
            ".jpg", ".jpeg", ".jpe", ".jfif", ".png", ".gif", ".bmp", ".dib", ".tif", ".tiff", ".ico",
            ".webp", ".heic", ".heif", ".avif", ".jxl", ".jxr", ".wdp", ".hdp", ".dds",
            ".dng", ".cr2", ".cr3", ".nef", ".arw", ".orf", ".rw2", ".raf", ".srw", ".pef" };

        /// <summary>Files that only the editor opens.</summary>
        public static readonly string[] EditorExtensions = { ".psd", ".psb", ".sphoto" };
        public static bool IsEditorFile(string path) { foreach (string e in EditorExtensions) if (path.EndsWith(e, StringComparison.OrdinalIgnoreCase)) return true; return false; }
        public static IEnumerable<string> Everything { get { foreach (string e in Extensions) yield return e; foreach (string e in EditorExtensions) yield return e; } }

        static readonly HashSet<string> set = new HashSet<string>(Extensions, StringComparer.OrdinalIgnoreCase);

        public static bool IsPhoto(string path)
        {
            int dot = path.LastIndexOf('.');
            return dot >= 0 && set.Contains(path.Substring(dot));
        }

        /// <summary>Name of the Microsoft Store add-on that opens this kind of file, or null.</summary>
        public static string StoreCodec(string path)
        {
            string e = "";
            try { e = Path.GetExtension(path).ToLowerInvariant(); } catch (ArgumentException) { }
            switch (e)
            {
                case ".heic": case ".heif": return "HEIF Image Extensions";
                case ".avif": return "AV1 Video Extension";
                case ".webp": return "Webp Image Extensions";
                case ".jxl": return "JPEG XL Image Extension";
                case ".dng": case ".cr2": case ".cr3": case ".nef": case ".arw": case ".orf": case ".rw2": case ".raf": case ".srw": case ".pef":
                    return "Raw Image Extension";
            }
            return null;
        }
    }
}
