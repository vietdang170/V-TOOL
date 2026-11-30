using System;
using System.IO;
using System.Runtime.InteropServices;

namespace VietDang.VTool
{
    internal static class FolderPicker
    {
        private static readonly Guid DialogClass = new Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7");
        private const int Cancelled = unchecked((int)0x800704C7);

        internal static string Pick(IntPtr owner, string initialFolder)
        {
            var dialog = (IFileDialog)Activator.CreateInstance(Type.GetTypeFromCLSID(DialogClass));
            try
            {
                uint options;
                dialog.GetOptions(out options);
                // Pick folders, restrict results to the filesystem, keep the process working directory.
                dialog.SetOptions(options | 0x20u | 0x40u | 0x800u | 0x8u);
                dialog.SetTitle("Chọn thư mục lưu tệp Google Drive");
                dialog.SetOkButtonLabel("Chọn thư mục");
                if (Directory.Exists(initialFolder))
                {
                    Guid itemId = typeof(IShellItem).GUID;
                    IShellItem start;
                    if (SHCreateItemFromParsingName(initialFolder, IntPtr.Zero, ref itemId, out start) == 0)
                    {
                        try { dialog.SetFolder(start); }
                        finally { Marshal.ReleaseComObject(start); }
                    }
                }
                int result = dialog.Show(owner);
                if (result == Cancelled) return null;
                Marshal.ThrowExceptionForHR(result);
                IShellItem folder;
                dialog.GetResult(out folder);
                try
                {
                    IntPtr path;
                    folder.GetDisplayName(0x80058000u, out path);
                    try { return Marshal.PtrToStringUni(path); }
                    finally { Marshal.FreeCoTaskMem(path); }
                }
                finally { Marshal.ReleaseComObject(folder); }
            }
            finally { Marshal.ReleaseComObject(dialog); }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int SHCreateItemFromParsingName(string path, IntPtr binding, ref Guid itemId, out IShellItem item);

        // These methods follow the Windows COM vtable order, including unused slots.
        [ComImport, Guid("42F85136-DB7E-439C-85F1-E4075D135FC8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFileDialog
        {
            [PreserveSig] int Show(IntPtr owner);
            void SetFileTypes(uint count, IntPtr types);
            void SetFileTypeIndex(uint index);
            void GetFileTypeIndex(out uint index);
            void Advise(IntPtr events, out uint cookie);
            void Unadvise(uint cookie);
            void SetOptions(uint options);
            void GetOptions(out uint options);
            void SetDefaultFolder(IShellItem item);
            void SetFolder(IShellItem item);
            void GetFolder(out IShellItem item);
            void GetCurrentSelection(out IShellItem item);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetFileName(out IntPtr name);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
            void GetResult(out IShellItem item);
        }

        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem
        {
            void BindToHandler(IntPtr context, ref Guid handler, ref Guid itemId, out IntPtr result);
            void GetParent(out IShellItem item);
            void GetDisplayName(uint designator, out IntPtr name);
        }
    }
}
