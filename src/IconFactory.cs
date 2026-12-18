using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace PeriphPower
{
    /// <summary>
    /// Serves the exact icon frame a given pixel size asks for out of the
    /// multi-size app.ico embedded in the exe. Chromium only exposes a 16px
    /// favicon, and Windows then squeezes it to 24px for the taskbar button,
    /// which looks blurry; replacing WM_SETICON with the matching DIB frame is
    /// how Chord and Luma keep the taskbar art crisp at 100%..300% DPI.
    /// </summary>
    internal static class IconFactory
    {
        private const uint LR_DEFAULTCOLOR = 0x00000000;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr CreateIconFromResourceEx(byte[] presbits, uint dwResSize,
            bool fIcon, uint dwVer, int cxDesired, int cyDesired, uint flags);

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool DestroyIcon(IntPtr handle);

        private sealed class Frame
        {
            public int Width;
            public int Height;
            public int Size;
            public int Offset;
        }

        private static readonly object Gate = new object();
        private static byte[] cachedData;
        private static List<Frame> cachedFrames;

        private static void EnsureLoaded()
        {
            if (cachedFrames != null) return;
            lock (Gate)
            {
                if (cachedFrames != null) return;
                byte[] data = ResourceBytes("PeriphPower.app.ico");
                List<Frame> frames = new List<Frame>();
                if (data != null && data.Length > 22)
                {
                    int count = BitConverter.ToUInt16(data, 4);
                    for (int i = 0; i < count; i++)
                    {
                        int at = 6 + i * 16;
                        if (at + 16 > data.Length) break;
                        Frame f = new Frame();
                        f.Width = data[at] == 0 ? 256 : data[at];
                        f.Height = data[at + 1] == 0 ? 256 : data[at + 1];
                        f.Size = BitConverter.ToInt32(data, at + 8);
                        f.Offset = BitConverter.ToInt32(data, at + 12);
                        if (f.Offset <= 0 || f.Offset + f.Size > data.Length || f.Size <= 0) continue;
                        frames.Add(f);
                    }
                }
                cachedData = data;
                cachedFrames = frames;
            }
        }

        internal static byte[] ResourceBytes(string name)
        {
            try
            {
                Assembly asm = Assembly.GetExecutingAssembly();
                using (Stream s = asm.GetManifestResourceStream(name))
                {
                    if (s == null) return null;
                    using (MemoryStream ms = new MemoryStream())
                    {
                        byte[] buf = new byte[8192];
                        int n;
                        while ((n = s.Read(buf, 0, buf.Length)) > 0) ms.Write(buf, 0, n);
                        return ms.ToArray();
                    }
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Best matching ICO frame for the requested edge size, or IntPtr.Zero.</summary>
        public static IntPtr AppIcon(int size)
        {
            EnsureLoaded();
            if (cachedFrames == null || cachedFrames.Count == 0) return IntPtr.Zero;
            if (size < 8) size = 8;

            Frame best = null;
            foreach (Frame f in cachedFrames)
            {
                if (f.Width < size) continue;
                if (best == null || f.Width < best.Width) best = f;
            }
            if (best == null)
            {
                foreach (Frame f in cachedFrames)
                    if (best == null || f.Width > best.Width) best = f;
            }
            if (best == null) return IntPtr.Zero;

            byte[] frameData = new byte[best.Size];
            Array.Copy(cachedData, best.Offset, frameData, 0, best.Size);
            try
            {
                return CreateIconFromResourceEx(frameData, (uint)frameData.Length, true, 0x00030000,
                    best.Width, best.Height, LR_DEFAULTCOLOR);
            }
            catch (Exception)
            {
                return IntPtr.Zero;
            }
        }
    }
}