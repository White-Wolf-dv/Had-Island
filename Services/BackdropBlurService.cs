using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using HadIsland.Native;

namespace HadIsland.Services;

/// <summary>
/// Authentic Apple Liquid Glass optical engine (macOS Tahoe / iOS 26 inspired).
/// Uses Windows 10/11 SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE) + DwmFlush on a background thread
/// so the Dynamic Island NEVER captures itself (eliminating any feedback loop) while immediately restoring
/// WDA_NONE after each snapshot so screenshots work normally with zero visual flicker.
/// </summary>
public sealed class BackdropBlurService : IDisposable
{
    private const string PersonalizeRegPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const double InternalScale = 0.75;

    private readonly object _bufferLock = new();
    private int _captureInProgress;
    private bool _disposed;
    private bool _hasCleanBackdrop;
    private bool _wallpaperFallbackLoaded;

    private int _bufW;
    private int _bufH;
    private int _stride;

    // Double-buffered clean desktop layers (written on background thread, read on UI render pass)
    private byte[] _rimLayer = [];      // Crisp lightly-blurred layer for curved bezel lens refraction
    private byte[] _frostedLayer = [];  // Smooth Gaussian-blurred layer for calm crystal interior
    private byte[] _output = [];        // Final optical Liquid Glass frame

    private WriteableBitmap? _bitmap;
    private float _smoothedLuma = 0.25f;

    public bool HasBackdrop => _hasCleanBackdrop;
    public WriteableBitmap? BackdropBitmap => _bitmap;

    public static bool IsReducedTransparencyEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeRegPath);
            if (key?.GetValue("EnableTransparency") is int val)
                return val == 0;
        }
        catch { }
        return false;
    }

    public static bool IsSystemDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeRegPath);
            if (key?.GetValue("SystemUsesLightTheme") is int sysVal)
                return sysVal == 0;
            if (key?.GetValue("AppsUseLightTheme") is int appVal)
                return appVal == 0;
        }
        catch { }
        return true;
    }

    /// <summary>
    /// Stage A (Async): Captures a 100% pure desktop snapshot strictly behind our window
    /// by temporarily setting WDA_EXCLUDEFROMCAPTURE during the off-thread StretchBlt,
    /// then immediately restoring WDA_NONE so the window remains visible to Snipping Tool.
    /// </summary>
    public async Task<bool> CaptureCleanBackdropAsync(Window window, IntPtr hwnd)
    {
        if (_disposed || hwnd == IntPtr.Zero || window.ActualWidth <= 0 || window.ActualHeight <= 0)
            return false;

        if (Interlocked.CompareExchange(ref _captureInProgress, 1, 0) != 0)
            return false;

        bool affinitySet = false;
        try
        {
            var dpi = VisualTreeHelper.GetDpi(window);
            double winW = window.ActualWidth;
            double winH = window.ActualHeight;

            int srcX = (int)Math.Round(window.Left * dpi.DpiScaleX);
            int srcY = (int)Math.Round(window.Top * dpi.DpiScaleY);
            int srcW = Math.Max(64, (int)Math.Round(winW * dpi.DpiScaleX));
            int srcH = Math.Max(32, (int)Math.Round(winH * dpi.DpiScaleY));

            int targetW = Math.Max(64, (int)Math.Round(winW * InternalScale));
            int targetH = Math.Max(32, (int)Math.Round(winH * InternalScale));

            // Exclude our window from DWM screen capture (zero visual flicker on monitor!)
            affinitySet = Win32Interop.SetWindowDisplayAffinity(hwnd, Win32Interop.WDA_EXCLUDEFROMCAPTURE);

            if (!affinitySet)
            {
                // Guaranteed zero-feedback fallback: crop current Windows wallpaper directly from disk
                if (!_wallpaperFallbackLoaded)
                {
                    await Task.Run(() => TryLoadWallpaperFallback(srcX, srcY, srcW, srcH, targetW, targetH));
                    _wallpaperFallbackLoaded = true;
                }
                return _hasCleanBackdrop;
            }

            byte[]? capturedRaw = await Task.Run(() =>
            {
                // Wait 2 DWM VSyncs so the exclusion flag is 100% committed in DWM before StretchBlt
                try
                {
                    Win32Interop.DwmFlush();
                    Win32Interop.DwmFlush();
                }
                catch
                {
                    Thread.Sleep(24);
                }

                return CaptureScreenRectGdi(srcX, srcY, srcW, srcH, targetW, targetH);
            });

            // Restore normal display affinity IMMEDIATELY after capture so screenshots see the island!
            Win32Interop.SetWindowDisplayAffinity(hwnd, Win32Interop.WDA_NONE);
            affinitySet = false;

            if (capturedRaw is null || _disposed)
                return false;

            // Compute dual optical blur layers off the UI thread (zero UI frame drops)
            await Task.Run(() => BuildOpticalSourceLayers(capturedRaw, targetW, targetH));
            return _hasCleanBackdrop;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (affinitySet && hwnd != IntPtr.Zero)
            {
                try { Win32Interop.SetWindowDisplayAffinity(hwnd, Win32Interop.WDA_NONE); } catch { }
            }
            Interlocked.Exchange(ref _captureInProgress, 0);
        }
    }

    /// <summary>
    /// Stage B (Sync 60/144 FPS): Renders Apple Liquid Glass optical refraction,
    /// delicate chromatic dispersion, and Fresnel studio specular rim lighting
    /// from the clean double-buffered desktop layers.
    /// </summary>
    public unsafe WriteableBitmap? RenderLiquidGlassFrame(
        double windowWidthDip,
        double windowHeightDip,
        double notchWidthDip,
        double notchHeightDip,
        double topEarRadiusDip,
        double bottomRadiusDip,
        double cursorNormX,
        double cursorNormY,
        bool isMouseOver)
    {
        if (_disposed || !_hasCleanBackdrop || windowWidthDip <= 0 || windowHeightDip <= 0)
            return _bitmap;

        lock (_bufferLock)
        {
            if (_bufW <= 0 || _bufH <= 0 || _rimLayer.Length == 0 || _frostedLayer.Length == 0)
                return _bitmap;

            if (_bitmap is null || _bitmap.PixelWidth != _bufW || _bitmap.PixelHeight != _bufH)
            {
                _bitmap = new WriteableBitmap(_bufW, _bufH, 96, 96, PixelFormats.Bgra32, null);
            }

            double scaleX = _bufW / windowWidthDip;
            double scaleY = _bufH / windowHeightDip;

            float notchW = (float)(notchWidthDip * scaleX);
            float notchH = (float)(notchHeightDip * scaleY);
            float topR = (float)(topEarRadiusDip * scaleX);
            float botR = (float)(bottomRadiusDip * scaleX);
            float offsetX = (float)Math.Max(0, (_bufW - notchW) * 0.5);

            int nx0 = Math.Clamp((int)Math.Floor(offsetX), 0, _bufW - 1);
            int nx1 = Math.Clamp((int)Math.Ceiling(offsetX + notchW), 1, _bufW);
            int ny0 = 0;
            int ny1 = Math.Clamp((int)Math.Ceiling(notchH), 1, _bufH);

            // Sample average luminance behind current notch area for adaptive contrast
            float lumaSum = 0f;
            int lumaCount = 0;
            int stepX = Math.Max(3, (nx1 - nx0) / 12);
            int stepY = Math.Max(3, (ny1 - ny0) / 8);
            for (int y = ny0; y < ny1; y += stepY)
            {
                int rowOff = y * _stride;
                for (int x = nx0; x < nx1; x += stepX)
                {
                    int idx = rowOff + (x * 4);
                    lumaSum += (0.0722f * _frostedLayer[idx] + 0.7152f * _frostedLayer[idx + 1] + 0.2126f * _frostedLayer[idx + 2]) * (1f / 255f);
                    lumaCount++;
                }
            }
            if (lumaCount > 0)
            {
                float instant = lumaSum / lumaCount;
                _smoothedLuma += (instant - _smoothedLuma) * 0.20f;
            }

            // Apple smoked-crystal tint: subtle & glassy on dark wallpapers, protective readability on bright windows
            float glassVeil = Math.Clamp(0.24f + MathF.Max(0f, _smoothedLuma - 0.32f) * 0.44f, 0.24f, 0.54f);
            float invVeil = 1f - glassVeil;
            float baseTintR = 16f * glassVeil;
            float baseTintG = 18f * glassVeil;
            float baseTintB = 26f * glassVeil;

            // Exact notch SDF constants
            float cx = offsetX + (notchW * 0.5f);
            float cy = notchH * 0.5f;
            float clampedTopR = Math.Clamp(topR, 3f, Math.Min(notchH * 0.45f, notchW * 0.18f));
            float clampedBotR = Math.Clamp(botR, 5f, Math.Min(notchH - clampedTopR, (notchW - 2f * clampedTopR) * 0.45f));
            float hx = (notchW * 0.5f) - clampedTopR - clampedBotR;
            float yBot = notchH - clampedBotR;

            float bevel = Math.Clamp(Math.Min(notchW, notchH) * 0.24f, 8.0f, 20.0f);
            float invBevel = 1f / bevel;
            float refractMax = bevel * 0.72f;

            float curPx = offsetX + (float)(cursorNormX * notchW);
            float curPy = (float)(cursorNormY * notchH);
            float cursorActive = isMouseOver ? 1.0f : 0.0f;

            float maxSrcX = _bufW - 1.001f;
            float maxSrcY = _bufH - 1.001f;
            int stride = _stride;

            fixed (byte* pFrost = _frostedLayer)
            fixed (byte* pRim = _rimLayer)
            fixed (byte* pDst = _output)
            {
                for (int y = ny0; y < ny1; y++)
                {
                    byte* dstRow = pDst + (y * stride);
                    float qy = y - yBot;

                    // Subtle top-down glass luminosity gradient
                    float vGrad = (1f - (y / Math.Max(1f, notchH))) * 0.045f;

                    for (int x = nx0; x < nx1; x++)
                    {
                        float dx = x - cx;
                        float absDx = dx < 0 ? -dx : dx;
                        float qx = absDx - hx;

                        float d;
                        float nx;
                        float ny;

                        if (qx > 0f && qy > 0f)
                        {
                            float len = MathF.Sqrt(qx * qx + qy * qy);
                            if (len > 0.0001f)
                            {
                                float invLen = 1f / len;
                                d = clampedBotR - len;
                                nx = (dx >= 0f ? -qx : qx) * invLen;
                                ny = -qy * invLen;
                            }
                            else
                            {
                                d = clampedBotR;
                                nx = 0f;
                                ny = -1f;
                            }
                        }
                        else if (qx > qy)
                        {
                            d = clampedBotR - qx;
                            nx = dx >= 0f ? -1f : 1f;
                            ny = 0f;
                        }
                        else
                        {
                            d = clampedBotR - qy;
                            nx = 0f;
                            ny = -1f;
                        }

                        float rCol, gCol, bCol;
                        float rimSpec = 0f;
                        float innerBounce = 0f;

                        if (d >= 0f && d < bevel)
                        {
                            // Curved optical glass bezel: Snell's Law inward refraction + crisp lens blend
                            float u = 1f - (d * invBevel);
                            float bend = u * u * u;
                            float disp = bend * refractMax;

                            float magX = (x - cx) * -0.014f;
                            float magY = (y - cy) * -0.014f;

                            // Delicate, realistic chromatic dispersion along curved rim (no neon!)
                            float gx = Math.Clamp(x + magX + nx * disp, 0f, maxSrcX);
                            float gy = Math.Clamp(y + magY + ny * disp, 0f, maxSrcY);

                            float rx = Math.Clamp(x + magX + nx * (disp * 0.90f), 0f, maxSrcX);
                            float ry = Math.Clamp(y + magY + ny * (disp * 0.90f), 0f, maxSrcY);

                            float bx = Math.Clamp(x + magX + nx * (disp * 1.10f), 0f, maxSrcX);
                            float by = Math.Clamp(y + magY + ny * (disp * 1.10f), 0f, maxSrcY);

                            // Smoothly transition from calm frosted interior to sharper refracted rim optics
                            float rimSharpness = u * u * 0.85f;
                            float invSharp = 1f - rimSharpness;

                            float fR = SampleChannelBilinear(pFrost, stride, gx, gy, 2);
                            float fG = SampleChannelBilinear(pFrost, stride, gx, gy, 1);
                            float fB = SampleChannelBilinear(pFrost, stride, gx, gy, 0);

                            float cR = SampleChannelBilinear(pRim, stride, rx, ry, 2);
                            float cG = SampleChannelBilinear(pRim, stride, gx, gy, 1);
                            float cB = SampleChannelBilinear(pRim, stride, bx, by, 0);

                            rCol = fR * invSharp + cR * rimSharpness;
                            gCol = fG * invSharp + cG * rimSharpness;
                            bCol = fB * invSharp + cB * rimSharpness;

                            // Dual-angle Apple Fresnel specular catchlight right on outer lip (0..2.8px)
                            if (d < 2.8f)
                            {
                                float rt = 1f - (d / 2.8f);
                                float rimCurve = rt * rt;

                                float dotTL = MathF.Max(0f, nx * 0.72f - ny * 0.45f);
                                float dotBR = MathF.Max(0f, -nx * 0.42f - ny * 0.86f);

                                float cursorRim = 0f;
                                if (cursorActive > 0f)
                                {
                                    float cdx = curPx - x;
                                    float cdy = curPy - y;
                                    cursorRim = MathF.Exp(-(cdx * cdx + cdy * cdy) * 0.00022f) * 0.34f;
                                }

                                rimSpec = rimCurve * (0.14f + dotTL * 0.56f + dotBR * 0.36f + cursorRim);
                            }

                            // Soft internal caustic luminous ring just inside the bevel (2.5..8px)
                            if (d > 2.4f && d < 8.0f)
                            {
                                float bt = (d - 2.4f) / 5.6f;
                                innerBounce = MathF.Sin(bt * MathF.PI) * 0.055f;
                            }
                        }
                        else
                        {
                            // Calm frosted crystal interior with subtle convex magnification
                            float sx = Math.Clamp(x + (x - cx) * -0.014f, 0f, maxSrcX);
                            float sy = Math.Clamp(y + (y - cy) * -0.014f, 0f, maxSrcY);

                            int ix = (int)sx;
                            int iy = (int)sy;
                            byte* p = pFrost + (iy * stride) + (ix * 4);
                            bCol = p[0];
                            gCol = p[1];
                            rCol = p[2];
                        }

                        // Refined Apple vibrancy (1.22x — clean, natural, never oversaturated)
                        float luma = 0.2126f * rCol + 0.7152f * gCol + 0.0722f * bCol;
                        const float sat = 1.22f;
                        rCol = luma + (rCol - luma) * sat;
                        gCol = luma + (gCol - luma) * sat;
                        bCol = luma + (bCol - luma) * sat;

                        // Smoked crystal adaptive tint
                        rCol = rCol * invVeil + baseTintR;
                        gCol = gCol * invVeil + baseTintG;
                        bCol = bCol * invVeil + baseTintB;

                        // Subtle cursor-following liquid surface sheen
                        float cursorGlow = 0f;
                        if (cursorActive > 0f)
                        {
                            float cdx = curPx - x;
                            float cdy = curPy - y;
                            cursorGlow = MathF.Exp(-(cdx * cdx + cdy * cdy) * 0.00014f) * 0.075f;
                        }

                        float addLight = (vGrad + innerBounce + cursorGlow + rimSpec) * 255f;

                        float outR = rCol + addLight * 0.98f;
                        float outG = gCol + addLight * 0.99f;
                        float outB = bCol + addLight * 1.02f;

                        byte* dst = dstRow + (x * 4);
                        dst[0] = (byte)(outB < 0f ? 0 : (outB > 255f ? 255 : (int)outB));
                        dst[1] = (byte)(outG < 0f ? 0 : (outG > 255f ? 255 : (int)outG));
                        dst[2] = (byte)(outR < 0f ? 0 : (outR > 255f ? 255 : (int)outR));
                        dst[3] = 255;
                    }
                }
            }

            int dirtyW = Math.Max(1, nx1 - nx0);
            int dirtyH = Math.Max(1, ny1 - ny0);
            int dirtyOffset = (ny0 * _stride) + (nx0 * 4);
            _bitmap.WritePixels(
                new Int32Rect(nx0, ny0, dirtyW, dirtyH),
                _output,
                _stride,
                dirtyOffset);

            return _bitmap;
        }
    }

    private static byte[]? CaptureScreenRectGdi(int srcX, int srcY, int srcW, int srcH, int targetW, int targetH)
    {
        IntPtr screenDc = Win32Interop.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return null;

        IntPtr memDc = IntPtr.Zero;
        IntPtr hBitmap = IntPtr.Zero;
        IntPtr oldBitmap = IntPtr.Zero;

        try
        {
            memDc = Win32Interop.CreateCompatibleDC(screenDc);
            if (memDc == IntPtr.Zero) return null;

            var bmi = new Win32Interop.BITMAPINFO
            {
                bmiHeader = new Win32Interop.BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<Win32Interop.BITMAPINFOHEADER>(),
                    biWidth = targetW,
                    biHeight = -targetH,
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0
                }
            };

            hBitmap = Win32Interop.CreateDIBSection(
                memDc, ref bmi, Win32Interop.DIB_RGB_COLORS,
                out IntPtr dibBits, IntPtr.Zero, 0);

            if (hBitmap == IntPtr.Zero || dibBits == IntPtr.Zero)
                return null;

            oldBitmap = Win32Interop.SelectObject(memDc, hBitmap);
            Win32Interop.SetStretchBltMode(memDc, Win32Interop.HALFTONE);
            Win32Interop.SetBrushOrgEx(memDc, 0, 0, IntPtr.Zero);

            bool ok = Win32Interop.StretchBlt(
                memDc, 0, 0, targetW, targetH,
                screenDc, srcX, srcY, srcW, srcH,
                Win32Interop.SRCCOPY);

            if (!ok) return null;

            byte[] buffer = new byte[targetW * targetH * 4];
            Marshal.Copy(dibBits, buffer, 0, buffer.Length);
            return buffer;
        }
        finally
        {
            if (memDc != IntPtr.Zero)
            {
                if (oldBitmap != IntPtr.Zero) Win32Interop.SelectObject(memDc, oldBitmap);
                if (hBitmap != IntPtr.Zero) Win32Interop.DeleteObject(hBitmap);
                Win32Interop.DeleteDC(memDc);
            }
            Win32Interop.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private void BuildOpticalSourceLayers(byte[] rawPixels, int width, int height)
    {
        int totalBytes = width * height * 4;
        byte[] temp = new byte[totalBytes];
        byte[] rim = new byte[totalBytes];
        byte[] frosted = new byte[totalBytes];

        // 1. Crisp Rim Layer (radius 2px — preserves wallpaper lines for realistic curved lens warping)
        BoxBlurPass(rawPixels, temp, rim, width, height, radius: 2);

        // 2. Smooth Frosted Center Layer (2 chained passes of radius 6px -> silky Gaussian-like crystal blur)
        BoxBlurPass(rim, temp, frosted, width, height, radius: 6);
        BoxBlurPass(frosted, temp, frosted, width, height, radius: 6);

        lock (_bufferLock)
        {
            _bufW = width;
            _bufH = height;
            _stride = width * 4;
            _rimLayer = rim;
            _frostedLayer = frosted;
            if (_output.Length != totalBytes)
                _output = new byte[totalBytes];
            _hasCleanBackdrop = true;
        }
    }

    private void TryLoadWallpaperFallback(int srcX, int srcY, int srcW, int srcH, int targetW, int targetH)
    {
        try
        {
            var sb = new StringBuilder(512);
            if (!Win32Interop.SystemParametersInfo(Win32Interop.SPI_GETDESKWALLPAPER, (uint)sb.Capacity, sb, 0))
                return;

            string path = sb.ToString();
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return;

            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();

            double screenW = Math.Max(1, SystemParameters.PrimaryScreenWidth);
            double screenH = Math.Max(1, SystemParameters.PrimaryScreenHeight);
            double scaleX = bmp.PixelWidth / screenW;
            double scaleY = bmp.PixelHeight / screenH;

            int cropX = Math.Clamp((int)(srcX * scaleX), 0, Math.Max(0, bmp.PixelWidth - 2));
            int cropY = Math.Clamp((int)(srcY * scaleY), 0, Math.Max(0, bmp.PixelHeight - 2));
            int cropW = Math.Clamp((int)(srcW * scaleX), 1, bmp.PixelWidth - cropX);
            int cropH = Math.Clamp((int)(srcH * scaleY), 1, bmp.PixelHeight - cropY);

            var cropped = new CroppedBitmap(bmp, new Int32Rect(cropX, cropY, cropW, cropH));
            var scaled = new TransformedBitmap(cropped, new ScaleTransform((double)targetW / cropW, (double)targetH / cropH));
            var bgra = new FormatConvertedBitmap(scaled, PixelFormats.Bgra32, null, 0);

            int stride = targetW * 4;
            byte[] raw = new byte[stride * targetH];
            bgra.CopyPixels(new Int32Rect(0, 0, Math.Min(targetW, bgra.PixelWidth), Math.Min(targetH, bgra.PixelHeight)), raw, stride, 0);

            BuildOpticalSourceLayers(raw, targetW, targetH);
        }
        catch { }
    }

    private static unsafe float SampleChannelBilinear(byte* src, int stride, float fx, float fy, int channelOffset)
    {
        int x0 = (int)fx;
        int y0 = (int)fy;
        float tx = fx - x0;
        float ty = fy - y0;

        byte* row0 = src + (y0 * stride) + (x0 * 4) + channelOffset;
        byte* row1 = row0 + stride;

        float c00 = row0[0];
        float c10 = row0[4];
        float c01 = row1[0];
        float c11 = row1[4];

        float top = c00 + (c10 - c00) * tx;
        float bot = c01 + (c11 - c01) * tx;
        return top + (bot - top) * ty;
    }

    private static unsafe void BoxBlurPass(byte[] src, byte[] temp, byte[] dst, int width, int height, int radius)
    {
        int stride = width * 4;
        int diam = (radius * 2) + 1;
        float invDiam = 1f / diam;

        fixed (byte* pSrc = src)
        fixed (byte* pTmp = temp)
        fixed (byte* pDst = dst)
        {
            // Horizontal pass (src -> temp)
            for (int y = 0; y < height; y++)
            {
                byte* sRow = pSrc + (y * stride);
                byte* tRow = pTmp + (y * stride);

                int sumB = 0, sumG = 0, sumR = 0;
                for (int k = -radius; k <= radius; k++)
                {
                    int sx = Math.Clamp(k, 0, width - 1) * 4;
                    sumB += sRow[sx];
                    sumG += sRow[sx + 1];
                    sumR += sRow[sx + 2];
                }

                for (int x = 0; x < width; x++)
                {
                    int ox = x * 4;
                    tRow[ox]     = (byte)(sumB * invDiam);
                    tRow[ox + 1] = (byte)(sumG * invDiam);
                    tRow[ox + 2] = (byte)(sumR * invDiam);
                    tRow[ox + 3] = 255;

                    int remX = Math.Clamp(x - radius, 0, width - 1) * 4;
                    int addX = Math.Clamp(x + radius + 1, 0, width - 1) * 4;

                    sumB += sRow[addX]     - sRow[remX];
                    sumG += sRow[addX + 1] - sRow[remX + 1];
                    sumR += sRow[addX + 2] - sRow[remX + 2];
                }
            }

            // Vertical pass (temp -> dst)
            for (int x = 0; x < width; x++)
            {
                int ox = x * 4;
                int sumB = 0, sumG = 0, sumR = 0;

                for (int k = -radius; k <= radius; k++)
                {
                    int sy = Math.Clamp(k, 0, height - 1);
                    byte* p = pTmp + (sy * stride) + ox;
                    sumB += p[0];
                    sumG += p[1];
                    sumR += p[2];
                }

                for (int y = 0; y < height; y++)
                {
                    byte* d = pDst + (y * stride) + ox;
                    d[0] = (byte)(sumB * invDiam);
                    d[1] = (byte)(sumG * invDiam);
                    d[2] = (byte)(sumR * invDiam);
                    d[3] = 255;

                    int remY = Math.Clamp(y - radius, 0, height - 1);
                    int addY = Math.Clamp(y + radius + 1, 0, height - 1);

                    byte* pRem = pTmp + (remY * stride) + ox;
                    byte* pAdd = pTmp + (addY * stride) + ox;

                    sumB += pAdd[0] - pRem[0];
                    sumG += pAdd[1] - pRem[1];
                    sumR += pAdd[2] - pRem[2];
                }
            }
        }
    }

    public void Dispose()
    {
        _disposed = true;
    }
}
