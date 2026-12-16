using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace MediaHippo.App.Services;

/// <summary>
/// Tasti multimediali della tastiera (play/pausa, avanti, indietro, stop) anche quando MediaHippo
/// non è la finestra attiva. Su Windows li registra come tasti di sistema per la finestra principale;
/// sugli altri sistemi non fa nulla.
/// </summary>
public static partial class GlobalMediaKeys
{
    private const uint WM_HOTKEY = 0x0312;
    private const uint MOD_NOREPEAT = 0x4000;

    private static readonly (int Id, uint VirtualKey)[] Keys =
    [
        (0x4D01, 0xB3), // VK_MEDIA_PLAY_PAUSE
        (0x4D02, 0xB0), // VK_MEDIA_NEXT_TRACK
        (0x4D03, 0xB1), // VK_MEDIA_PREV_TRACK
        (0x4D04, 0xB2), // VK_MEDIA_STOP
    ];

    public sealed record Actions(Action PlayPause, Action Next, Action Previous, Action Stop);

    /// <summary>Registra i tasti per la finestra. Restituisce quanti tasti sono stati presi (un altro player può averli già).</summary>
    public static int Attach(Window window, Actions actions)
    {
        if (!OperatingSystem.IsWindows()) return 0;
        var handle = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (handle == IntPtr.Zero) return 0;

        var registered = 0;
        foreach (var (id, vk) in Keys)
            if (RegisterHotKey(handle, id, MOD_NOREPEAT, vk)) registered++;
        if (registered == 0) return 0;

        Win32Properties.AddWndProcHookCallback(window, (IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
        {
            if (msg != WM_HOTKEY) return IntPtr.Zero;
            Action? action = (int)wParam switch
            {
                0x4D01 => actions.PlayPause,
                0x4D02 => actions.Next,
                0x4D03 => actions.Previous,
                0x4D04 => actions.Stop,
                _ => null,
            };
            if (action is null) return IntPtr.Zero;
            action();
            handled = true;
            return IntPtr.Zero;
        });

        window.Closed += (_, _) =>
        {
            foreach (var (id, _) in Keys) UnregisterHotKey(handle, id);
        };
        return registered;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnregisterHotKey(IntPtr hWnd, int id);
}
