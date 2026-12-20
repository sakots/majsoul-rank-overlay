using System.ComponentModel;
using System.Runtime.InteropServices;
using Windows.Graphics.Capture;
using WinRT;

namespace RankOverlay.Windows;

internal sealed record CaptureWindow(nint Handle, uint ProcessId, string Title)
{
    private const int DwmwaCloaked = 14;
    private static readonly Guid CaptureInteropId = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
    private static readonly Guid CaptureItemId = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");

    public override string ToString() => Title;

    internal static unsafe List<CaptureWindow> Enumerate()
    {
        var windows = new List<CaptureWindow>();
        uint ownProcess = (uint)Environment.ProcessId;
        if (EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || GetWindowThreadProcessId(hwnd, out uint processId) == 0 || processId == ownProcess)
                return true;
            if (DwmGetWindowAttribute(hwnd, DwmwaCloaked, out int cloaked, sizeof(int)) >= 0 && cloaked != 0)
                return true;

            const int capacity = 512;
            char* title = stackalloc char[capacity];
            int length = GetWindowTextW(hwnd, title, capacity);
            if (length > 0)
            {
                var text = new ReadOnlySpan<char>(title, length).Trim();
                if (!text.IsEmpty) windows.Add(new(hwnd, processId, new string(text)));
            }
            return true;
        }, 0) == 0)
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return windows;
    }

    internal unsafe GraphicsCaptureItem CreateItem()
    {
        if (!IsWindowVisible(Handle) || GetWindowThreadProcessId(Handle, out uint processId) == 0 || processId != ProcessId)
            throw new InvalidOperationException("選択したウィンドウは利用できなくなりました。一覧を開き直してください。");

        using var interop = ActivationFactory.Get("Windows.Graphics.Capture.GraphicsCaptureItem", CaptureInteropId);
        nint self = interop.ThisPtr;
        // IGraphicsCaptureItemInterop::CreateForWindow is the first slot after IUnknown.
        var createForWindow = (delegate* unmanaged[Stdcall]<nint, nint, Guid*, nint*, int>)(*(nint**)self)[3];
        Guid iid = CaptureItemId;
        nint item = 0;
        try
        {
            Marshal.ThrowExceptionForHR(createForWindow(self, Handle, &iid, &item));
            return MarshalInspectable<GraphicsCaptureItem>.FromAbi(item);
        }
        finally
        {
            if (item != 0) Marshal.Release(item);
        }
    }

    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool WindowCallback(nint hwnd, nint parameter);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern int EnumWindows(WindowCallback callback, nint parameter);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint hwnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern unsafe int GetWindowTextW(nint hwnd, char* text, int count);

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out int value, int size);
}
