using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

// Microphone and "what you hear" (loopback) capture through WASAPI. Windows converts every device to 48 kHz stereo float
// for us (AUTOCONVERTPCM), so the recorder can simply add the two together.
namespace VietDang.VTool
{
    internal sealed class AudioSource : IDisposable
    {
        internal const int Rate = 48000, Channels = 2;
        internal const string DefaultDevice = "default";
        private readonly IAudioClient _client;
        private readonly IAudioCaptureClient _capture;
        private float[] _data = new float[Rate * Channels];
        private float[] _packet = new float[4096];
        private int _count; // samples (not frames) waiting in _data

        // deviceId: an endpoint id, or DefaultDevice. loopback: record what plays on a speaker instead of a microphone.
        internal AudioSource(string deviceId, bool loopback)
        {
            var enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")));
            IMMDevice device;
            Check(deviceId == DefaultDevice ? enumerator.GetDefaultAudioEndpoint(loopback ? 0 : 1, 0, out device) : enumerator.GetDevice(deviceId, out device));
            object client;
            Guid clientId = typeof(IAudioClient).GUID;
            Check(device.Activate(ref clientId, 23, IntPtr.Zero, out client));
            _client = (IAudioClient)client;

            IntPtr format = Marshal.AllocCoTaskMem(18);
            try
            {
                // WAVEFORMATEX: IEEE float, 2 channels, 48000 Hz, 32 bits.
                Marshal.WriteInt16(format, 0, 3);
                Marshal.WriteInt16(format, 2, Channels);
                Marshal.WriteInt32(format, 4, Rate);
                Marshal.WriteInt32(format, 8, Rate * Channels * 4);
                Marshal.WriteInt16(format, 12, Channels * 4);
                Marshal.WriteInt16(format, 14, 32);
                Marshal.WriteInt16(format, 16, 0);
                int flags = unchecked((int)0x80000000) | 0x08000000 | (loopback ? 0x00020000 : 0); // AUTOCONVERTPCM | SRC_DEFAULT_QUALITY | LOOPBACK
                Check(_client.Initialize(0, flags, 2000000, 0, format, IntPtr.Zero));
            }
            finally { Marshal.FreeCoTaskMem(format); }
            object capture;
            Guid captureId = typeof(IAudioCaptureClient).GUID;
            Check(_client.GetService(ref captureId, out capture));
            _capture = (IAudioCaptureClient)capture;
            Check(_client.Start());
        }

        internal int Frames { get { return _count / Channels; } }

        // Moves everything the device has captured so far into the internal buffer.
        internal void Poll()
        {
            int packet;
            while (_capture.GetNextPacketSize(out packet) >= 0 && packet > 0)
            {
                IntPtr data; int frames, flags; long position, qpc;
                if (_capture.GetBuffer(out data, out frames, out flags, out position, out qpc) < 0) return;
                int samples = frames * Channels;
                if (_count + samples > _data.Length) Array.Resize(ref _data, Math.Max(_data.Length * 2, _count + samples));
                if ((flags & 2) != 0) Array.Clear(_data, _count, samples); // AUDCLNT_BUFFERFLAGS_SILENT
                else
                {
                    if (_packet.Length < samples) _packet = new float[samples];
                    Marshal.Copy(data, _packet, 0, samples);
                    Array.Copy(_packet, 0, _data, _count, samples);
                }
                _count += samples;
                _capture.ReleaseBuffer(frames);
            }
        }

        // Adds up to `frames` frames into mix (missing ones stay silent), then drops anything older than `keep` frames
        // beyond that, so a device whose clock runs slightly fast cannot drift away from the video.
        internal void MixInto(float[] mix, int frames, int keep)
        {
            int take = Math.Min(frames, Frames) * Channels;
            for (int i = 0; i < take; i++) mix[i] += _data[i];
            int drop = take + Math.Max(0, _count - take - keep * Channels);
            _count -= drop;
            Array.Copy(_data, drop, _data, 0, _count);
        }

        public void Dispose()
        {
            try { _client.Stop(); } catch (COMException) { }
            Marshal.ReleaseComObject(_capture);
            Marshal.ReleaseComObject(_client);
        }

        // Active microphones (loopback false) or speakers (loopback true) as id → name.
        internal static List<KeyValuePair<string, string>> Devices(bool speakers)
        {
            var list = new List<KeyValuePair<string, string>>();
            var enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")));
            IMMDeviceCollection devices;
            if (enumerator.EnumAudioEndpoints(speakers ? 0 : 1, 1, out devices) < 0) return list;
            int count;
            devices.GetCount(out count);
            for (int i = 0; i < count; i++)
            {
                IMMDevice device;
                if (devices.Item(i, out device) < 0) continue;
                string id; IPropertyStore store;
                device.GetId(out id);
                string name = id;
                if (device.OpenPropertyStore(0, out store) >= 0)
                {
                    var key = new PropertyKey { Format = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Id = 14 }; // PKEY_Device_FriendlyName
                    PropVariant value;
                    if (store.GetValue(ref key, out value) >= 0 && value.Type == 31) name = Marshal.PtrToStringUni(value.Pointer);
                    PropVariantClear(ref value);
                }
                list.Add(new KeyValuePair<string, string>(id, name));
            }
            return list;
        }

        private static void Check(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr); }
        [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant value);

        [StructLayout(LayoutKind.Sequential)] private struct PropertyKey { public Guid Format; public int Id; }
        [StructLayout(LayoutKind.Sequential)] private struct PropVariant { public short Type, R1, R2, R3; public IntPtr Pointer, Pointer2; }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int flow, int stateMask, out IMMDeviceCollection devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
            [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        }
        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceCollection
        {
            [PreserveSig] int GetCount(out int count);
            [PreserveSig] int Item(int index, out IMMDevice device);
        }
        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid id, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object result);
            [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        }
        [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            void GetCount(); void GetAt();
            [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        }
        [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioClient
        {
            [PreserveSig] int Initialize(int shareMode, int flags, long bufferDuration, long periodicity, IntPtr format, IntPtr session);
            void GetBufferSize(); void GetStreamLatency(); void GetCurrentPadding(); void IsFormatSupported(); void GetMixFormat(); void GetDevicePeriod();
            [PreserveSig] int Start();
            [PreserveSig] int Stop();
            void Reset(); void SetEventHandle();
            [PreserveSig] int GetService(ref Guid id, [MarshalAs(UnmanagedType.IUnknown)] out object service);
        }
        [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioCaptureClient
        {
            [PreserveSig] int GetBuffer(out IntPtr data, out int frames, out int flags, out long position, out long qpc);
            [PreserveSig] int ReleaseBuffer(int frames);
            [PreserveSig] int GetNextPacketSize(out int frames);
        }
    }
}
