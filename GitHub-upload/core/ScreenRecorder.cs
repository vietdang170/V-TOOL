using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

// Records a screen rectangle to an H.264/AAC MP4 with Windows' own Media Foundation encoders: no extra library or exe.
// Three threads: capture (paces the frames), encode (feeds the H.264 encoder) and audio (mixes mic + speaker loopback),
// so a slow encoder never delays the next screen grab.
namespace VietDang.VTool
{
    internal sealed class RecordOptions
    {
        internal bool Cursor = true, Mic, Speaker;
        internal string MicId = AudioSource.DefaultDevice, SpeakerId = AudioSource.DefaultDevice; // endpoint ids
    }

    internal sealed class ScreenRecorder
    {
        // 60 fps: at 30 a mouse drag or a scroll on a 60–144 Hz screen is sampled unevenly and looks jerky.
        internal const int Fps = 60;
        private const long Frame100ns = 10000000L / Fps;
        private readonly Rectangle _area;
        private readonly string _path, _temp;
        private readonly RecordOptions _options;
        private readonly ManualResetEvent _stop = new ManualResetEvent(false);
        private readonly object _writeLock = new object();
        private readonly Stopwatch _clock = new Stopwatch();
        private Thread _thread;
        private IMFSinkWriter _writer;
        private int _videoStream, _audioStream = -1;
        internal string Error { get; private set; }
        internal string Warning { get; private set; }
        internal string SavedPath { get; private set; }   // the finished video, once it is complete
        internal int Frames, Dropped; // frames sent to the encoder / skipped because it was behind
        internal event Action Finished;

        // H.264 needs even sizes, so the area loses at most one pixel on the right and bottom.
        internal ScreenRecorder(Rectangle area, string path, RecordOptions options)
        {
            _area = new Rectangle(area.X, area.Y, Math.Max(2, area.Width & ~1), Math.Max(2, area.Height & ~1));
            _path = path;
            _options = options;
            // Recorded into a hidden file and renamed only when complete, so nobody (a player, Explorer's thumbnails,
            // antivirus) opens a half-written MP4: that is what gave "cannot access local storage" (0x80070323).
            _temp = Path.Combine(Path.GetDirectoryName(path), "~" + Guid.NewGuid().ToString("N") + ".mp4");
        }

        internal Rectangle Area { get { return _area; } }

        internal void Start()
        {
            // Media Foundation objects are free-threaded; an MTA thread avoids marshalling every frame.
            _thread = new Thread(Run) { IsBackground = true, Name = "Screen recorder" };
            _thread.SetApartmentState(ApartmentState.MTA);
            _thread.Start();
        }

        internal void Stop() { _stop.Set(); }

        // Pause keeps the same file open; the time spent paused is taken out of the timeline, so the video continues
        // straight on from where it stopped: one MP4, no gap and no frozen frames, sound kept in step with picture.
        private readonly object _pauseLock = new object();
        private long _pausedTicks, _pauseStart = -1;
        internal bool Paused { get { lock (_pauseLock) return _pauseStart >= 0; } }
        internal void Pause() { lock (_pauseLock) if (_pauseStart < 0) _pauseStart = _clock.ElapsedTicks; }
        internal void Resume() { lock (_pauseLock) if (_pauseStart >= 0) { _pausedTicks += _clock.ElapsedTicks - _pauseStart; _pauseStart = -1; } }
        internal TimeSpan Elapsed { get { return TimeSpan.FromTicks(Now()); } } // recorded time, pauses left out

        internal void StopAndWait(int milliseconds) { Stop(); if (_thread != null) _thread.Join(milliseconds); }

        private void Run()
        {
            bool started = false, precise = false;
            AudioSource mic = null, speaker = null;
            DesktopDuplication gpu = null;
            // Frames travel from the capture thread to the encoder in a few reusable buffers; the encoder thread does
            // the Media Foundation allocation and copy, so the capture thread keeps the 60 fps pace even at 1440p.
            int frameBytes = _area.Width * _area.Height * 4;
            var pool = new IntPtr[5];
            var free = new BlockingCollection<IntPtr>();
            var queue = new BlockingCollection<KeyValuePair<IntPtr, long>>();
            Thread encoder = null, audio = null;
            try
            {
                precise = timeBeginPeriod(1) == 0;
                Check(MF.MFStartup(0x20070, 0));
                started = true;
                mic = OpenAudio(_options.Mic ? _options.MicId : null, false, "micro");
                speaker = OpenAudio(_options.Speaker ? _options.SpeakerId : null, true, "âm thanh hệ thống");
                try { gpu = new DesktopDuplication(_area); }
                catch (Exception) { gpu = null; } // vùng trải qua 2 màn hình, Windows 7, Remote Desktop…: dùng GDI chậm hơn

                CreateWriter(mic != null || speaker != null);
                for (int i = 0; i < pool.Length; i++) { pool[i] = Marshal.AllocHGlobal(frameBytes); free.Add(pool[i]); }
                encoder = new Thread(() =>
                {
                    foreach (KeyValuePair<IntPtr, long> frame in queue.GetConsumingEnumerable())
                    {
                        try { if (Error == null) WriteFrame(frame.Key, frame.Value, frameBytes); }
                        catch (Exception ex) { Error = ex.Message; _stop.Set(); }
                        finally { free.Add(frame.Key); }
                    }
                }) { IsBackground = true, Name = "Screen encoder" };
                encoder.SetApartmentState(ApartmentState.MTA);
                encoder.Start();

                _clock.Start();
                if (mic != null || speaker != null)
                {
                    audio = new Thread(() => MixAudio(mic, speaker)) { IsBackground = true, Name = "Screen audio" };
                    audio.SetApartmentState(ApartmentState.MTA);
                    audio.Start();
                }
                CaptureLoop(gpu, free, queue);
            }
            catch (Exception ex) { Error = ex.Message; }
            finally
            {
                queue.CompleteAdding();
                if (encoder != null) encoder.Join();
                _stop.Set();
                if (audio != null) audio.Join();
                // Finalize whenever frames were written, even after an error, so what was recorded stays playable.
                bool complete = false;
                if (_writer != null)
                {
                    if (Frames > 0) { try { Check(_writer.Finalize_()); complete = true; } catch (Exception ex) { if (Error == null) Error = ex.Message; } }
                    else if (Error == null) Error = "Video quá ngắn, chưa ghi được khung hình nào.";
                    Marshal.ReleaseComObject(_writer);
                }
                foreach (IntPtr memory in pool) if (memory != IntPtr.Zero) Marshal.FreeHGlobal(memory);
                if (gpu != null) gpu.Dispose();
                if (mic != null) mic.Dispose();
                if (speaker != null) speaker.Dispose();
                if (started) MF.MFShutdown();
                if (precise) timeEndPeriod(1);
                try
                {
                    if (complete) { SavedPath = FreeName(_path); File.Move(_temp, SavedPath); File.SetAttributes(SavedPath, FileAttributes.Normal); }
                    else if (File.Exists(_temp)) File.Delete(_temp);
                }
                catch (Exception ex) { if (Error == null) Error = ex.Message; }
                if (Finished != null) Finished();
            }
        }

        private AudioSource OpenAudio(string device, bool loopback, string what)
        {
            if (device == null) return null;
            try { return new AudioSource(device, loopback); }
            catch (Exception ex)
            {
                // ERROR_NOT_FOUND: the machine has no such device (no microphone / no speaker); record without it, no warning.
                if (Marshal.GetHRForException(ex) == unchecked((int)0x80070490)) return null;
                Warning =(Warning == null ? "" : Warning + "\n") + "Không ghi được " + what + " (" + ex.Message + ").";
                return null;
            }
        }

        private void CreateWriter(bool withAudio)
        {
            int w = _area.Width, h = _area.Height;
            IMFAttributes settings;
            Check(MF.MFCreateAttributes(out settings, 1));
            settings.SetUINT32(MF.HardwareTransforms, 1); // use the graphics card's encoder when it has one
            Check(MF.MFCreateSinkWriterFromURL(_temp, IntPtr.Zero, settings, out _writer));
            Marshal.ReleaseComObject(settings);
            try { File.SetAttributes(_temp, FileAttributes.Hidden); } catch (IOException) { }

            IMFMediaType output = NewType(MF.Video, MF.H264);
            output.SetUINT32(MF.AvgBitrate, (int)Math.Min(40000000L, Math.Max(3000000L, (long)w * h * 6)));
            output.SetUINT32(MF.InterlaceMode, 2); // progressive
            output.SetUINT64(MF.FrameSize, Pack(w, h));
            output.SetUINT64(MF.FrameRate, Pack(Fps, 1));
            output.SetUINT64(MF.PixelAspect, Pack(1, 1));
            Check(_writer.AddStream(output, out _videoStream));
            Marshal.ReleaseComObject(output);

            IMFMediaType input = NewType(MF.Video, MF.Rgb32);
            input.SetUINT32(MF.InterlaceMode, 2);
            input.SetUINT64(MF.FrameSize, Pack(w, h));
            input.SetUINT64(MF.FrameRate, Pack(Fps, 1));
            input.SetUINT64(MF.PixelAspect, Pack(1, 1));
            input.SetUINT32(MF.DefaultStride, w * 4); // positive stride = rows top-down, as captured
            Check(_writer.SetInputMediaType(_videoStream, input, IntPtr.Zero));
            Marshal.ReleaseComObject(input);

            if (withAudio)
            {
                IMFMediaType aac = NewType(MF.Audio, MF.Aac);
                SetPcm(aac, 24000); // 192 kbit/s
                Check(_writer.AddStream(aac, out _audioStream));
                Marshal.ReleaseComObject(aac);
                IMFMediaType pcm = NewType(MF.Audio, MF.Pcm);
                SetPcm(pcm, AudioSource.Rate * AudioSource.Channels * 2);
                pcm.SetUINT32(MF.AudioBlockAlign, AudioSource.Channels * 2);
                Check(_writer.SetInputMediaType(_audioStream, pcm, IntPtr.Zero));
                Marshal.ReleaseComObject(pcm);
            }
            Check(_writer.BeginWriting());
        }

        private static IMFMediaType NewType(Guid major, Guid sub)
        {
            IMFMediaType type;
            Check(MF.MFCreateMediaType(out type));
            type.SetGUID(MF.MajorType, major);
            type.SetGUID(MF.SubType, sub);
            return type;
        }

        private static void SetPcm(IMFMediaType type, int bytesPerSecond)
        {
            type.SetUINT32(MF.AudioBits, 16);
            type.SetUINT32(MF.AudioRate, AudioSource.Rate);
            type.SetUINT32(MF.AudioChannels, AudioSource.Channels);
            type.SetUINT32(MF.AudioBytesPerSecond, bytesPerSecond);
        }

        // ---- video ----------------------------------------------------------------------------------------
        private void WriteFrame(IntPtr pixels, long time, int frameBytes)
        {
            IMFMediaBuffer buffer; Check(MF.MFCreateMemoryBuffer(frameBytes, out buffer));
            IMFSample sample = null;
            try
            {
                IntPtr dest; int max, cur;
                Check(buffer.Lock(out dest, out max, out cur));
                try { MF.CopyMemory(dest, pixels, (UIntPtr)frameBytes); }
                finally { buffer.Unlock(); }
                Check(buffer.SetCurrentLength(frameBytes));
                Check(MF.MFCreateSample(out sample));
                Check(sample.AddBuffer(buffer));
                Check(sample.SetSampleTime(time));
                Check(sample.SetSampleDuration(Frame100ns));
                lock (_writeLock) Check(_writer.WriteSample(_videoStream, sample));
            }
            finally
            {
                if (sample != null) Marshal.ReleaseComObject(sample);
                Marshal.ReleaseComObject(buffer);
            }
        }

        private void CaptureLoop(DesktopDuplication gpu, BlockingCollection<IntPtr> free, BlockingCollection<KeyValuePair<IntPtr, long>> queue)
        {
            int w = _area.Width, h = _area.Height, stride = w * 4, frameBytes = stride * h;
            IntPtr latest = Marshal.AllocHGlobal(frameBytes);  // the last screen image; duplication only reports changes
            try
            {
                using (var gdiFrame = gpu == null ? new Bitmap(w, h, PixelFormat.Format32bppRgb) : null)
                using (var gdi = gdiFrame == null ? null : Graphics.FromImage(gdiFrame))
                {
                    long next = 0, lastSlot = -1;
                    bool first = true;
                    while (true)
                    {
                        if (Paused) { if (_stop.WaitOne(20)) return; continue; }
                        long wait = (next - Now()) / 10000;
                        if (_stop.WaitOne((int)Math.Max(0, wait))) return;
                        if (Paused) continue;
                        // Stamp frames on the frame-rate grid so playback is even; a late frame skips the slots it missed.
                        long slot = Now() / Frame100ns;
                        next = (slot + 1) * Frame100ns;
                        if (slot == lastSlot) continue; // woke a little early
                        lastSlot = slot;
                        long time = slot * Frame100ns;

                        if (gpu != null)
                        {
                            bool changed = gpu.Grab(latest, first ? 500 : 0);
                            if (first && !changed) continue; // nothing on screen yet
                        }
                        else
                        {
                            gdi.CopyFromScreen(_area.Location, Point.Empty, _area.Size, CopyPixelOperation.SourceCopy);
                            BitmapData bits = gdiFrame.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                            try { for (int y = 0; y < h; y++) MF.CopyMemory(latest + y * stride, bits.Scan0 + y * bits.Stride, (UIntPtr)stride); }
                            finally { gdiFrame.UnlockBits(bits); }
                        }
                        first = false;

                        // No free buffer means the encoder is behind: skip this frame rather than stall the capture.
                        IntPtr pixels;
                        if (!free.TryTake(out pixels)) { Dropped++; continue; }
                        MF.CopyMemory(pixels, latest, (UIntPtr)frameBytes);
                        if (_options.Cursor) DrawCursor(pixels, w, h);
                        queue.Add(new KeyValuePair<IntPtr, long>(pixels, time));
                        Frames++;
                    }
                }
            }
            finally { Marshal.FreeHGlobal(latest); }
        }

        // "Ghi hinh … .mp4", or "Ghi hinh … (2).mp4" when that name is taken.
        private static string FreeName(string path)
        {
            string stem = Path.Combine(Path.GetDirectoryName(path), Path.GetFileNameWithoutExtension(path));
            string candidate = path;
            for (int i = 2; File.Exists(candidate); i++) candidate = stem + " (" + i + ").mp4";
            return candidate;
        }

        private long Now()
        {
            long ticks;
            lock (_pauseLock) ticks = (_pauseStart >= 0 ? _pauseStart : _clock.ElapsedTicks) - _pausedTicks;
            return ticks * 10000000L / Stopwatch.Frequency;
        }

        // ---- audio ----------------------------------------------------------------------------------------
        private void MixAudio(AudioSource mic, AudioSource speaker)
        {
            const int Latency = AudioSource.Rate / 10; // write 100 ms behind real time so both devices have delivered
            long written = 0;
            float[] mix = new float[AudioSource.Rate * AudioSource.Channels];
            short[] pcm = new short[mix.Length];
            try
            {
                bool last = false;
                while (!last)
                {
                    last = _stop.WaitOne(10);
                    if (Paused && !last)
                    {
                        // Sound captured while paused is thrown away, so it does not leak into the next part.
                        if (mic != null) { mic.Poll(); mic.MixInto(mix, 0, 0); }
                        if (speaker != null) { speaker.Poll(); speaker.MixInto(mix, 0, 0); }
                        continue;
                    }
                    if (mic != null) mic.Poll();
                    if (speaker != null) speaker.Poll();
                    long target = Now() * AudioSource.Rate / 10000000L - (last ? 0 : Latency);
                    // The speaker loopback delivers nothing while no sound plays; the clock, not the devices, drives the timeline.
                    while (written < target)
                    {
                        int frames = (int)Math.Min(target - written, AudioSource.Rate);
                        int samples = frames * AudioSource.Channels;
                        Array.Clear(mix, 0, samples);
                        if (mic != null) mic.MixInto(mix, frames, Latency * 2);
                        if (speaker != null) speaker.MixInto(mix, frames, Latency * 2);
                        for (int i = 0; i < samples; i++) pcm[i] = (short)(Math.Max(-1f, Math.Min(1f, mix[i])) * 32767);

                        IMFMediaBuffer buffer; Check(MF.MFCreateMemoryBuffer(samples * 2, out buffer));
                        IntPtr dest; int max, cur;
                        Check(buffer.Lock(out dest, out max, out cur));
                        Marshal.Copy(pcm, 0, dest, samples);
                        buffer.Unlock();
                        Check(buffer.SetCurrentLength(samples * 2));
                        IMFSample sample; Check(MF.MFCreateSample(out sample));
                        Check(sample.AddBuffer(buffer));
                        Check(sample.SetSampleTime(written * 10000000L / AudioSource.Rate));
                        Check(sample.SetSampleDuration(frames * 10000000L / AudioSource.Rate));
                        lock (_writeLock) Check(_writer.WriteSample(_audioStream, sample));
                        Marshal.ReleaseComObject(sample);
                        Marshal.ReleaseComObject(buffer);
                        written += frames;
                    }
                }
            }
            catch (Exception ex) { Error = ex.Message; _stop.Set(); }
        }

        // ---- cursor ---------------------------------------------------------------------------------------
        [StructLayout(LayoutKind.Sequential)] private struct CursorInfo { public int Size, Flags; public IntPtr Cursor; public Point Position; }
        [StructLayout(LayoutKind.Sequential)] private struct IconInfo { public bool IsIcon; public int HotX, HotY; public IntPtr Mask, Color; }
        [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CursorInfo info);
        [DllImport("user32.dll")] private static extern bool GetIconInfo(IntPtr icon, out IconInfo info);
        [DllImport("user32.dll")] private static extern bool DrawIconEx(IntPtr dc, int x, int y, IntPtr icon, int w, int h, int step, IntPtr brush, int flags);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
        [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint milliseconds);
        [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint milliseconds);

        // Drawing on the whole frame through GDI made GDI+ copy all of it twice (29 ms at 1440p, more than a frame at
        // 60 fps). Instead the pixels under the pointer go into a small tile, the cursor is drawn there (inverting
        // cursors such as the text I-beam then look right) and the tile is copied back.
        private const int Tile = 128;
        private Bitmap _tile;
        private Graphics _tileGraphics;

        private void DrawCursor(IntPtr frame, int w, int h)
        {
            var info = new CursorInfo { Size = Marshal.SizeOf(typeof(CursorInfo)) };
            if (!GetCursorInfo(ref info) || (info.Flags & 1) == 0 || !_area.Contains(info.Position)) return;
            IconInfo icon;
            if (!GetIconInfo(info.Cursor, out icon)) return;
            if (icon.Mask != IntPtr.Zero) DeleteObject(icon.Mask);
            if (icon.Color != IntPtr.Zero) DeleteObject(icon.Color);
            int x = info.Position.X - icon.HotX - _area.X, y = info.Position.Y - icon.HotY - _area.Y;
            Rectangle part = Rectangle.Intersect(new Rectangle(x, y, Tile, Tile), new Rectangle(0, 0, w, h));
            if (part.IsEmpty) return;
            if (_tile == null) { _tile = new Bitmap(Tile, Tile, PixelFormat.Format32bppRgb); _tileGraphics = Graphics.FromImage(_tile); }
            CopyTile(frame, w, part, x, y, true);
            IntPtr dc = _tileGraphics.GetHdc();
            try { DrawIconEx(dc, 0, 0, info.Cursor, 0, 0, 0, IntPtr.Zero, 3); }
            finally { _tileGraphics.ReleaseHdc(dc); }
            CopyTile(frame, w, part, x, y, false);
        }

        private void CopyTile(IntPtr frame, int w, Rectangle part, int x, int y, bool intoTile)
        {
            BitmapData bits = _tile.LockBits(new Rectangle(0, 0, Tile, Tile), intoTile ? ImageLockMode.WriteOnly : ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            try
            {
                for (int row = part.Top; row < part.Bottom; row++)
                {
                    IntPtr inFrame = frame + (row * w + part.Left) * 4, inTile = bits.Scan0 + (row - y) * bits.Stride + (part.Left - x) * 4;
                    if (intoTile) MF.CopyMemory(inTile, inFrame, (UIntPtr)(part.Width * 4));
                    else MF.CopyMemory(inFrame, inTile, (UIntPtr)(part.Width * 4));
                }
            }
            finally { _tile.UnlockBits(bits); }
        }
        private static long Pack(int high, int low) { return ((long)high << 32) | (uint)low; }
        private static void Check(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr); }
    }

    internal static class MF
    {
        internal static readonly Guid MajorType = new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
        internal static readonly Guid SubType = new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
        internal static readonly Guid Video = new Guid("73646976-0000-0010-8000-00aa00389b71");
        internal static readonly Guid Audio = new Guid("73647561-0000-0010-8000-00aa00389b71");
        internal static readonly Guid H264 = new Guid("34363248-0000-0010-8000-00aa00389b71");
        internal static readonly Guid Rgb32 = new Guid("00000016-0000-0010-8000-00aa00389b71");
        internal static readonly Guid Aac = new Guid("00001610-0000-0010-8000-00aa00389b71");
        internal static readonly Guid Pcm = new Guid("00000001-0000-0010-8000-00aa00389b71");
        internal static readonly Guid AvgBitrate = new Guid("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
        internal static readonly Guid InterlaceMode = new Guid("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
        internal static readonly Guid FrameSize = new Guid("1652c33d-d6b2-4012-b834-72030849a37d");
        internal static readonly Guid FrameRate = new Guid("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
        internal static readonly Guid PixelAspect = new Guid("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
        internal static readonly Guid DefaultStride = new Guid("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
        internal static readonly Guid AudioChannels = new Guid("37e48bf5-645e-4c5b-89de-ada9e29b696a");
        internal static readonly Guid AudioRate = new Guid("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
        internal static readonly Guid AudioBytesPerSecond = new Guid("1aab75c8-cfef-451c-ab95-ac034b8e1731");
        internal static readonly Guid AudioBlockAlign = new Guid("322de230-9eeb-43bd-ab7a-ff412251541d");
        internal static readonly Guid AudioBits = new Guid("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");
        internal static readonly Guid HardwareTransforms = new Guid("a634a91c-822b-41b9-a494-4de4643612b0");

        [DllImport("mfplat.dll")] internal static extern int MFStartup(int version, int flags);
        [DllImport("mfplat.dll")] internal static extern int MFShutdown();
        [DllImport("mfplat.dll")] internal static extern int MFCreateAttributes(out IMFAttributes attributes, int size);
        [DllImport("mfplat.dll")] internal static extern int MFCreateMediaType(out IMFMediaType type);
        [DllImport("mfplat.dll")] internal static extern int MFCreateSample(out IMFSample sample);
        [DllImport("mfplat.dll")] internal static extern int MFCreateMemoryBuffer(int length, out IMFMediaBuffer buffer);
        [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)] internal static extern int MFCreateSinkWriterFromURL(string url, IntPtr stream, IMFAttributes attributes, out IMFSinkWriter writer);
        [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory")] internal static extern void CopyMemory(IntPtr dest, IntPtr src, UIntPtr count);
    }

    // Only the methods used are typed; the others are placeholders that keep the vtable order.
    [ComImport, Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMFAttributes
    {
        void a0(); void a1(); void a2(); void a3(); void a4(); void a5(); void a6(); void a7(); void a8(); void a9();
        void a10(); void a11(); void a12(); void a13(); void a14(); void a15(); void a16(); void a17();
        [PreserveSig] int SetUINT32([In, MarshalAs(UnmanagedType.LPStruct)] Guid key, int value);
    }

    [ComImport, Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMFMediaType
    {
        void a0(); void a1(); void a2(); void a3(); void a4(); void a5(); void a6(); void a7(); void a8(); void a9();
        void a10(); void a11(); void a12(); void a13(); void a14(); void a15(); void a16(); void a17();
        [PreserveSig] int SetUINT32([In, MarshalAs(UnmanagedType.LPStruct)] Guid key, int value);
        [PreserveSig] int SetUINT64([In, MarshalAs(UnmanagedType.LPStruct)] Guid key, long value);
        void a20();
        [PreserveSig] int SetGUID([In, MarshalAs(UnmanagedType.LPStruct)] Guid key, [In, MarshalAs(UnmanagedType.LPStruct)] Guid value);
    }

    [ComImport, Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMFSample
    {
        void a0(); void a1(); void a2(); void a3(); void a4(); void a5(); void a6(); void a7(); void a8(); void a9();
        void a10(); void a11(); void a12(); void a13(); void a14(); void a15(); void a16(); void a17(); void a18(); void a19();
        void a20(); void a21(); void a22(); void a23(); void a24(); void a25(); void a26(); void a27(); void a28(); void a29();
        void GetSampleFlags(); void SetSampleFlags(); void GetSampleTime();
        [PreserveSig] int SetSampleTime(long time);
        void GetSampleDuration();
        [PreserveSig] int SetSampleDuration(long duration);
        void GetBufferCount(); void GetBufferByIndex(); void ConvertToContiguousBuffer();
        [PreserveSig] int AddBuffer(IMFMediaBuffer buffer);
    }

    [ComImport, Guid("045fa593-8799-42b8-bc8d-8968c6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMFMediaBuffer
    {
        [PreserveSig] int Lock(out IntPtr buffer, out int maxLength, out int currentLength);
        [PreserveSig] int Unlock();
        void GetCurrentLength();
        [PreserveSig] int SetCurrentLength(int length);
    }

    [ComImport, Guid("3137f1cd-fe5e-4805-a5d8-fb477448cb3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMFSinkWriter
    {
        [PreserveSig] int AddStream(IMFMediaType type, out int stream);
        [PreserveSig] int SetInputMediaType(int stream, IMFMediaType type, IntPtr parameters);
        [PreserveSig] int BeginWriting();
        [PreserveSig] int WriteSample(int stream, IMFSample sample);
        void SendStreamTick(); void PlaceMarker(); void NotifyEndOfSegment(); void Flush();
        [PreserveSig] int Finalize_();
    }
}
