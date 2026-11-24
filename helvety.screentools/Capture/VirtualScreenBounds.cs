using System;
using System.Runtime.InteropServices;
using Windows.Graphics;

namespace helvety.screentools.Capture
{
    internal static class VirtualScreenBounds
    {
        private const int SmXvirtualscreen = 76;
        private const int SmYvirtualscreen = 77;
        private const int SmCxvirtualscreen = 78;
        private const int SmCyvirtualscreen = 79;
        /// <summary>WinUI <c>WriteableBitmap</c> / GDI DIB practical max on one side.</summary>
        internal const int MaxDimension = 16384;
        /// <summary>About two 8K frames of BGRA; larger virtual desktops OOM the freeze + overlay copies.</summary>
        internal const long MaxPixels = 7680L * 4320L * 2;

        internal static RectInt32 Get()
        {
            var left = GetSystemMetrics(SmXvirtualscreen);
            var top = GetSystemMetrics(SmYvirtualscreen);
            var width = GetSystemMetrics(SmCxvirtualscreen);
            var height = GetSystemMetrics(SmCyvirtualscreen);
            var bounds = new RectInt32(left, top, width, height);
            ThrowIfUnsupported(bounds);
            return bounds;
        }

        internal static void ThrowIfUnsupported(RectInt32 bounds)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0)
            {
                throw new InvalidOperationException("Unable to determine virtual screen bounds.");
            }

            var pixelCount = (long)bounds.Width * bounds.Height;
            if (bounds.Width > MaxDimension || bounds.Height > MaxDimension || pixelCount > MaxPixels)
            {
                throw new InvalidOperationException(
                    $"Virtual screen {bounds.Width}x{bounds.Height} exceeds the capture limit.");
            }
        }

        [DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int nIndex);
    }
}
