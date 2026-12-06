using System;
using System.IO;
using System.Runtime.InteropServices;

namespace VietDang.VTool
{
    internal static class FolderPicker
    {
        private static readonly Guid DialogClass = new Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7");
        private const int Cancelled = unchecked((int)0x800704C7);
        // FOS_NOCHANGEDIR, FOS_FORCEFILESYSTEM, FOS_PATHMUSTEXIST; then FOS_PICKFOLDERS, FOS_ALLOWMULTISELECT, FOS_FILEMUSTEXIST.
        private const uint Common = 0x8u | 0x40u | 0x800u, Folders = 0x20u, Many = 0x200u, FilesMustExist = 0x1000u;

        internal static string Pick(IntPtr owner, string initialFolder, string title = "Chọn thư mục lưu tệp Google Drive")
        {
            string[] chosen = Show(owner, initialFolder, title, Folders, "Chọn thư mục", null, null);
            return chosen.Length == 0 ? null : chosen[0];
        }

        // Several folders, or several files of the given types; empty when cancelled.
        internal static string[] PickMany(IntPtr owner, string initialFolder, string title, bool folders, string typesName = null, string types = null)
        {
            return Show(owner, initialFolder, title, Many | (folders ? Folders : FilesMustExist), folders ? "Chọn thư mục" : null, typesName, types);
        }

        private static string[] Show(IntPtr owner, string initialFolder, string title, uint options, string okLabel, string typesName, string types)
        {
            var dialog = (IFileOpenDialog)Activator.CreateInstance(Type.GetTypeFromCLSID(DialogClass));
            try
            {
                uint current;
                dialog.GetOptions(out current);
                dialog.SetOptions(current | Common | options);
                dialog.SetTitle(title);
                if (okLabel != null) dialog.SetOkButtonLabel(okLabel);
                // A folder picker fails with E_UNEXPECTED when given file types.
                if (types != null && (options & Folders) == 0) dialog.SetFileTypes(1, new[] { new FilterSpec { Name = typesName, Spec = types } });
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
                if (result == Cancelled) return new string[0];
                Marshal.ThrowExceptionForHR(result);
                IShellItemArray items;
                dialog.GetResults(out items);
                try
                {
                    uint count;
                    items.GetCount(out count);
                    var paths = new string[count];
                    for (uint i = 0; i < count; i++)
                    {
                        IShellItem item;
                        items.GetItemAt(i, out item);
                        try
                        {
                            IntPtr path;
                            item.GetDisplayName(0x80058000u, out path); // SIGDN_FILESYSPATH
                            try { paths[i] = Marshal.PtrToStringUni(path); }
                            finally { Marshal.FreeCoTaskMem(path); }
                        }
                        finally { Marshal.ReleaseComObject(item); }
                    }
                    return paths;
                }
                finally { Marshal.ReleaseComObject(items); }
            }
            finally { Marshal.ReleaseComObject(dialog); }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int SHCreateItemFromParsingName(string path, IntPtr binding, ref Guid itemId, out IShellItem item);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct FilterSpec
        {
            [MarshalAs(UnmanagedType.LPWStr)] public string Name;
            [MarshalAs(UnmanagedType.LPWStr)] public string Spec;
        }

        // These methods follow the Windows COM vtable order (IFileDialog, then IFileOpenDialog), including unused slots.
        [ComImport, Guid("D57C7288-D4AD-4768-BE02-9D969532D960"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFileOpenDialog
        {
            [PreserveSig] int Show(IntPtr owner);
            void SetFileTypes(uint count, [MarshalAs(UnmanagedType.LPArray)] FilterSpec[] types);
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
            void AddPlace(IShellItem item, int placement);
            void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string extension);
            void Close(int result);
            void SetClientGuid(ref Guid guid);
            void ClearClientData();
            void SetFilter(IntPtr filter);
            void GetResults(out IShellItemArray items);
            void GetSelectedItems(out IShellItemArray items);
        }

        [ComImport, Guid("B63EA76D-1F85-456F-A19C-48159EFA858B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItemArray
        {
            void BindToHandler(IntPtr context, ref Guid handler, ref Guid itemId, out IntPtr result);
            void GetPropertyStore(int flags, ref Guid itemId, out IntPtr store);
            void GetPropertyDescriptionList(IntPtr keyType, ref Guid itemId, out IntPtr list);
            void GetAttributes(int flags, uint mask, out uint attributes);
            void GetCount(out uint count);
            void GetItemAt(uint index, out IShellItem item);
            void EnumItems(out IntPtr items);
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
