using System;
using System.IO;
using System.Runtime.InteropServices;

internal static class WindowsGlbFileDialog
{
    public static string SelectFile()
    {
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
        const int capacity = 32768;
        IntPtr fileBuffer = Marshal.AllocHGlobal(capacity * sizeof(char));
        string originalDirectory = Directory.GetCurrentDirectory();
        try
        {
            Marshal.WriteInt16(fileBuffer, 0);
            var dialog = new OpenFileName
            {
                structureSize = Marshal.SizeOf<OpenFileName>(),
                owner = GetActiveWindow(),
                filter = "GLB models (*.glb)\0*.glb\0\0",
                filterIndex = 1,
                file = fileBuffer,
                maxFile = capacity,
                title = "家具のGLBファイルを選択",
                defaultExtension = "glb",
                // Explorer、既存ファイル、既存パス、読取専用欄を隠す、作業パス維持。
                flags = 0x00080000 | 0x00001000 | 0x00000800 | 0x00000004 | 0x00000008
            };

            if (GetOpenFileNameW(ref dialog))
            {
                return Marshal.PtrToStringUni(fileBuffer);
            }

            int error = CommDlgExtendedError();
            if (error != 0)
            {
                throw new InvalidOperationException($"ファイル選択に失敗しました (0x{error:X})。");
            }

            return null;
        }
        finally
        {
            Marshal.FreeHGlobal(fileBuffer);
            Directory.SetCurrentDirectory(originalDirectory);
        }
#else
        throw new PlatformNotSupportedException("家具のファイル選択はWindowsで利用できます。");
#endif
    }

#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OpenFileName
    {
        public int structureSize;
        public IntPtr owner;
        public IntPtr instance;
        public string filter;
        public IntPtr customFilter;
        public int maxCustomFilter;
        public int filterIndex;
        public IntPtr file;
        public int maxFile;
        public IntPtr fileTitle;
        public int maxFileTitle;
        public string initialDirectory;
        public string title;
        public int flags;
        public short fileOffset;
        public short extensionOffset;
        public string defaultExtension;
        public IntPtr customData;
        public IntPtr hook;
        public string templateName;
        public IntPtr reserved;
        public int reservedValue;
        public int flagsEx;
    }

    [DllImport("comdlg32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetOpenFileNameW(ref OpenFileName dialog);

    [DllImport("comdlg32.dll", ExactSpelling = true)]
    private static extern int CommDlgExtendedError();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr GetActiveWindow();
#endif
}
