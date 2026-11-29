using System;
using System.Drawing;
using System.Runtime.InteropServices;

// GPU screen capture (DXGI Desktop Duplication, Windows 8+). Grabbing a 1080p frame with GDI takes ~80 ms, far over the
// 33 ms a 30 fps video allows, which is what made recordings stutter; duplication hands over the frame the GPU already has.
// Calls go straight through the COM vtables, so no DirectX wrapper library is needed.
namespace VietDang.VTool
{
    internal sealed class DesktopDuplication : IDisposable
    {
        private const int WaitTimeout = unchecked((int)0x887A0027), AccessLost = unchecked((int)0x887A0026);
        private static readonly Guid FactoryId = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        private static readonly Guid Output1Id = new Guid("00cddea8-939b-4b83-a340-a685226666cc");
        private static readonly Guid Texture2DId = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

        private readonly Rectangle _area;   // in screen coordinates
        private Rectangle _monitor;         // the output's desktop rectangle
        private IntPtr _adapter, _output1, _device, _context, _duplication, _staging;

        // Throws when the area is not inside one monitor or duplication is not available; the caller falls back to GDI.
        internal DesktopDuplication(Rectangle area)
        {
            _area = area;
            try { Open(); }
            catch { Dispose(); throw; }
        }

        private void Open()
        {
            IntPtr factory;
            Guid id = FactoryId;
            Check(CreateDXGIFactory1(ref id, out factory));
            try
            {
                for (int a = 0; _output1 == IntPtr.Zero; a++)
                {
                    IntPtr adapter;
                    if (Call<EnumFn>(factory, 7)(factory, a, out adapter) < 0) break;
                    for (int o = 0; ; o++)
                    {
                        IntPtr output;
                        if (Call<EnumFn>(adapter, 7)(adapter, o, out output) < 0) break;
                        OutputDesc desc;
                        Check(Call<OutputDescFn>(output, 7)(output, out desc));
                        var bounds = Rectangle.FromLTRB(desc.Left, desc.Top, desc.Right, desc.Bottom);
                        if (desc.Attached && bounds.Contains(_area) && desc.Rotation <= 1)
                        {
                            Guid output1 = Output1Id;
                            Check(Marshal.QueryInterface(output, ref output1, out _output1));
                            _monitor = bounds;
                            _adapter = adapter;
                            Marshal.AddRef(adapter);
                        }
                        Marshal.Release(output);
                        if (_output1 != IntPtr.Zero) break;
                    }
                    Marshal.Release(adapter);
                }
            }
            finally { Marshal.Release(factory); }
            if (_output1 == IntPtr.Zero) throw new NotSupportedException("Vùng ghi không nằm gọn trong một màn hình.");

            int level;
            Check(D3D11CreateDevice(_adapter, 0, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7, out _device, out level, out _context));
            Check(Call<DuplicateFn>(_output1, 22)(_output1, _device, out _duplication));

            var desc2 = new TextureDesc
            {
                Width = _area.Width, Height = _area.Height, MipLevels = 1, ArraySize = 1, Format = 87 /* B8G8R8A8 */,
                SampleCount = 1, Usage = 3 /* staging */, CpuAccess = 0x20000 /* read */
            };
            Check(Call<CreateTextureFn>(_device, 5)(_device, ref desc2, IntPtr.Zero, out _staging));
        }

        // Copies the newest screen image of the area into dest (top-down BGRA, stride = width * 4).
        // Returns false when nothing changed on screen since the last call; dest then still holds that frame.
        internal bool Grab(IntPtr dest, int timeoutMs)
        {
            FrameInfo info;
            IntPtr resource;
            int hr = Call<AcquireFn>(_duplication, 8)(_duplication, timeoutMs, out info, out resource);
            if (hr == WaitTimeout) return false;
            if (hr == AccessLost)
            {
                // Resolution change, UAC prompt, full-screen game…: start a new duplication and keep going.
                Marshal.Release(_duplication);
                _duplication = IntPtr.Zero;
                Check(Call<DuplicateFn>(_output1, 22)(_output1, _device, out _duplication));
                return false;
            }
            Check(hr);
            try
            {
                if (info.LastPresentTime == 0) return false; // only the pointer moved; the image is unchanged
                IntPtr texture;
                Guid texId = Texture2DId;
                Check(Marshal.QueryInterface(resource, ref texId, out texture));
                try
                {
                    var box = new Box { Left = _area.X - _monitor.X, Top = _area.Y - _monitor.Y, Right = _area.Right - _monitor.X, Bottom = _area.Bottom - _monitor.Y, Back = 1 };
                    Call<CopyRegionFn>(_context, 46)(_context, _staging, 0, 0, 0, 0, texture, 0, ref box);
                }
                finally { Marshal.Release(texture); }
            }
            finally
            {
                Marshal.Release(resource);
                Call<ReleaseFrameFn>(_duplication, 14)(_duplication);
            }
            Mapped map;
            Check(Call<MapFn>(_context, 14)(_context, _staging, 0, 1 /* read */, 0, out map));
            try
            {
                int row = _area.Width * 4;
                for (int y = 0; y < _area.Height; y++) CopyMemory(dest + y * row, map.Data + y * map.RowPitch, (UIntPtr)row);
            }
            finally { Call<UnmapFn>(_context, 15)(_context, _staging, 0); }
            return true;
        }

        public void Dispose()
        {
            foreach (IntPtr p in new[] { _staging, _duplication, _context, _device, _output1, _adapter }) if (p != IntPtr.Zero) Marshal.Release(p);
            _staging = _duplication = _context = _device = _output1 = _adapter = IntPtr.Zero;
        }

        private static T Call<T>(IntPtr obj, int slot) where T : class
        {
            IntPtr fn = Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj), slot * IntPtr.Size);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(fn, typeof(T));
        }
        private static void Check(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr); }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct OutputDesc
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
            public int Left, Top, Right, Bottom;
            [MarshalAs(UnmanagedType.Bool)] public bool Attached;
            public int Rotation;
            public IntPtr Monitor;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct FrameInfo
        {
            public long LastPresentTime, LastMouseUpdateTime;
            public int AccumulatedFrames, RectsCoalesced, ProtectedContentMaskedOut, PointerX, PointerY, PointerVisible, TotalMetadataBufferSize, PointerShapeBufferSize;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct TextureDesc { public int Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality, Usage, BindFlags, CpuAccess, MiscFlags; }
        [StructLayout(LayoutKind.Sequential)] private struct Box { public int Left, Top, Front, Right, Bottom, Back; }
        [StructLayout(LayoutKind.Sequential)] private struct Mapped { public IntPtr Data; public int RowPitch, DepthPitch; }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int EnumFn(IntPtr self, int index, out IntPtr result);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int OutputDescFn(IntPtr self, out OutputDesc desc);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int DuplicateFn(IntPtr self, IntPtr device, out IntPtr duplication);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CreateTextureFn(IntPtr self, ref TextureDesc desc, IntPtr data, out IntPtr texture);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int AcquireFn(IntPtr self, int timeoutMs, out FrameInfo info, out IntPtr resource);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int ReleaseFrameFn(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void CopyRegionFn(IntPtr self, IntPtr dst, int dstSub, int x, int y, int z, IntPtr src, int srcSub, ref Box box);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int MapFn(IntPtr self, IntPtr resource, int sub, int type, int flags, out Mapped mapped);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate void UnmapFn(IntPtr self, IntPtr resource, int sub);

        [DllImport("dxgi.dll")] private static extern int CreateDXGIFactory1(ref Guid id, out IntPtr factory);
        [DllImport("d3d11.dll")] private static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, int flags, IntPtr levels, int levelCount, int sdkVersion, out IntPtr device, out int level, out IntPtr context);
        [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory")] private static extern void CopyMemory(IntPtr dest, IntPtr src, UIntPtr count);
    }
}
