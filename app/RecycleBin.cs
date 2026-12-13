using System.IO;
using System.Runtime.InteropServices;

namespace PhotoDesk;

// Shell operations run on an STA. One item per operation gives every request
// its own preflight check and an unambiguous receipt from the Recycle Bin.
internal static class RecycleBin
{
    const uint RecycleOnDelete = 0x80000, EarlyFailure = 0x100000;
    const uint Silent = 4, NoConfirmation = 16, NoErrorUI = 0x400, NoRecursion = 0x1000;
    const uint RecycleTransfer = 0x80;
    const int Cancelled = unchecked((int)0x800704C7);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern void SHCreateItemFromParsingName(string path, IntPtr context, in Guid iid,
                                                   [MarshalAs(UnmanagedType.Interface)] out IShellItem item);

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem
    {
        void BindToHandler();
        void GetParent();
        [return: MarshalAs(UnmanagedType.LPWStr)] string GetDisplayName(uint form);
    }

    [ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileOperation
    {
        void Advise(); void Unadvise();
        void SetOperationFlags(uint flags);
        void SetProgressMessage(); void SetProgressDialog(); void SetProperties(); void SetOwnerWindow();
        void ApplyPropertiesToItem(); void ApplyPropertiesToItems(); void RenameItem(); void RenameItems();
        void MoveItem(); void MoveItems(); void CopyItem(); void CopyItems();
        void DeleteItem(IShellItem item, IProgressSink sink);
        void DeleteItems(); void NewItem();
        void PerformOperations();
        [return: MarshalAs(UnmanagedType.Bool)] bool GetAnyOperationsAborted();
    }

    [ComVisible(true), Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IProgressSink
    {
        void StartOperations(); void FinishOperations(int result);
        void PreRenameItem(uint flags, IntPtr item, IntPtr name);
        void PostRenameItem(uint flags, IntPtr item, IntPtr name, int result, IntPtr created);
        void PreMoveItem(uint flags, IntPtr item, IntPtr dest, IntPtr name);
        void PostMoveItem(uint flags, IntPtr item, IntPtr dest, IntPtr name, int result, IntPtr created);
        void PreCopyItem(uint flags, IntPtr item, IntPtr dest, IntPtr name);
        void PostCopyItem(uint flags, IntPtr item, IntPtr dest, IntPtr name, int result, IntPtr created);
        [PreserveSig] int PreDeleteItem(uint flags, IntPtr item);
        void PostDeleteItem(uint flags, IntPtr item, int result, IntPtr created);
        void PreNewItem(uint flags, IntPtr dest, IntPtr name);
        void PostNewItem(uint flags, IntPtr dest, IntPtr name, IntPtr template, uint attrs, int result, IntPtr item);
        void UpdateProgress(uint total, uint completed);
        void ResetTimer(); void PauseTimer(); void ResumeTimer();
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    sealed class Receipt(Photo photo, bool deny) : IProgressSink
    {
        public bool Approved { get; private set; }
        public bool Recycled { get; private set; }
        public string? Error { get; private set; }
        public int PreDeleteItem(uint flags, IntPtr item)
        {
            try
            {
                if (deny || (flags & RecycleTransfer) == 0 || Approved)
                    throw new IOException("系统未保证仅移入回收站，已停止");
                var file = (IShellItem)Marshal.GetObjectForIUnknown(item);
                if (!string.Equals(file.GetDisplayName(0x80058000), photo.Path, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("系统返回的文件路径不一致");
                using var check = LocalFile.Verified(photo);
                Approved = true;
                return 0;
            }
            catch (Exception ex) { Error = ex.Message; return Cancelled; }
        }
        public void PostDeleteItem(uint flags, IntPtr item, int result, IntPtr created)
        {
            Recycled = Approved && result >= 0 && created != IntPtr.Zero;
            if (!Recycled) Error ??= Marshal.GetExceptionForHR(result)?.Message ?? "没有收到回收站回执";
        }
        public void StartOperations() { }
        public void FinishOperations(int result) { }
        public void PreRenameItem(uint flags, IntPtr item, IntPtr name) { }
        public void PostRenameItem(uint flags, IntPtr item, IntPtr name, int result, IntPtr created) { }
        public void PreMoveItem(uint flags, IntPtr item, IntPtr dest, IntPtr name) { }
        public void PostMoveItem(uint flags, IntPtr item, IntPtr dest, IntPtr name, int result, IntPtr created) { }
        public void PreCopyItem(uint flags, IntPtr item, IntPtr dest, IntPtr name) { }
        public void PostCopyItem(uint flags, IntPtr item, IntPtr dest, IntPtr name, int result, IntPtr created) { }
        public void PreNewItem(uint flags, IntPtr dest, IntPtr name) { }
        public void PostNewItem(uint flags, IntPtr dest, IntPtr name, IntPtr template, uint attrs, int result, IntPtr item) { }
        public void UpdateProgress(uint total, uint completed) { }
        public void ResetTimer() { }
        public void PauseTimer() { }
        public void ResumeTimer() { }
    }

    public static Task Send(Photo photo, bool deny = false)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { Perform(photo, deny); done.SetResult(); }
            catch (Exception e) { done.SetException(e); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    private static void Perform(Photo photo, bool deny)
    {
        var drive = new DriveInfo(photo.Path);
        if (!photo.Marked || photo.Offline || drive.DriveType != DriveType.Fixed || drive.DriveFormat != "NTFS" ||
            !LocalFile.Supported(photo.Path)) throw new IOException("仅支持本机 NTFS 固定磁盘上的在线照片");
        using var guard = LocalFile.Verified(photo);
        var sink = new Receipt(photo, deny);
        var type = Type.GetTypeFromCLSID(new Guid("3AD05575-8857-4850-9277-11B85BDB8E09"), true)!;
        var op = (IFileOperation)Activator.CreateInstance(type)!;
        try
        {
            op.SetOperationFlags(RecycleOnDelete | EarlyFailure | Silent | NoConfirmation | NoErrorUI | NoRecursion);
            SHCreateItemFromParsingName(photo.Path, IntPtr.Zero, typeof(IShellItem).GUID, out var item);
            try
            {
                op.DeleteItem(item, sink);
                try { op.PerformOperations(); }
                catch (COMException) when (sink.Error != null) { throw new IOException(sink.Error); }
                if (op.GetAnyOperationsAborted() || !sink.Recycled)
                    throw new IOException(sink.Error ?? "系统未确认回收，请检查文件和回收站");
            }
            finally { Marshal.ReleaseComObject(item); }
        }
        finally { Marshal.ReleaseComObject(op); }
    }
}
