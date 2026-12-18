using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Lemora.Model.Protocol;
using Lemora.Model.Protocol.Base;
using Lemora.Service;
using Shawn.Utils;

namespace Lemora.View.Host
{
    /// <summary>
    /// "First click takes the session" (Options › General): a session just opened gets no input at all (mouse movement, wheel, keyboard, clicks)
    /// until the first click inside it, and that click is not sent either. Opened on the wrong PC by mistake, it can be closed without its user
    /// seeing anything move. Before, only VNC ate the first click (VncSharp), while movement, wheel and keys went through; RDP had no block.
    /// FreeRDP / Microsoft control: their windows stay disabled (a disabled window gets no mouse or keyboard, but keeps drawing). A click on a disabled
    /// child window reaches nobody (tried in the sandbox: not even the parent panel), so the click is seen here with a low-level mouse hook,
    /// installed only while some session is waiting for its first click. VNC: RemoteDesktop.InputLocked (the control sees its own click).
    /// </summary>
    internal static class SessionInputGate
    {
        public static bool AppliesTo(ProtocolBase p)
        {
            var g = IoC.TryGet<ConfigurationService>()?.General;
            if (g == null || !g.ClickToActivateSession) return false;
            return !(p is RDP && g.ClickToActivateExcludeRdp);
        }

        /// <summary>
        /// Lemora is no longer the active application (Alt+Tab, click on another program). Sent whatever the option: with the option on, every
        /// open session closes again and on return the first click only takes it back (otherwise an Alt+Tab back
        /// would give it the input at once); FreeRDP also remembers whether it had the keyboard. Switching tabs inside Lemora does not close them.
        /// </summary>
        public static event Action? AppLeft
        {
            add { EnsureAppHook(); _appLeft += value; }
            remove { _appLeft -= value; }
        }
        private static Action? _appLeft;
        private static bool _appHooked;

        private static void EnsureAppHook()
        {
            if (_appHooked || System.Windows.Application.Current == null) return;
            _appHooked = true;
            // Windows notice at every change of the foreground window. Not WPF's Application.Deactivated: it fires also when the keyboard goes to the
            // FreeRDP window (another process inside our tab) and then not again when the user really leaves (sandbox 04/12: the session closed again
            // right after the first click). Only a program that is neither Lemora nor its FreeRDP counts as leaving
            _fgHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, FgDelegate, 0, 0, 0 /* WINEVENT_OUTOFCONTEXT */);
            if (_fgHook == IntPtr.Zero) SimpleLogHelper.Warning("INPUT-GATE: foreground notice not installed");
            // the last window of Lemora or of its FreeRDP that had the keyboard: when Lemora is left Windows has already taken the keyboard away
            // from it (sandbox 04/12: focus 0), so it is followed here while it moves
            _focusHook = SetWinEventHook(EVENT_OBJECT_FOCUS, EVENT_OBJECT_FOCUS, IntPtr.Zero, FocusDelegate, 0, 0, 0 /* WINEVENT_OUTOFCONTEXT */);
        }

        private const uint EVENT_OBJECT_FOCUS = 0x8005;
        private static readonly WinEventProc FocusDelegate = OnFocus;
        private static IntPtr _focusHook;
        private static readonly Dictionary<uint, bool> OwnPids = new();

        /// <summary>the last window of Lemora or of one of its FreeRDP sessions that had the keyboard</summary>
        public static IntPtr LastOwnFocus { get; private set; }

        private static void OnFocus(IntPtr hook, uint evt, IntPtr hwnd, int obj, int child, uint thread, uint time)
        {
            if (hwnd == IntPtr.Zero) return;
            GetWindowThreadProcessId(hwnd, out var pid);
            if (IsOwnPid(pid)) LastOwnFocus = hwnd;
        }

        private static bool IsOwnPid(uint pid)
        {
            if (pid == (uint)Environment.ProcessId) return true;
            if (OwnPids.TryGetValue(pid, out var own)) return own;
            try { own = string.Equals(System.Diagnostics.Process.GetProcessById((int)pid).ProcessName, "sdl-freerdp", StringComparison.OrdinalIgnoreCase); }
            catch { own = false; }
            if (OwnPids.Count > 200) OwnPids.Clear();
            OwnPids[pid] = own;
            return own;
        }

        private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
        private delegate void WinEventProc(IntPtr hook, uint evt, IntPtr hwnd, int obj, int child, uint thread, uint time);
        private static readonly WinEventProc FgDelegate = OnForeground;   // must stay alive while installed
        private static IntPtr _fgHook;
        [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint thread, uint flags);

        private static bool _wasOwn = true;

        /// <summary>back to Lemora from another program (Alt+Tab, click): FreeRDP gives the keyboard back to its session (see IntegrateHost.OnAppReturned)</summary>
        public static event Action? AppReturned
        {
            add { EnsureAppHook(); _appReturned += value; }
            remove { _appReturned -= value; }
        }
        private static Action? _appReturned;

        /// <summary>both notices go out whatever the option: each session decides (closing again only with "first click takes the session")</summary>
        private static void OnForeground(IntPtr hook, uint evt, IntPtr hwnd, int obj, int child, uint thread, uint time)
        {
            var own = OwnForeground();
            if (own == _wasOwn) return;
            _wasOwn = own;
            foreach (var a in (own ? _appReturned : _appLeft)?.GetInvocationList() ?? Array.Empty<Delegate>())
                try { ((Action)a)(); } catch (Exception e) { SimpleLogHelper.Warning("INPUT-GATE: foreground notice failed: " + e.Message); }
        }

        /// <summary>the window in the foreground belongs to Lemora or to one of its FreeRDP sessions</summary>
        private static bool OwnForeground()
        {
            var fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            GetWindowThreadProcessId(GetAncestor(fg, 2 /* GA_ROOT */), out var pid);
            return IsOwnPid(pid);
        }

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

        /// <summary>a session waiting for its first click: <paramref name="panel"/> is the window that holds it (its area on screen is the click target)</summary>
        private sealed class Waiting { public IntPtr Panel; public Action Open = () => { }; }

        private static readonly List<Waiting> Gates = new();
        private static IntPtr _hook = IntPtr.Zero;
        private static readonly LowLevelProc ProcDelegate = HookProc;   // must stay alive while installed
        private static int _eatUp;   // release message of the click that opened a session: eaten too

        /// <summary>call from the UI thread (the hook runs on the thread that installs it). Same panel twice = once</summary>
        public static void Wait(IntPtr panel, Action open)
        {
            if (panel == IntPtr.Zero) return;
            if (Gates.Any(g => g.Panel == panel)) return;
            Gates.Add(new Waiting { Panel = panel, Open = open });
            if (_hook == IntPtr.Zero)
            {
                _hook = SetWindowsHookEx(WH_MOUSE_LL, ProcDelegate, GetModuleHandle(null), 0);
                if (_hook == IntPtr.Zero) SimpleLogHelper.Warning("INPUT-GATE: mouse hook not installed (" + Marshal.GetLastWin32Error() + ")");
            }
            // keyboard: a disabled window that already had the focus keeps receiving keys (sandbox, 04/12). Installed after Lemora's key
            // hook, so it runs first: a key with the focus inside a waiting session stops here
            if (_keyHook == IntPtr.Zero)
            {
                _keyHook = SetWindowsHookEx(WH_KEYBOARD_LL, KeyDelegate, GetModuleHandle(null), 0);
                if (_keyHook == IntPtr.Zero) SimpleLogHelper.Warning("INPUT-GATE: keyboard hook not installed (" + Marshal.GetLastWin32Error() + ")");
            }
        }

        private static IntPtr _keyHook = IntPtr.Zero;
        private static readonly LowLevelProc KeyDelegate = KeyProc;

        private static IntPtr KeyProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && Gates.Count > 0)
            {
                var info = new GuiThreadInfo { cbSize = Marshal.SizeOf<GuiThreadInfo>() };
                // only a window INSIDE the panel (the FreeRDP window, the Microsoft control's inner windows): with the focus on the panel itself
                // the key goes to Lemora (Ctrl+Tab and the other shortcuts keep working), never to the remote PC
                if (GetGUIThreadInfo(0, ref info) && info.hwndFocus != IntPtr.Zero && Gates.Any(g => IsChild(g.Panel, info.hwndFocus)))
                    return new IntPtr(1);
            }
            return CallNextHookEx(_keyHook, nCode, wParam, lParam);
        }

        private static void RemoveHooksIfIdle()
        {
            if (Gates.Count > 0) return;
            if (_keyHook != IntPtr.Zero) { UnhookWindowsHookEx(_keyHook); _keyHook = IntPtr.Zero; }
            if (_hook != IntPtr.Zero && _eatUp == 0) { UnhookWindowsHookEx(_hook); _hook = IntPtr.Zero; }
        }

        /// <summary>the session no longer waits (opened, closed): the hook goes away with the last one</summary>
        public static void Done(IntPtr panel)
        {
            Gates.RemoveAll(g => g.Panel == panel);
            RemoveHooksIfIdle();
        }

        private static IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                var msg = (int)wParam;
                if (_eatUp != 0 && msg == _eatUp)
                {
                    _eatUp = 0;
                    RemoveHooksIfIdle();
                    return new IntPtr(1);
                }
                if (msg is WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_MBUTTONDOWN)
                {
                    var pt = Marshal.PtrToStructure<MsLlHookStruct>(lParam).pt;
                    // the window really under the pointer (a disabled window is skipped, so over the session it is the panel): covered by a menu or
                    // another window = not a click in the session
                    var under = WindowFromPoint(pt);
                    var g = Gates.FirstOrDefault(x => under == x.Panel || IsChild(x.Panel, under));
                    if (g != null)
                    {
                        Gates.Remove(g);
                        _eatUp = msg + 1;   // WM_xBUTTONUP = DOWN + 1
                        // outside the hook: a low-level hook must answer at once (focus and windows are changed right after)
                        var open = g.Open;
                        System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                        {
                            try { open(); } catch (Exception e) { SimpleLogHelper.Warning("INPUT-GATE: opening failed: " + e.Message); }
                        }));
                        return new IntPtr(1);   // the click only takes the session
                    }
                }
            }
            return CallNextHookEx(_hook, nCode, wParam, lParam);
        }

        private const int WH_MOUSE_LL = 14, WH_KEYBOARD_LL = 13;
        [StructLayout(LayoutKind.Sequential)] private struct Rect { public int L, T, R, B; }
        [StructLayout(LayoutKind.Sequential)] private struct GuiThreadInfo { public int cbSize, flags; public IntPtr hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret; public Rect rcCaret; }
        [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint idThread, ref GuiThreadInfo info);
        private const int WM_LBUTTONDOWN = 0x0201, WM_RBUTTONDOWN = 0x0204, WM_MBUTTONDOWN = 0x0207;
        private delegate IntPtr LowLevelProc(int nCode, IntPtr wParam, IntPtr lParam);
        [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] private struct MsLlHookStruct { public Point pt; public uint mouseData, flags, time; public IntPtr extra; }
        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelProc lpfn, IntPtr hMod, uint dwThreadId);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point p);
        [DllImport("user32.dll")] private static extern bool IsChild(IntPtr parent, IntPtr child);
    }
}
