using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Crate;

// Local directory access is rooted at a folder chosen through Windows' picker.
// Only filenames, directory names and file lengths are read.
internal static class LocalFolders
{
    internal static string Resolve(string root, string relative)
    {
        if (string.IsNullOrEmpty(root)) throw new UserError("Choose a folder on this PC.");
        string path = Path.GetFullPath(root);
        if (!string.IsNullOrEmpty(relative))
            foreach (string part in relative.Split('\\'))
            {
                if (part.Length == 0 || part.EndsWith(".") || part.EndsWith(" ") ||
                    part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    throw new UserError("This folder path is invalid.");
                path = Path.Combine(path, part);
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new UserError("Choose this linked folder directly with the folder picker.");
            }
        return path;
    }

    internal static Page Browse(string root, string relative, string query, string sort, int offset)
    {
        var folder = new DirectoryInfo(Resolve(root, relative));
        var entries = new List<Entry>();
        foreach (var item in folder.EnumerateFileSystemInfos())
        {
            if ((item.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
            bool dir = item is DirectoryInfo;
            entries.Add(new Entry { id = Path.Combine(relative, item.Name), name = item.Name,
                kind = dir ? "localFolder" : "localFile", size = dir ? 0 : ((FileInfo)item).Length });
        }
        var page = Page.Of(entries, null, query, sort, offset);
        page.path = folder.FullName;
        return page;
    }

    // Use the modern Windows folder dialog with its location bar and pinned folders.
    internal static string Pick(IWin32Window owner, string title)
    {
        var dialog = (IFileDialog)new FileOpenDialog();
        try
        {
            dialog.GetOptions(out uint options);
            dialog.SetOptions(options | 0x20 | 0x40 | 0x02000000); // Folders, filesystem, don't add to Recent
            dialog.SetTitle(title);
            int hr = dialog.Show(owner.Handle);
            if (hr == unchecked((int)0x800704C7)) return null;
            Marshal.ThrowExceptionForHR(hr);
            dialog.GetResult(out IShellItem item);
            try
            {
                item.GetDisplayName(0x80058000, out string value);
                return value;
            }
            finally { Marshal.ReleaseComObject(item); }
        }
        finally { Marshal.ReleaseComObject(dialog); }
    }

    [ComImport, Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")]
    class FileOpenDialog { }

    [ComImport, Guid("42F85136-DB7E-439C-85F1-E4075D135FC8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileDialog
    {
        [PreserveSig] int Show(IntPtr owner);
        void SetFileTypes(); void SetFileTypeIndex(); void GetFileTypeIndex(); void Advise(); void Unadvise();
        void SetOptions(uint flags);
        void GetOptions(out uint flags);
        void SetDefaultFolder(); void SetFolder(); void GetFolder(); void GetCurrentSelection();
        void SetFileName(); void GetFileName();
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
        void SetOkButtonLabel(); void SetFileNameLabel();
        void GetResult([MarshalAs(UnmanagedType.Interface)] out IShellItem item);
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem
    {
        void BindToHandler(); void GetParent();
        void GetDisplayName(uint format, [MarshalAs(UnmanagedType.LPWStr)] out string path);
    }
}
