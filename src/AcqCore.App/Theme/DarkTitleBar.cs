using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace AcqCore.Theme;

/// <summary>
/// 창 제목 막대를 어둡게 그리도록 Windows에 요청합니다. 지원하지 않는 Windows에서는 아무 일도 하지 않습니다.
/// </summary>
internal static class DarkTitleBar
{
    // DWMWA_USE_IMMERSIVE_DARK_MODE (dwmapi.h). Windows 11(빌드 22000)부터 문서에 있는 값입니다.
    private const int UseImmersiveDarkMode = 20;

    public static void Apply(Window window)
    {
        if (new WindowInteropHelper(window).Handle is var handle && handle != IntPtr.Zero)
        {
            Set(handle);
        }
        else
        {
            window.SourceInitialized += (_, _) => Set(new WindowInteropHelper(window).Handle);
        }
    }

    private static void Set(IntPtr handle)
    {
        int enabled = 1;
        try
        {
            // 실패해도 제목 막대가 밝게 남을 뿐이므로 결과는 보지 않습니다.
            _ = DwmSetWindowAttribute(handle, UseImmersiveDarkMode, ref enabled, sizeof(int));
        }
        catch (DllNotFoundException)
        {
        }
        catch (EntryPointNotFoundException)
        {
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
