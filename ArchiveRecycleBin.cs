using System.Runtime.InteropServices;

namespace Mhw;

internal static class ArchiveRecycleBin
{
    static readonly Guid ShellItemId = typeof(IShellItem).GUID;
    static readonly Guid TransferId = typeof(ITransferSource).GUID;
    static readonly Guid TransferHandler = new("D5E346A1-F753-4932-B403-4574800E2498");
    static readonly Guid RecycleBinFolder = new("B7534046-3ECB-4C18-BE4E-64CD4CB7D6AC");

    // Bind the source folder to Windows' recycle-only operation. A volume without
    // a recycle destination must fail instead of falling back to permanent deletion.
    public static void Send(string path)
    {
        IShellItem? source = null, parent = null, bin = null, recycled = null;
        ITransferSource? transfer = null;
        try
        {
            SHCreateItemFromParsingName(path, 0, in ShellItemId, out source);
            source.GetParent(out parent);
            parent.BindToHandler(0, in TransferHandler, in TransferId, out transfer);
            SHGetKnownFolderItem(in RecycleBinFolder, 0, 0, in ShellItemId, out bin);
            transfer.RecycleItem(source, bin, 0, out recycled);
            if (recycled == null || File.Exists(path))
                throw new IOException("Windows did not confirm that the archive reached the Recycle Bin.");
        }
        finally
        {
            foreach (var item in new object?[] { recycled, transfer, bin, parent, source })
                if (item != null) Marshal.ReleaseComObject(item);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false, ExactSpelling = true)]
    static extern void SHCreateItemFromParsingName(string path, nint context, in Guid iid, out IShellItem item);
    [DllImport("shell32.dll", PreserveSig = false, ExactSpelling = true)]
    static extern void SHGetKnownFolderItem(in Guid folder, uint flags, nint token, in Guid iid, out IShellItem item);

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem
    {
        void BindToHandler(nint context, in Guid handler, in Guid iid, out ITransferSource transfer);
        void GetParent(out IShellItem parent);
    }

    // Methods preceding RecycleItem occupy native vtable slots and are never invoked.
    [ComImport, Guid("00ADB003-BDE9-45C6-8E29-D09F9353E108"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ITransferSource
    {
        void Advise(nint sink, out uint cookie);
        void Unadvise(uint cookie);
        void SetProperties(nint changes);
        void OpenItem(IShellItem item, uint flags, in Guid iid, out nint result);
        void MoveItem(IShellItem item, IShellItem parent, [MarshalAs(UnmanagedType.LPWStr)] string name, uint flags, out IShellItem moved);
        void RecycleItem(IShellItem item, IShellItem bin, uint flags, out IShellItem recycled);
    }
}
