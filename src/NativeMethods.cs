using System;
using System.Runtime.InteropServices;
using System.Text;

namespace InstallRedirector
{
    internal static class NativeMethods
    {
        public static readonly Guid FOLDERID_ProgramFiles = new Guid("905e63b6-c1bf-494e-b29c-65b732d3d21a");
        public static readonly Guid FOLDERID_ProgramFilesX64 = new Guid("6D809377-6AF0-444b-8957-A3773F02200E");
        public static readonly Guid FOLDERID_ProgramFilesX86 = new Guid("7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E");
        public static readonly Guid FOLDERID_UserProgramFiles = new Guid("5CD7AEE2-2219-4A67-B85D-6C9CE15660CB");

        public const uint WM_SETTINGCHANGE = 0x001A;
        public const uint SMTO_ABORTIFHUNG = 0x0002;
        public static readonly IntPtr HWND_BROADCAST = new IntPtr(0xFFFF);

        public const uint WM_GETTEXT = 0x000D;
        public const uint WM_GETTEXTLENGTH = 0x000E;
        public const uint WM_SETTEXT = 0x000C;
        public const uint WM_COMMAND = 0x0111;
        public const uint WM_DROPFILES = 0x0233;
        public const uint WM_COPYDATA = 0x004A;
        public const uint WM_COPYGLOBALDATA = 0x0049;

        public const int EN_CHANGE = 0x0300;
        public const int EN_UPDATE = 0x0400;

        public const int GWL_STYLE = -16;
        public const int ES_READONLY = 0x0800;
        public const uint WS_POPUP = 0x80000000;
        public const uint WS_MAXIMIZE = 0x01000000;

        public const uint MSGFLT_ALLOW = 1;

        public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        public struct CHANGEFILTERSTRUCT
        {
            public uint cbSize;
            public uint ExtStatus;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern int SHGetKnownFolderPath(
            ref Guid rfid,
            uint dwFlags,
            IntPtr hToken,
            out IntPtr ppszPath);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern int SHSetKnownFolderPath(
            ref Guid rfid,
            uint dwFlags,
            IntPtr hToken,
            [MarshalAs(UnmanagedType.LPWStr)] string pszPath);

        public static string GetKnownFolderPath(Guid folderId)
        {
            IntPtr ptr = IntPtr.Zero;
            try
            {
                int hr = SHGetKnownFolderPath(ref folderId, 0, IntPtr.Zero, out ptr);
                if (hr != 0 || ptr == IntPtr.Zero) return null;
                return Marshal.PtrToStringUni(ptr);
            }
            catch
            {
                return null;
            }
            finally
            {
                if (ptr != IntPtr.Zero) Marshal.FreeCoTaskMem(ptr);
            }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr SendMessageTimeout(
            IntPtr hWnd,
            uint Msg,
            UIntPtr wParam,
            string lParam,
            uint fuFlags,
            uint uTimeout,
            out UIntPtr lpdwResult);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr SendMessageTimeout(
            IntPtr hWnd,
            uint Msg,
            IntPtr wParam,
            IntPtr lParam,
            uint fuFlags,
            uint uTimeout,
            out IntPtr lpdwResult);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr SendMessageTimeout(
            IntPtr hWnd,
            uint Msg,
            IntPtr wParam,
            StringBuilder lParam,
            uint fuFlags,
            uint uTimeout,
            out IntPtr lpdwResult);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr SendMessageTimeout(
            IntPtr hWnd,
            uint Msg,
            IntPtr wParam,
            string lParam,
            uint fuFlags,
            uint uTimeout,
            out IntPtr lpdwResult);

        [DllImport("user32.dll")]
        public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsWindowEnabled(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern IntPtr GetParent(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern int GetDlgCtrlID(IntPtr hWnd);

        [DllImport("user32.dll", EntryPoint = "GetWindowLong")]
        public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetWindowTextLength(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool QueryFullProcessImageName(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref uint lpdwSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr hObject);

        [DllImport("shell32.dll")]
        public static extern void DragAcceptFiles(IntPtr hWnd, bool fAccept);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern uint DragQueryFile(IntPtr hDrop, uint iFile, StringBuilder lpszFile, uint cch);

        [DllImport("shell32.dll")]
        public static extern void DragFinish(IntPtr hDrop);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool ChangeWindowMessageFilterEx(
            IntPtr hWnd,
            uint msg,
            uint action,
            ref CHANGEFILTERSTRUCT changeInfo);

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        public static string SafeGetWindowText(IntPtr hWnd)
        {
            int len = GetWindowTextLength(hWnd);
            if (len <= 0 || len > 4096) return string.Empty;
            var sb = new StringBuilder(len + 2);
            GetWindowText(hWnd, sb, sb.Capacity);
            return sb.ToString();
        }

        public static string SafeGetClassName(IntPtr hWnd)
        {
            var sb = new StringBuilder(256);
            int n = GetClassName(hWnd, sb, sb.Capacity);
            return n > 0 ? sb.ToString() : string.Empty;
        }

        public static string SafeGetControlText(IntPtr hWnd)
        {
            IntPtr lenResult;
            IntPtr ok = SendMessageTimeout(hWnd, WM_GETTEXTLENGTH, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, 150, out lenResult);
            if (ok == IntPtr.Zero) return null;
            int len = lenResult.ToInt32();
            if (len <= 0 || len > 2048) return string.Empty;
            var sb = new StringBuilder(len + 2);
            IntPtr copied;
            ok = SendMessageTimeout(hWnd, WM_GETTEXT, new IntPtr(sb.Capacity), sb, SMTO_ABORTIFHUNG, 150, out copied);
            return ok != IntPtr.Zero ? sb.ToString() : null;
        }

        public static bool SafeSetControlText(IntPtr hWnd, string newText)
        {
            IntPtr result;
            IntPtr ok = SendMessageTimeout(hWnd, WM_SETTEXT, IntPtr.Zero, newText, SMTO_ABORTIFHUNG, 300, out result);
            if (ok == IntPtr.Zero) return false;

            // Notify parent control so installers (NSIS / Inno / MFC / InstallShield) recalculate disk space & enable Next/Install
            IntPtr parent = GetParent(hWnd);
            if (parent != IntPtr.Zero)
            {
                int ctrlId = GetDlgCtrlID(hWnd);
                if (ctrlId > 0)
                {
                    IntPtr wParamChange = new IntPtr((EN_CHANGE << 16) | (ctrlId & 0xFFFF));
                    IntPtr wParamUpdate = new IntPtr((EN_UPDATE << 16) | (ctrlId & 0xFFFF));
                    IntPtr r;
                    SendMessageTimeout(parent, WM_COMMAND, wParamUpdate, hWnd, SMTO_ABORTIFHUNG, 150, out r);
                    SendMessageTimeout(parent, WM_COMMAND, wParamChange, hWnd, SMTO_ABORTIFHUNG, 150, out r);
                }
            }
            return true;
        }

        public static string GetProcessImagePath(uint pid)
        {
            IntPtr hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hProc == IntPtr.Zero) return null;
            try
            {
                uint size = 1024;
                var sb = new StringBuilder((int)size);
                if (QueryFullProcessImageName(hProc, 0, sb, ref size))
                {
                    return sb.ToString();
                }
                return null;
            }
            finally
            {
                CloseHandle(hProc);
            }
        }

        public static void BroadcastEnvironmentChange()
        {
            UIntPtr result;
            SendMessageTimeout(HWND_BROADCAST, WM_SETTINGCHANGE, UIntPtr.Zero, "Environment", SMTO_ABORTIFHUNG, 1000, out result);
            SendMessageTimeout(HWND_BROADCAST, WM_SETTINGCHANGE, UIntPtr.Zero, null, SMTO_ABORTIFHUNG, 1000, out result);
        }

        public static void AllowElevatedDragDrop(IntPtr hWnd)
        {
            DragAcceptFiles(hWnd, true);
            var filter = new CHANGEFILTERSTRUCT { cbSize = (uint)Marshal.SizeOf(typeof(CHANGEFILTERSTRUCT)) };
            ChangeWindowMessageFilterEx(hWnd, WM_DROPFILES, MSGFLT_ALLOW, ref filter);
            ChangeWindowMessageFilterEx(hWnd, WM_COPYDATA, MSGFLT_ALLOW, ref filter);
            ChangeWindowMessageFilterEx(hWnd, WM_COPYGLOBALDATA, MSGFLT_ALLOW, ref filter);
        }
    }
}
