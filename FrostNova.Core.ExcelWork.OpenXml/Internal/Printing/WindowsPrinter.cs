using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace FrostNova.Core.ExcelWork.Internal.Printing
{
    /// <summary>Sends pages to a printer of Windows as text and lines, not as pictures.</summary>
    [SupportedOSPlatform("windows")]
    internal sealed class WindowsPrinter : IDisposable
    {
        // Positions are handed over in hundredths of a point; the device rounds them to its dots.
        private const double Unit = 100;

        private readonly IntPtr _device;
        private readonly Dictionary<(FontChoice, int), IntPtr> _fonts = new();
        private readonly Dictionary<(IntPtr, FontFace), bool> _isSameFont = new();
        private readonly Dictionary<Bitmap, byte[]> _images = new();
        private readonly HashSet<string> _added = new();
        private readonly Action<string> _omit;

        private WindowsPrinter(IntPtr device, Action<string> omit) => (_device, _omit) = (device, omit);

        #region printers

        public static List<string> Names()
        {
            const int local = 2, connections = 4;
            EnumPrintersW(local | connections, null, 4, IntPtr.Zero, 0, out int size, out _);
            var result = new List<string>();
            if (size == 0) return result;
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (!EnumPrintersW(local | connections, null, 4, buffer, size, out _, out int count)) throw new Win32Exception();
                // PRINTER_INFO_4: name, server, attributes
                for (int i = 0; i < count; i++) result.Add(Marshal.PtrToStringUni(Marshal.ReadIntPtr(buffer, i * 3 * IntPtr.Size))!);
            }
            finally { Marshal.FreeHGlobal(buffer); }
            return result;
        }

        public static string? Default()
        {
            int size = 0;
            GetDefaultPrinterW(null, ref size);
            if (size == 0) return null;
            var name = new char[size];
            return GetDefaultPrinterW(name, ref size) ? new string(name).TrimEnd('\0') : null;
        }

        #endregion

        public static void Print(IReadOnlyList<PrintPage> pages, string printer, PrinterOptions options, string document, Action<string> omit)
        {
            if (!OpenPrinterW(printer, out var handle, IntPtr.Zero)) throw new InvalidOperationException($"Printer '{printer}' was not found or cannot be used.", new Win32Exception());
            IntPtr settings = IntPtr.Zero;
            try
            {
                int size = DocumentPropertiesW(IntPtr.Zero, handle, printer, IntPtr.Zero, IntPtr.Zero, 0);
                if (size <= 0) throw new Win32Exception();
                settings = Marshal.AllocHGlobal(size);
                const int output = 2, input = 8;
                if (DocumentPropertiesW(IntPtr.Zero, handle, printer, settings, IntPtr.Zero, output) < 0) throw new Win32Exception();
                void Prepare(PrintPage page, bool isFirst)
                {
                    // Members of DEVMODEW by their position; the bits in dmFields say which ones count.
                    void Set(int offset, int value, int field)
                    {
                        Marshal.WriteInt16(settings, offset, (short)value);
                        Marshal.WriteInt32(settings, 72, Marshal.ReadInt32(settings, 72) | field);
                    }
                    Set(76, page.IsLandscape ? 2 : 1, 0x1);
                    Set(78, page.Paper, 0x2);
                    Marshal.WriteInt32(settings, 72, Marshal.ReadInt32(settings, 72) & ~0xC);
                    Set(86, options.Copies, 0x100);
                    Set(100, options.Collate ? 1 : 0, 0x8000);
                    if (options.Duplex != PrinterDuplex.PrinterDefault) Set(94, options.Duplex switch { PrinterDuplex.LongEdge => 2, PrinterDuplex.ShortEdge => 3, _ => 1 }, 0x1000);
                    if (options.Color is { } color) Set(92, color ? 2 : 1, 0x800);
                    if (DocumentPropertiesW(IntPtr.Zero, handle, printer, settings, settings, input | output) < 0 && isFirst) throw new Win32Exception();
                }
                Prepare(pages[0], true);
                var device = CreateDCW("WINSPOOL", printer, null, settings);
                if (device == IntPtr.Zero) throw new InvalidOperationException($"Printer '{printer}' cannot be used.", new Win32Exception());
                using var target = new WindowsPrinter(device, omit);
                // Not every driver makes copies itself.
                int copies = options.Copies > 1 && Math.Max(1, DeviceCapabilitiesW(printer, null, 18, IntPtr.Zero, IntPtr.Zero)) < options.Copies ? options.Copies : 1;
                var info = new DocInfo { Size = Marshal.SizeOf<DocInfo>(), Name = document, Output = options.OutputFile == null ? null : Path.GetFullPath(options.OutputFile) };
                if (StartDocW(device, ref info) <= 0) throw new Win32Exception();
                try
                {
                    PrintPage? last = pages[0];
                    foreach (var page in options.Collate ? Enumerable.Repeat(pages, copies).SelectMany(p => p) : pages.SelectMany(p => Enumerable.Repeat(p, copies)))
                    {
                        if (page.Paper != last.Paper || page.IsLandscape != last.IsLandscape)
                        {
                            Prepare(page, false);
                            if (ResetDCW(device, settings) == IntPtr.Zero) throw new Win32Exception();
                        }
                        last = page;
                        if (StartPage(device) <= 0) throw new Win32Exception();
                        target.Draw(page);
                        if (EndPage(device) <= 0) throw new Win32Exception();
                    }
                    if (EndDoc(device) <= 0) throw new Win32Exception();
                }
                catch
                {
                    AbortDoc(device);
                    throw;
                }
            }
            finally
            {
                if (settings != IntPtr.Zero) Marshal.FreeHGlobal(settings);
                ClosePrinter(handle);
            }
        }

        private static int I(double points) => (int)Math.Round(points * Unit);

        private void Draw(PrintPage page)
        {
            const int logPixelsX = 88, logPixelsY = 90, physicalWidth = 110, physicalHeight = 111, physicalOffsetX = 112, physicalOffsetY = 113;
            double dotsX = GetDeviceCaps(_device, logPixelsX) / 72.0, dotsY = GetDeviceCaps(_device, logPixelsY) / 72.0;
            double wide = GetDeviceCaps(_device, physicalWidth) / dotsX, high = GetDeviceCaps(_device, physicalHeight) / dotsY;
            if (wide > 0 && (Math.Abs(wide - page.Width) > 9 || Math.Abs(high - page.Height) > 9)) _omit($"The printer used paper of {wide / 72 * 25.4:0} x {high / 72 * 25.4:0} mm instead of {page.Width / 72 * 25.4:0} x {page.Height / 72 * 25.4:0} mm.");
            int saved = SaveDC(_device);
            SetGraphicsMode(_device, 2); // advanced, which allows transformations
            SetBkMode(_device, 1);
            SetPolyFillMode(_device, 2);
            var place = new Matrix { M11 = (float)(dotsX / Unit), M22 = (float)(dotsY / Unit), Dx = -GetDeviceCaps(_device, physicalOffsetX), Dy = -GetDeviceCaps(_device, physicalOffsetY) };
            SetWorldTransform(_device, ref place);
            foreach (var item in page.Flat)
            {
                switch (item)
                {
                    case PathItem path: Draw(path); break;
                    case TextItem text: Draw(text); break;
                    case ImageItem image: Draw(image); break;
                    case ClipItem clip:
                        SaveDC(_device);
                        ClipTo(clip.X, clip.Y, clip.Width, clip.Height);
                        break;
                    case TurnItem turn:
                        SaveDC(_device);
                        Turn(turn.Angle, turn.X, turn.Y);
                        break;
                    case UnclipItem: RestoreDC(_device, -1); break;
                }
            }
            RestoreDC(_device, saved);
        }

        private void ClipTo(double x, double y, double width, double height)
        {
            // A path is clipped correctly under a rotation, too.
            BeginPath(_device);
            Trace(Outline.Rectangle(x, y, width, height));
            EndPath(_device);
            if (width <= 0 || height <= 0 || !SelectClipPath(_device, 1)) IntersectClipRect(_device, 0, 0, 0, 0);
        }

        /// <summary>Turn what follows clockwise around a point.</summary>
        private void Turn(double degrees, double x, double y)
        {
            double cos = Math.Cos(degrees * Math.PI / 180), sin = Math.Sin(degrees * Math.PI / 180), px = x * Unit, py = y * Unit;
            var turn = new Matrix { M11 = (float)cos, M12 = (float)sin, M21 = (float)-sin, M22 = (float)cos, Dx = (float)(px - px * cos + py * sin), Dy = (float)(py - px * sin - py * cos) };
            ModifyWorldTransform(_device, ref turn, 2);
        }

        private void Trace(Outline outline)
        {
            foreach (var s in outline.Steps)
            {
                switch (s.Kind)
                {
                    case 'M': MoveToEx(_device, I(s.X), I(s.Y), IntPtr.Zero); break;
                    case 'L': LineTo(_device, I(s.X), I(s.Y)); break;
                    case 'C': PolyBezierTo(_device, [new Dot(I(s.X1), I(s.Y1)), new Dot(I(s.X2), I(s.Y2)), new Dot(I(s.X), I(s.Y))], 3); break;
                    case 'Z': CloseFigure(_device); break;
                }
            }
        }

        private static int Rgb(Color c) => c.R | c.G << 8 | c.B << 16;

        private void Draw(PathItem item)
        {
            if (item.Fill is { } fill)
            {
                BeginPath(_device);
                Trace(item.Outline);
                EndPath(_device);
                var brush = CreateSolidBrush(Rgb(fill));
                var old = SelectObject(_device, brush);
                FillPath(_device);
                SelectObject(_device, old);
                DeleteObject(brush);
            }
            if (item.Stroke is { } stroke && item.Width > 0)
            {
                const int geometric = 0x10000, flat = 0x200, miter = 0x2000, userStyle = 7;
                var brush = new LogBrush { Color = Rgb(stroke) };
                var dashes = item.Dashes?.Select(d => Math.Max(1, I(d))).ToArray();
                var pen = ExtCreatePen(geometric | flat | miter | (dashes == null ? 0 : userStyle), Math.Max(1, I(item.Width)), ref brush, dashes?.Length ?? 0, dashes);
                var old = SelectObject(_device, pen);
                BeginPath(_device);
                Trace(item.Outline);
                EndPath(_device);
                StrokePath(_device);
                SelectObject(_device, old);
                DeleteObject(pen);
            }
        }

        private void Draw(TextItem item)
        {
            int height = I(item.Size);
            if (height <= 0) return;
            if (!_fonts.TryGetValue((item.Font, height), out var font))
            {
                // Fonts that are not installed are lent to this process.
                if (_added.Add(item.Font.Face.Path) && !item.Font.Face.Path.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), StringComparison.OrdinalIgnoreCase)) AddFontResourceExW(item.Font.Face.Path, 0x10, IntPtr.Zero);
                var name = item.Font.Face.Family;
                font = CreateFontW(-height, 0, 0, 0, item.Font.FakeBold ? 700 : item.Font.Face.Weight, item.Font.FakeItalic || item.Font.Face.IsItalic ? 1 : 0, 0, 0, 1, 7, 0, 0, 0, name.Length > 31 ? name[..31] : name);
                _fonts[(item.Font, height)] = font;
            }
            var old = SelectObject(_device, font);
            SetTextColor(_device, Rgb(item.Color));
            SetTextAlign(_device, 24); // on the baseline
            if (item.Angle != 0)
            {
                SaveDC(_device);
                Turn(-item.Angle, item.X, item.Y);
            }
            // Glyph numbers are only valid for the very font they were looked up in.
            if (!_isSameFont.TryGetValue((font, item.Font.Face), out bool isSame)) _isSameFont[(font, item.Font.Face)] = isSame = IsSame(item);
            var gaps = new int[item.Glyphs.Length];
            double at = 0;
            for (int i = 0; i < gaps.Length; i++) gaps[i] = I(item.X + (at += item.Advances[i])) - I(item.X + at - item.Advances[i]);
            int x = I(item.X), y = I(item.Y);
            if (isSame) ExtTextOutW(_device, x, y, 0x10, IntPtr.Zero, item.Glyphs, item.Glyphs.Length, gaps);
            else
            {
                var text = new StringBuilder();
                var widths = new List<int>();
                for (int i = 0; i < gaps.Length; i++)
                {
                    text.Append(new Rune(Math.Max(32, item.Characters[i])).ToString());
                    widths.Add(gaps[i]);
                    if (item.Characters[i] > 0xFFFF) widths.Add(0);
                }
                ExtTextOutW(_device, x, y, 0, IntPtr.Zero, text.ToString().Select(c => (ushort)c).ToArray(), text.Length, widths.ToArray());
            }
            if (item.Angle != 0) RestoreDC(_device, -1);
            SelectObject(_device, old);
        }

        private bool IsSame(TextItem item)
        {
            var characters = item.Characters.Where(c => c is > 32 and < 0x10000 && item.Font.Face.Glyph(c) != 0).Append('A').Append('0').Distinct().ToArray();
            var found = new ushort[characters.Length];
            GetGlyphIndicesW(_device, characters.Select(c => (ushort)c).ToArray(), characters.Length, found, 1);
            return characters.Zip(found).All(p => p.Second == item.Font.Face.Glyph(p.First) || p.Second == 0xFFFF && item.Font.Face.Glyph(p.First) == 0);
        }

        private void Draw(ImageItem item)
        {
            var image = item.Image;
            if (!_images.TryGetValue(image, out var pixels)) _images[image] = pixels = Pixels(image);
            if (pixels.Length == 0) return;
            var header = new BitmapHeader { Size = 40, Width = image.Width, Height = -image.Height, Planes = 1, Bits = 32 };
            double fullWidth = item.Width / Math.Max(0.001, 1 - item.CutLeft - item.CutRight), fullHeight = item.Height / Math.Max(0.001, 1 - item.CutTop - item.CutBottom);
            SaveDC(_device);
            ClipTo(item.X, item.Y, item.Width, item.Height);
            SetStretchBltMode(_device, 3);
            StretchDIBits(_device, I(item.X - fullWidth * item.CutLeft), I(item.Y - fullHeight * item.CutTop), I(fullWidth), I(fullHeight), 0, 0, image.Width, image.Height, pixels, ref header, 0, 0x00CC0020);
            RestoreDC(_device, -1);
        }

        /// <summary>The image as blue, green, red and an unused byte, on white where it is transparent.</summary>
        private byte[] Pixels(Bitmap image)
        {
            var result = new byte[image.Width * image.Height * 4];
            if (image.Jpeg != null)
            {
                var start = new GdiPlusStart { Version = 1 };
                if (GdiplusStartup(out var token, ref start, IntPtr.Zero) != 0) { _omit("A JPEG picture could not be read."); return []; }
                IntPtr stream = IntPtr.Zero, bitmap = IntPtr.Zero;
                var pin = GCHandle.Alloc(result, GCHandleType.Pinned);
                try
                {
                    stream = SHCreateMemStream(image.Jpeg, image.Jpeg.Length);
                    if (GdipCreateBitmapFromStream(stream, out bitmap) != 0) { _omit("A JPEG picture could not be read."); return []; }
                    var area = new Area { Width = image.Width, Height = image.Height };
                    var data = new BitmapData { Width = image.Width, Height = image.Height, Stride = image.Width * 4, Format = 0x22009, Scan0 = pin.AddrOfPinnedObject() };
                    // Read into the buffer given (4) for reading (1), as 32 bits.
                    if (GdipBitmapLockBits(bitmap, ref area, 1 | 4, 0x22009, ref data) != 0) { _omit("A JPEG picture could not be read."); return []; }
                    GdipBitmapUnlockBits(bitmap, ref data);
                }
                finally
                {
                    pin.Free();
                    if (bitmap != IntPtr.Zero) GdipDisposeImage(bitmap);
                    if (stream != IntPtr.Zero) Marshal.Release(stream);
                    GdiplusShutdown(token);
                }
                return result;
            }
            var pixels = image.Pixels!;
            for (int i = 0, n = image.Width * image.Height; i < n; i++)
            {
                int alpha = image.Alpha?[i] ?? 255;
                for (int k = 0; k < 3; k++)
                {
                    int value = image.Components == 1 ? pixels[i] : pixels[i * 3 + 2 - k];
                    result[i * 4 + k] = (byte)((value * alpha + 255 * (255 - alpha)) / 255);
                }
            }
            return result;
        }

        public void Dispose()
        {
            foreach (var font in _fonts.Values) DeleteObject(font);
            DeleteDC(_device);
            foreach (var path in _added) RemoveFontResourceExW(path, 0x10, IntPtr.Zero);
        }

        #region Windows

        private struct Matrix { public float M11, M12, M21, M22, Dx, Dy; }
        private readonly struct Dot(int x, int y) { public readonly int X = x, Y = y; }
        private struct Area { public int X, Y, Width, Height; }
        private struct LogBrush { public int Style, Color; public IntPtr Hatch; }
        private struct BitmapHeader { public int Size, Width, Height; public short Planes, Bits; public int Compression, ImageSize, XPerMeter, YPerMeter, Used, Important; }
        private struct BitmapData { public int Width, Height, Stride, Format; public IntPtr Scan0, Reserved; }
        private struct GdiPlusStart { public int Version; public IntPtr Callback; public int NoThread, NoCodecs; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DocInfo
        {
            public int Size;
            [MarshalAs(UnmanagedType.LPWStr)] public string Name;
            [MarshalAs(UnmanagedType.LPWStr)] public string? Output;
            [MarshalAs(UnmanagedType.LPWStr)] public string? DataType;
            public int Type;
        }

        private const string Spool = "winspool.drv", Gdi = "gdi32.dll", Plus = "gdiplus.dll";

        [DllImport(Spool, CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool EnumPrintersW(int flags, string? name, int level, IntPtr buffer, int size, out int needed, out int count);
        [DllImport(Spool, CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool GetDefaultPrinterW([Out] char[]? name, ref int size);
        [DllImport(Spool, CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool OpenPrinterW(string name, out IntPtr handle, IntPtr defaults);
        [DllImport(Spool)] private static extern bool ClosePrinter(IntPtr handle);
        [DllImport(Spool, CharSet = CharSet.Unicode, SetLastError = true)] private static extern int DocumentPropertiesW(IntPtr window, IntPtr printer, string name, IntPtr output, IntPtr input, int mode);
        [DllImport(Spool, CharSet = CharSet.Unicode)] private static extern int DeviceCapabilitiesW(string name, string? port, short capability, IntPtr output, IntPtr mode);

        [DllImport(Gdi, CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateDCW(string driver, string device, string? port, IntPtr mode);
        [DllImport(Gdi, SetLastError = true)] private static extern IntPtr ResetDCW(IntPtr dc, IntPtr mode);
        [DllImport(Gdi)] private static extern bool DeleteDC(IntPtr dc);
        [DllImport(Gdi, CharSet = CharSet.Unicode, SetLastError = true)] private static extern int StartDocW(IntPtr dc, ref DocInfo info);
        [DllImport(Gdi, SetLastError = true)] private static extern int EndDoc(IntPtr dc);
        [DllImport(Gdi)] private static extern int AbortDoc(IntPtr dc);
        [DllImport(Gdi, SetLastError = true)] private static extern int StartPage(IntPtr dc);
        [DllImport(Gdi, SetLastError = true)] private static extern int EndPage(IntPtr dc);
        [DllImport(Gdi)] private static extern int GetDeviceCaps(IntPtr dc, int index);
        [DllImport(Gdi)] private static extern int SaveDC(IntPtr dc);
        [DllImport(Gdi)] private static extern bool RestoreDC(IntPtr dc, int saved);
        [DllImport(Gdi)] private static extern int SetGraphicsMode(IntPtr dc, int mode);
        [DllImport(Gdi)] private static extern int SetBkMode(IntPtr dc, int mode);
        [DllImport(Gdi)] private static extern int SetPolyFillMode(IntPtr dc, int mode);
        [DllImport(Gdi)] private static extern int SetStretchBltMode(IntPtr dc, int mode);
        [DllImport(Gdi)] private static extern int SetTextAlign(IntPtr dc, int align);
        [DllImport(Gdi)] private static extern int SetTextColor(IntPtr dc, int color);
        [DllImport(Gdi)] private static extern bool SetWorldTransform(IntPtr dc, ref Matrix matrix);
        [DllImport(Gdi)] private static extern bool ModifyWorldTransform(IntPtr dc, ref Matrix matrix, int mode);
        [DllImport(Gdi)] private static extern bool BeginPath(IntPtr dc);
        [DllImport(Gdi)] private static extern bool EndPath(IntPtr dc);
        [DllImport(Gdi)] private static extern bool FillPath(IntPtr dc);
        [DllImport(Gdi)] private static extern bool StrokePath(IntPtr dc);
        [DllImport(Gdi)] private static extern bool CloseFigure(IntPtr dc);
        [DllImport(Gdi)] private static extern bool SelectClipPath(IntPtr dc, int mode);
        [DllImport(Gdi)] private static extern int IntersectClipRect(IntPtr dc, int left, int top, int right, int bottom);
        [DllImport(Gdi)] private static extern bool MoveToEx(IntPtr dc, int x, int y, IntPtr old);
        [DllImport(Gdi)] private static extern bool LineTo(IntPtr dc, int x, int y);
        [DllImport(Gdi)] private static extern bool PolyBezierTo(IntPtr dc, Dot[] points, int count);
        [DllImport(Gdi)] private static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
        [DllImport(Gdi)] private static extern bool DeleteObject(IntPtr item);
        [DllImport(Gdi)] private static extern IntPtr CreateSolidBrush(int color);
        [DllImport(Gdi)] private static extern IntPtr ExtCreatePen(int style, int width, ref LogBrush brush, int count, int[]? dashes);
        [DllImport(Gdi, CharSet = CharSet.Unicode)] private static extern IntPtr CreateFontW(int height, int width, int escapement, int orientation, int weight, int italic, int underline, int strike, int charset, int precision, int clip, int quality, int pitch, string name);
        [DllImport(Gdi, CharSet = CharSet.Unicode)] private static extern int AddFontResourceExW(string path, int flags, IntPtr reserved);
        [DllImport(Gdi, CharSet = CharSet.Unicode)] private static extern bool RemoveFontResourceExW(string path, int flags, IntPtr reserved);
        [DllImport(Gdi)] private static extern bool ExtTextOutW(IntPtr dc, int x, int y, int options, IntPtr area, ushort[] text, int count, int[] gaps);
        [DllImport(Gdi)] private static extern int GetGlyphIndicesW(IntPtr dc, ushort[] text, int count, [Out] ushort[] glyphs, int flags);
        [DllImport(Gdi)] private static extern int StretchDIBits(IntPtr dc, int x, int y, int width, int height, int fromX, int fromY, int fromWidth, int fromHeight, byte[] pixels, ref BitmapHeader header, int usage, int operation);

        [DllImport("shlwapi.dll")] private static extern IntPtr SHCreateMemStream(byte[] content, int size);
        [DllImport(Plus)] private static extern int GdiplusStartup(out IntPtr token, ref GdiPlusStart input, IntPtr output);
        [DllImport(Plus)] private static extern void GdiplusShutdown(IntPtr token);
        [DllImport(Plus)] private static extern int GdipCreateBitmapFromStream(IntPtr stream, out IntPtr bitmap);
        [DllImport(Plus)] private static extern int GdipDisposeImage(IntPtr image);
        [DllImport(Plus)] private static extern int GdipBitmapLockBits(IntPtr bitmap, ref Area area, int flags, int format, ref BitmapData data);
        [DllImport(Plus)] private static extern int GdipBitmapUnlockBits(IntPtr bitmap, ref BitmapData data);

        #endregion
    }
}
