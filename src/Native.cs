using System;
using System.Runtime.InteropServices;

namespace SwiftPhoto
{
    /// <summary>Win32 calls used by the viewer and the decoder processes.</summary>
    internal static class Native
    {
        // ---- error mode / memory -------------------------------------------------
        [DllImport("kernel32.dll")]
        public static extern uint SetErrorMode(uint mode);

        [StructLayout(LayoutKind.Sequential)]
        public struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX s);

        static long totalPhysical;

        public static long TotalPhysicalMemory()
        {
            if (totalPhysical == 0)
            {
                MEMORYSTATUSEX s = new MEMORYSTATUSEX();
                s.dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
                totalPhysical = GlobalMemoryStatusEx(ref s) ? (long)s.ullTotalPhys : 2L << 30;
            }
            return totalPhysical;
        }

        // ---- job object: decoder processes die with the viewer -------------------
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateJobObjectW(IntPtr attrs, string name);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint len);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        public static IntPtr CreateKillOnCloseJob()
        {
            IntPtr job = CreateJobObjectW(IntPtr.Zero, null);
            if (job == IntPtr.Zero) return IntPtr.Zero;
            // JOBOBJECT_EXTENDED_LIMIT_INFORMATION: 144 bytes on 64-bit, 112 on 32-bit.
            // LimitFlags sits at offset 16 in both layouts.
            int size = IntPtr.Size == 8 ? 144 : 112;
            IntPtr mem = Marshal.AllocHGlobal(size);
            try
            {
                for (int i = 0; i < size; i++) Marshal.WriteByte(mem, i, 0);
                const int KILL_ON_JOB_CLOSE = 0x2000;
                const int DIE_ON_UNHANDLED_EXCEPTION = 0x400;
                Marshal.WriteInt32(mem, 16, KILL_ON_JOB_CLOSE | DIE_ON_UNHANDLED_EXCEPTION);
                SetInformationJobObject(job, 9, mem, (uint)size);
            }
            finally { Marshal.FreeHGlobal(mem); }
            return job;
        }

        // ---- PROPVARIANT ---------------------------------------------------------
        [DllImport("ole32.dll")]
        public static extern int PropVariantClear(IntPtr pv);

        // ---- GDI -----------------------------------------------------------------
        [StructLayout(LayoutKind.Sequential)]
        public struct BITMAPINFOHEADER
        {
            public int biSize, biWidth, biHeight;
            public short biPlanes, biBitCount;
            public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        }

        [DllImport("gdi32.dll")]
        public static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")]
        public static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
        [DllImport("gdi32.dll")]
        public static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
        [DllImport("gdi32.dll")]
        public static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")]
        public static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")]
        public static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, uint rop);
        [DllImport("gdi32.dll")]
        public static extern bool GdiFlush();

        // ---- windows -------------------------------------------------------------
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        public struct WINDOWPLACEMENT
        {
            public int length, flags, showCmd;
            public int minX, minY, maxX, maxY;
            public RECT normal;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor, rcWork;
            public int dwFlags;
        }

        [DllImport("user32.dll")]
        public static extern bool PostMessageW(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")]
        public static extern bool GetWindowPlacement(IntPtr hwnd, ref WINDOWPLACEMENT p);
        [DllImport("user32.dll")]
        public static extern bool SetWindowPlacement(IntPtr hwnd, ref WINDOWPLACEMENT p);
        [DllImport("user32.dll")]
        public static extern int GetWindowLongW(IntPtr hwnd, int index);
        [DllImport("user32.dll")]
        public static extern int SetWindowLongW(IntPtr hwnd, int index, int value);
        [DllImport("user32.dll")]
        public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
        [DllImport("user32.dll")]
        public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")]
        public static extern bool GetMonitorInfoW(IntPtr mon, ref MONITORINFO mi);
        [DllImport("user32.dll", EntryPoint = "GetDpiForWindow")]
        static extern uint GetDpiForWindowRaw(IntPtr hwnd);
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        [DllImport("dwmapi.dll")]
        public static extern int DwmFlush();

        public static int GetDpi(IntPtr hwnd)
        {
            // GetDpiForWindow arrived in Windows 10 1607; older builds fall back to the screen DPI.
            try { uint d = GetDpiForWindowRaw(hwnd); if (d >= 48 && d <= 960) return (int)d; }
            catch (EntryPointNotFoundException) { }
            using (System.Drawing.Graphics g = System.Drawing.Graphics.FromHwnd(IntPtr.Zero)) return (int)g.DpiX;
        }

        public static void UseDarkTitleBar(IntPtr hwnd)
        {
            try
            {
                int on = 1;
                if (DwmSetWindowAttribute(hwnd, 20, ref on, 4) != 0) DwmSetWindowAttribute(hwnd, 19, ref on, 4);
            }
            catch (Exception) { }
        }

        // ---- shell ---------------------------------------------------------------
        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        public static extern int StrCmpLogicalW(string a, string b);
    }
}
