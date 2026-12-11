using System.Runtime.InteropServices;
using WindowsAppProtector.Localization;

namespace WindowsAppProtector.Platform;

public static class FileDialog
{
    private const int BufferCharacters = 32768;

    public static IReadOnlyList<string> ShowExecutableOpenDialog(IntPtr ownerHandle = default)
    {
        var buffer = Marshal.AllocCoTaskMem(BufferCharacters * sizeof(char));

        try
        {
            var emptyBuffer = new byte[BufferCharacters * sizeof(char)];
            Marshal.Copy(emptyBuffer, 0, buffer, emptyBuffer.Length);

            var dialog = new NativeMethods.OpenFileName
            {
                lStructSize = Marshal.SizeOf<NativeMethods.OpenFileName>(),
                hwndOwner = ownerHandle,
                lpstrFilter = Loc.T("실행 파일 (*.exe)\0*.exe\0모든 파일 (*.*)\0*.*\0",
                    "Programs (*.exe)\0*.exe\0All files (*.*)\0*.*\0"),
                lpstrFile = buffer,
                nMaxFile = BufferCharacters,
                lpstrTitle = Loc.T("앱 추가", "Add app"),
                lpstrDefExt = "exe",
                Flags = NativeMethods.OfnExplorer
                    | NativeMethods.OfnAllowMultiSelect
                    | NativeMethods.OfnFileMustExist
                    | NativeMethods.OfnPathMustExist
                    | NativeMethods.OfnNoChangeDir
                    | NativeMethods.OfnEnableSizing,
            };

            if (NativeMethods.GetOpenFileName(dialog))
            {
                var values = (Marshal.PtrToStringUni(buffer, BufferCharacters) ?? string.Empty)
                    .Split('\0', StringSplitOptions.RemoveEmptyEntries);
                if (values.Length <= 1)
                {
                    return values;
                }

                return values.Skip(1).Select(fileName => Path.Combine(values[0], fileName)).ToArray();
            }

            var error = NativeMethods.CommDlgExtendedError();
            if (error != 0)
            {
                throw new InvalidOperationException(Loc.T($"파일 선택 창 오류: 0x{error:X}", $"File dialog error: 0x{error:X}"));
            }

            return Array.Empty<string>();
        }
        finally
        {
            Marshal.FreeCoTaskMem(buffer);
        }
    }
}
