using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace MemoryBubble
{
    internal static class HudNative
    {
        internal static class Mem
        {
            [StructLayout(LayoutKind.Sequential)]
            public class MEMORYSTATUSEX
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
            public static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX lpBuffer);

            public static double[] Read()
            {
                MEMORYSTATUSEX m = new MEMORYSTATUSEX();
                m.dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
                if (!GlobalMemoryStatusEx(m)) return null;
                double g = 1073741824.0;
                return new double[]
                {
                    (double)m.dwMemoryLoad,
                    (double)m.ullTotalPhys / g,
                    (double)m.ullAvailPhys / g,
                    (double)m.ullTotalPageFile / g,
                    (double)(m.ullTotalPageFile - m.ullAvailPageFile) / g
                };
            }
        }

        internal static class Trim
        {
            [DllImport("psapi.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool EmptyWorkingSet(IntPtr hProcess);

            [DllImport("kernel32.dll", SetLastError = true)]
            public static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

            [DllImport("kernel32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool CloseHandle(IntPtr h);

            public static bool TrimPid(int pid)
            {
                // PROCESS_QUERY_INFORMATION (0x0400) | PROCESS_SET_QUOTA (0x0100)
                IntPtr h = OpenProcess(0x0500u, false, pid);
                if (h == IntPtr.Zero) return false;
                bool ok = EmptyWorkingSet(h);
                CloseHandle(h);
                return ok;
            }
        }

        internal static class Deep
        {
            [DllImport("ntdll.dll")]
            public static extern int NtSetSystemInformation(int infoClass, IntPtr buffer, int length);

            [DllImport("ntdll.dll")]
            public static extern int RtlAdjustPrivilege(int privilege, bool enable, bool asThread, out bool wasEnabled);

            [DllImport("kernel32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool GetSystemFileCacheSize(out UIntPtr minSize, out UIntPtr maxSize, out uint flags);

            public static bool EnablePrivs()
            {
                bool was;
                int a = RtlAdjustPrivilege(13, true, false, out was); // SeProfileSingleProcessPrivilege
                int b = RtlAdjustPrivilege(5, true, false, out was);  // SeIncreaseQuotaPrivilege
                return a == 0 && b == 0;
            }

            // class 0x50 SystemMemoryListInformation; cmd: 2=all working sets, 3=flush dirty pages, 4=clear standby, 5=clear low-priority standby
            public static int MemList(int cmd)
            {
                IntPtr p = Marshal.AllocHGlobal(4);
                try
                {
                    Marshal.WriteInt32(p, cmd);
                    return NtSetSystemInformation(0x50, p, 4);
                }
                finally { Marshal.FreeHGlobal(p); }
            }

            // class 0x9B SystemRegistryReconciliationInformation
            public static int RegistryCache()
            {
                return NtSetSystemInformation(0x9B, IntPtr.Zero, 0);
            }

            // class 0x82 SystemCombinePhysicalMemoryInformation; zeroed MEMORY_COMBINE_INFORMATION_EX sized buffer
            public static int CombineLists()
            {
                int n = IntPtr.Size * 3;
                IntPtr p = Marshal.AllocHGlobal(n);
                try
                {
                    for (int i = 0; i < n; i++) Marshal.WriteByte(p, i, 0);
                    return NtSetSystemInformation(0x82, p, n);
                }
                finally { Marshal.FreeHGlobal(p); }
            }

            public static string CacheInfo()
            {
                UIntPtr mn, mx;
                uint fl;
                if (!GetSystemFileCacheSize(out mn, out mx, out fl)) return "query-fail";
                return "max=" + (mx.ToUInt64() / 1048576UL) + "MB";
            }
        }

        internal static class Win
        {
            [DllImport("user32.dll")]
            public static extern IntPtr GetForegroundWindow();

            [DllImport("user32.dll")]
            public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        }

        internal static class Skin
        {
            [StructLayout(LayoutKind.Sequential)]
            private struct BITMAPINFOHEADER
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

            [StructLayout(LayoutKind.Sequential)]
            private struct POINT { public int x; public int y; }

            [StructLayout(LayoutKind.Sequential)]
            private struct SIZE { public int cx; public int cy; }

            [StructLayout(LayoutKind.Sequential)]
            private struct BLENDFUNCTION
            {
                public byte BlendOp;
                public byte BlendFlags;
                public byte SourceConstantAlpha;
                public byte AlphaFormat;
            }

            [DllImport("user32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

            [DllImport("user32.dll")]
            [return: MarshalAs(UnmanagedType.Bool)]
            private static extern bool SetProcessDPIAware();

            [DllImport("user32.dll", EntryPoint = "GetWindowLong", SetLastError = true)]
            private static extern int GetWindowLong(IntPtr h, int i);

            [DllImport("user32.dll", EntryPoint = "SetWindowLong", SetLastError = true)]
            private static extern int SetWindowLong(IntPtr h, int i, int v);

            [DllImport("user32.dll")]
            private static extern IntPtr GetDC(IntPtr h);

            [DllImport("user32.dll")]
            private static extern int ReleaseDC(IntPtr h, IntPtr dc);

            [DllImport("gdi32.dll")]
            private static extern IntPtr CreateCompatibleDC(IntPtr dc);

            [DllImport("gdi32.dll")]
            [return: MarshalAs(UnmanagedType.Bool)]
            private static extern bool DeleteDC(IntPtr dc);

            [DllImport("gdi32.dll")]
            private static extern IntPtr SelectObject(IntPtr dc, IntPtr o);

            [DllImport("gdi32.dll")]
            [return: MarshalAs(UnmanagedType.Bool)]
            private static extern bool DeleteObject(IntPtr o);

            [DllImport("gdi32.dll", SetLastError = true)]
            private static extern IntPtr CreateDIBSection(IntPtr dc, IntPtr pbmi, uint usage, out IntPtr bits, IntPtr sec, uint off);

            [DllImport("user32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pptSrc, uint crKey, ref BLENDFUNCTION pblend, uint flags);

            private const int GWL_EXSTYLE = -20;
            private const int WS_EX_LAYERED = 0x00080000;
            private const int ULW_ALPHA = 2;

            // Reused across frames (UI thread only) to avoid allocating a 300KB+ buffer every frame.
            private static byte[] presentBuffer;

            public static bool DpiAware()
            {
                try { if (SetProcessDpiAwarenessContext(new IntPtr(-4))) return true; } catch { }
                try { if (SetProcessDpiAwarenessContext(new IntPtr(-3))) return true; } catch { }
                try { return SetProcessDPIAware(); } catch { }
                return false;
            }

            public static bool MakeLayered(IntPtr hwnd)
            {
                int st = GetWindowLong(hwnd, GWL_EXSTYLE);
                int prev = SetWindowLong(hwnd, GWL_EXSTYLE, st | WS_EX_LAYERED);
                return prev != 0;
            }

            // Commit an ARGB bitmap to the layered window. Returns 1 on success, -1 LockBits failed, -2 DIB failed, -3 ULW failed.
            public static int Present(IntPtr hwnd, int x, int y, Bitmap bmp, double fade)
            {
                int w = bmp.Width;
                int h = bmp.Height;
                BitmapData bd = null;
                try
                {
                    try { bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb); }
                    catch { return -1; }
                    int stride = bd.Stride;
                    int len = stride * h;
                    if (presentBuffer == null || presentBuffer.Length < len) presentBuffer = new byte[len];
                    byte[] buf = presentBuffer;
                    try { Marshal.Copy(bd.Scan0, buf, 0, len); }
                    catch { return -1; }
                }
                finally
                {
                    if (bd != null) { try { bmp.UnlockBits(bd); } catch { } }
                }

                int stride2 = ((w * 32 + 31) / 32) * 4;
                int len2 = stride2 * h;

                if (fade < 0.999)
                {
                    if (fade < 0) fade = 0;
                    int fa = (int)(fade * 255.0);
                    byte[] buf = presentBuffer;
                    for (int i = 0; i < len2; i += 4)
                    {
                        byte a = buf[i + 3];
                        if (a == 0)
                        {
                            buf[i] = 0; buf[i + 1] = 0; buf[i + 2] = 0;
                            continue;
                        }
                        buf[i] = (byte)((buf[i] * fa) / 255);
                        buf[i + 1] = (byte)((buf[i + 1] * fa) / 255);
                        buf[i + 2] = (byte)((buf[i + 2] * fa) / 255);
                        buf[i + 3] = (byte)((a * fa) / 255);
                    }
                }

                IntPtr screen = IntPtr.Zero, memdc = IntPtr.Zero, pbi = IntPtr.Zero, hb = IntPtr.Zero, old = IntPtr.Zero;
                try
                {
                    screen = GetDC(IntPtr.Zero);
                    if (screen == IntPtr.Zero) return -3;
                    memdc = CreateCompatibleDC(screen);
                    if (memdc == IntPtr.Zero) return -3;
                    pbi = Marshal.AllocHGlobal(40);
                    BITMAPINFOHEADER bih = new BITMAPINFOHEADER();
                    bih.biSize = 40;
                    bih.biWidth = w;
                    bih.biHeight = -h; // top-down
                    bih.biPlanes = 1;
                    bih.biBitCount = 32;
                    bih.biCompression = 0;
                    Marshal.StructureToPtr(bih, pbi, false);
                    IntPtr bits;
                    hb = CreateDIBSection(screen, pbi, 0, out bits, IntPtr.Zero, 0);
                    if (hb == IntPtr.Zero) return -2;
                    byte[] buf2 = presentBuffer;
                    Marshal.Copy(buf2, 0, bits, len2);
                    old = SelectObject(memdc, hb);
                    SIZE sz = new SIZE();
                    sz.cx = w; sz.cy = h;
                    POINT src = new POINT();
                    src.x = 0; src.y = 0;
                    POINT dst = new POINT();
                    dst.x = x; dst.y = y;
                    BLENDFUNCTION bf = new BLENDFUNCTION();
                    bf.BlendOp = 0;
                    bf.BlendFlags = 0;
                    bf.SourceConstantAlpha = 255;
                    bf.AlphaFormat = 1;
                    bool ok = UpdateLayeredWindow(hwnd, screen, ref dst, ref sz, memdc, ref src, 0, ref bf, ULW_ALPHA);
                    return ok ? 1 : -3;
                }
                finally
                {
                    if (memdc != IntPtr.Zero && old != IntPtr.Zero) { try { SelectObject(memdc, old); } catch { } }
                    if (hb != IntPtr.Zero) { try { DeleteObject(hb); } catch { } }
                    if (pbi != IntPtr.Zero) { try { Marshal.FreeHGlobal(pbi); } catch { } }
                    if (memdc != IntPtr.Zero) { try { DeleteDC(memdc); } catch { } }
                    if (screen != IntPtr.Zero) { try { ReleaseDC(IntPtr.Zero, screen); } catch { } }
                }
            }
        }
    }
}
