using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

// Windows' modern folder dialog, including new-folder and address-bar input.
// .NET Framework's FolderBrowserDialog uses the old tree-only shell control.
internal static class FolderPicker
{
    [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileDialog
    {
        [PreserveSig] int Show(IntPtr owner);
        void SetFileTypes(); void SetFileTypeIndex(); void GetFileTypeIndex();
        void Advise(); void Unadvise();
        void SetOptions(uint flags);
        uint GetOptions();
        void SetDefaultFolder();
        void SetFolder(IShellItem folder);
        void GetFolder(); void GetCurrentSelection(); void SetFileName(); void GetFileName();
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
        void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
        void SetFileNameLabel();
        IShellItem GetResult();
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem
    {
        void BindToHandler(); void GetParent();
        [return: MarshalAs(UnmanagedType.LPWStr)] string GetDisplayName(uint mode);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid id, out IShellItem item);

    public static string Choose(Window owner, string start)
    {
        var type = Type.GetTypeFromCLSID(new Guid("dc1c5a9c-e88a-4dde-a5a1-60f82a20aef7"));
        var dialog = (IFileDialog)Activator.CreateInstance(type);
        try
        {
            const uint folders = 0x20, fileSystem = 0x40, pathMustExist = 0x800, noRecent = 0x2000000;
            dialog.SetOptions(dialog.GetOptions() | folders | fileSystem | pathMustExist | noRecent);
            dialog.SetTitle("选择 Photo Desk 安装位置");
            dialog.SetOkButtonLabel("选择文件夹");
            var iid = typeof(IShellItem).GUID;
            IShellItem initial;
            if (Directory.Exists(start) && SHCreateItemFromParsingName(start, IntPtr.Zero, ref iid, out initial) == 0)
            {
                try { dialog.SetFolder(initial); }
                finally { Marshal.ReleaseComObject(initial); }
            }
            int hr = dialog.Show(new WindowInteropHelper(owner).Handle);
            if (hr == unchecked((int)0x800704C7)) return null;
            Marshal.ThrowExceptionForHR(hr);
            var item = dialog.GetResult();
            try { return item.GetDisplayName(0x80058000); } // SIGDN_FILESYSPATH
            finally { Marshal.ReleaseComObject(item); }
        }
        finally { Marshal.ReleaseComObject(dialog); }
    }
}
