using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace ESCaptureSketch;

/// <summary>
/// 아래쪽에 체크 상자 하나가 붙은 Windows 열기 상자.
/// WPF 의 OpenFileDialog 는 항목을 더할 수 없어서, 같은 상자를 IFileDialog 로 직접 띄운다 (모양·동작은 그대로).
/// </summary>
internal static class OpenDialog
{
    private const int CheckId = 1000;

    /// <summary>고르면 (경로, 체크 여부), 취소하면 null. filter 는 "이름|무늬|이름|무늬" 꼴. checkLabel 의 &amp; 뒤 글자는 Alt 와 함께 누르면 체크가 바뀐다.</summary>
    public static (string Path, bool Checked)? Show(Window owner, string filter, string folder, string checkLabel, bool isChecked)
    {
        var dialog = (IFileDialog)new FileOpenDialogCom();
        try
        {
            var parts = filter.Split('|');
            var specs = new FilterSpec[parts.Length / 2];
            for (var i = 0; i < specs.Length; i++) specs[i] = new FilterSpec { Name = parts[i * 2], Spec = parts[i * 2 + 1] };
            dialog.SetFileTypes((uint)specs.Length, specs);

            dialog.GetOptions(out var options);
            dialog.SetOptions(options | ForceFileSystem | PathMustExist | FileMustExist);

            if (Directory.Exists(folder))
            {
                var iid = typeof(IShellItem).GUID;
                if (SHCreateItemFromParsingName(folder, IntPtr.Zero, ref iid, out var start) == 0 && start != null)
                {
                    dialog.SetFolder(start);
                    Marshal.ReleaseComObject(start);
                }
            }

            var custom = (IFileDialogCustomize)dialog;
            custom.AddCheckButton(CheckId, checkLabel, isChecked);

            var hr = dialog.Show(new WindowInteropHelper(owner).Handle);
            if (hr == Cancelled) return null;
            Marshal.ThrowExceptionForHR(hr);

            custom.GetCheckButtonState(CheckId, out var now);
            dialog.GetResult(out var item);
            try
            {
                item.GetDisplayName(FileSystemPath, out var name);
                try { return (Marshal.PtrToStringUni(name)!, now); }
                finally { Marshal.FreeCoTaskMem(name); }
            }
            finally { Marshal.ReleaseComObject(item); }
        }
        finally { Marshal.ReleaseComObject(dialog); }
    }

    private const int Cancelled = unchecked((int)0x800704C7);
    private const uint ForceFileSystem = 0x40, PathMustExist = 0x800, FileMustExist = 0x1000;
    private const uint FileSystemPath = 0x80058000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FilterSpec
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string Name;
        [MarshalAs(UnmanagedType.LPWStr)] public string Spec;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid iid, out IShellItem? item);

    [ComImport, Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")]
    private class FileOpenDialogCom { }

    // 아래 세 인터페이스의 메서드는 순서가 곧 호출 위치다. 쓰지 않는 것도 자리를 지켜야 한다.

    [ComImport, Guid("42F85136-DB7E-439C-85F1-E4075D135FC8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileDialog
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
        void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
        void GetResult(out IShellItem item);
    }

    [ComImport, Guid("E6FDD21A-163F-4975-9C8C-A69F1BA37034"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileDialogCustomize
    {
        void EnableOpenDropDown(int id);
        void AddMenu(int id, [MarshalAs(UnmanagedType.LPWStr)] string label);
        void AddPushButton(int id, [MarshalAs(UnmanagedType.LPWStr)] string label);
        void AddComboBox(int id);
        void AddRadioButtonList(int id);
        void AddCheckButton(int id, [MarshalAs(UnmanagedType.LPWStr)] string label, [MarshalAs(UnmanagedType.Bool)] bool isChecked);
        void AddEditBox(int id, [MarshalAs(UnmanagedType.LPWStr)] string text);
        void AddSeparator(int id);
        void AddText(int id, [MarshalAs(UnmanagedType.LPWStr)] string text);
        void SetControlLabel(int id, [MarshalAs(UnmanagedType.LPWStr)] string label);
        void GetControlState(int id, out int state);
        void SetControlState(int id, int state);
        void GetEditBoxText(int id, out IntPtr text);
        void SetEditBoxText(int id, [MarshalAs(UnmanagedType.LPWStr)] string text);
        void GetCheckButtonState(int id, [MarshalAs(UnmanagedType.Bool)] out bool isChecked);
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(IntPtr bindContext, ref Guid handler, ref Guid iid, out IntPtr result);
        void GetParent(out IShellItem parent);
        void GetDisplayName(uint form, out IntPtr name);
    }
}
