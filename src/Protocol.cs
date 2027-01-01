using System;
using System.IO;
using System.IO.MemoryMappedFiles;

namespace SwiftPhoto
{
    internal enum JobKind { Preview = 0, Full = 1, Anim = 2, Thumb = 3, Info = 4, Release = 5 }

    /// <summary>One request sent to a decoder process.</summary>
    internal sealed class DecodeRequest
    {
        public JobKind Kind;
        public string Path;
        public int MaxW, MaxH;

        public void Write(BinaryWriter w)
        {
            w.Write((int)Kind);
            w.Write(Path);
            w.Write(MaxW);
            w.Write(MaxH);
            w.Flush();
        }

        public static DecodeRequest Read(BinaryReader r)
        {
            DecodeRequest q = new DecodeRequest();
            q.Kind = (JobKind)r.ReadInt32();
            q.Path = r.ReadString();
            q.MaxW = r.ReadInt32();
            q.MaxH = r.ReadInt32();
            return q;
        }
    }

    /// <summary>The decoder's answer. Pixels travel separately, through shared memory.</summary>
    internal sealed class DecodeReply
    {
        public int Error;                // 0 = success
        public string MapName = "";
        public long MapBytes;
        public int W, H;                 // size of level 0
        public int FullW, FullH;         // true photo size, after EXIF rotation
        public int Levels = 1;           // half-size copies for clean zooming out
        public int Frames = 1;           // frames stored in the map (animations)
        public int[] Delays = new int[0];
        public bool Alpha, Damaged, Animated;
        public long Stamp;               // file's last-write time, to notice edits made elsewhere
        public string Format = "";
        public string[] Info = new string[0];

        public static DecodeReply Fail(int code)
        {
            DecodeReply r = new DecodeReply();
            r.Error = code == 0 ? Wic.E_BAD_IMAGE : code;
            return r;
        }

        public void Write(BinaryWriter w)
        {
            w.Write(Error);
            w.Write(MapName);
            w.Write(MapBytes);
            w.Write(W); w.Write(H); w.Write(FullW); w.Write(FullH);
            w.Write(Levels); w.Write(Frames);
            w.Write(Delays.Length);
            foreach (int d in Delays) w.Write(d);
            w.Write(Alpha); w.Write(Damaged); w.Write(Animated);
            w.Write(Stamp);
            w.Write(Format);
            w.Write(Info.Length);
            foreach (string s in Info) w.Write(s);
            w.Flush();
        }

        public static DecodeReply Read(BinaryReader r)
        {
            DecodeReply p = new DecodeReply();
            p.Error = r.ReadInt32();
            p.MapName = r.ReadString();
            p.MapBytes = r.ReadInt64();
            p.W = r.ReadInt32(); p.H = r.ReadInt32(); p.FullW = r.ReadInt32(); p.FullH = r.ReadInt32();
            p.Levels = r.ReadInt32(); p.Frames = r.ReadInt32();
            int n = r.ReadInt32();
            if (n < 0 || n > 1000000) throw new InvalidDataException();
            p.Delays = new int[n];
            for (int i = 0; i < n; i++) p.Delays[i] = r.ReadInt32();
            p.Alpha = r.ReadBoolean(); p.Damaged = r.ReadBoolean(); p.Animated = r.ReadBoolean();
            p.Stamp = r.ReadInt64();
            p.Format = r.ReadString();
            n = r.ReadInt32();
            if (n < 0 || n > 1000) throw new InvalidDataException();
            p.Info = new string[n];
            for (int i = 0; i < n; i++) p.Info[i] = r.ReadString();
            return p;
        }
    }

    /// <summary>Decoded pixels (32-bit premultiplied BGRA) living in shared memory.</summary>
    internal sealed unsafe class PixelImage : IDisposable
    {
        public readonly int W, H, FullW, FullH, Levels, Frames;
        public readonly int[] Delays;
        public readonly bool Alpha, Damaged, Animated;
        public readonly string Format;
        public readonly long Bytes, Stamp;
        MemoryMappedFile map;
        MemoryMappedViewAccessor view;
        byte* ptr;

        public PixelImage(DecodeReply r)
        {
            W = r.W; H = r.H; FullW = r.FullW; FullH = r.FullH;
            Levels = r.Levels; Frames = r.Frames; Delays = r.Delays;
            Alpha = r.Alpha; Damaged = r.Damaged; Animated = r.Animated; Format = r.Format;
            Bytes = r.MapBytes; Stamp = r.Stamp;

            // Check the geometry before trusting it: the renderer reads this memory with raw pointers.
            if (W < 1 || H < 1 || FullW < 1 || FullH < 1 || Levels < 1 || Levels > 32 || Frames < 1 || Delays.Length < Frames && Frames > 1)
                throw new InvalidDataException();
            if (RequiredBytes(W, H, Levels, Frames) > Bytes) throw new InvalidDataException();

            map = MemoryMappedFile.OpenExisting(r.MapName, MemoryMappedFileRights.Read);
            try
            {
                view = map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
                if (view.Capacity < Bytes) throw new InvalidDataException();
                view.SafeMemoryMappedViewHandle.AcquirePointer(ref ptr);
            }
            catch
            {
                if (view != null) view.Dispose();
                map.Dispose();
                throw;
            }
        }

        public bool IsFullSize { get { return W >= FullW && H >= FullH; } }
        public bool Disposed { get { return ptr == null; } }

        public static void LevelSize(ref int w, ref int h) { w = Math.Max(1, w / 2); h = Math.Max(1, h / 2); }

        public static long RequiredBytes(int w, int h, int levels, int frames)
        {
            long one = 0;
            for (int i = 0; i < levels; i++) { one += (long)w * h * 4; LevelSize(ref w, ref h); }
            return one * frames;
        }

        /// <summary>Pointer to one frame (animations) or one half-size level (still photos).</summary>
        public uint* GetPixels(int frame, int level, out int w, out int h)
        {
            if (ptr == null) throw new ObjectDisposedException("PixelImage");
            if (frame < 0 || frame >= Frames || level < 0 || level >= Levels) throw new ArgumentOutOfRangeException();
            w = W; h = H;
            long off = frame * RequiredBytes(W, H, Levels, 1);
            for (int i = 0; i < level; i++) { off += (long)w * h * 4; LevelSize(ref w, ref h); }
            return (uint*)(ptr + off);
        }

        public void Dispose()
        {
            if (ptr != null)
            {
                ptr = null;
                view.SafeMemoryMappedViewHandle.ReleasePointer();
                view.Dispose();
                map.Dispose();
            }
            GC.SuppressFinalize(this);
        }
    }
}
