using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using MediaHippo.App.Views;

namespace MediaHippo.App.Services;

/// <summary>
/// Pulsanti precedente, play/pausa e successivo sotto la miniatura della finestra nella barra
/// delle applicazioni di Windows (ITaskbarList3). Sugli altri sistemi non fa nulla.
/// </summary>
public sealed unsafe partial class TaskbarButtons
{
    private const uint WM_COMMAND = 0x0111;
    private const int THBN_CLICKED = 0x1800;
    private const uint THB_ICON = 0x2, THB_TOOLTIP = 0x4, THB_FLAGS = 0x8;
    private const uint THBF_ENABLED = 0x0;
    private const uint IdPrevious = 1, IdPlayPause = 2, IdNext = 3;

    private readonly IntPtr _hwnd;
    private readonly ITaskbarList3 _taskbar;
    private readonly IntPtr _iconPrevious, _iconPlay, _iconPause, _iconNext;
    private bool _added;
    private bool _playing;

    public sealed record Actions(Action PlayPause, Action Next, Action Previous);

    private TaskbarButtons(IntPtr hwnd, ITaskbarList3 taskbar, IntPtr prev, IntPtr play, IntPtr pause, IntPtr next)
    {
        _hwnd = hwnd;
        _taskbar = taskbar;
        _iconPrevious = prev;
        _iconPlay = play;
        _iconPause = pause;
        _iconNext = next;
    }

    /// <summary>Aggiunge i pulsanti alla finestra. Restituisce null se non si può (non Windows, errore COM).</summary>
    public static TaskbarButtons? Attach(Window window, Actions actions)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var hwnd = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (hwnd == IntPtr.Zero) return null;
        try
        {
            var clsid = new Guid("56FDF344-FD6D-11d0-958A-006097C9A090"); // TaskbarList
            var iid = typeof(ITaskbarList3).GUID;
            if (CoCreateInstance(in clsid, IntPtr.Zero, 1 /* CLSCTX_INPROC_SERVER */, in iid, out var unknown) != 0) return null;
            var taskbar = (ITaskbarList3)new StrategyBasedComWrappers()
                .GetOrCreateObjectForComInstance(unknown, CreateObjectFlags.UniqueInstance);
            Marshal.Release(unknown);
            taskbar.HrInit();

            var buttons = new TaskbarButtons(hwnd, taskbar,
                MakeIcon(window, "IconPrevious"), MakeIcon(window, "IconPlay"),
                MakeIcon(window, "IconPause"), MakeIcon(window, "IconNext"));

            // Explorer avvisa quando il pulsante della finestra è pronto (anche dopo un suo riavvio).
            var taskbarCreated = RegisterWindowMessageW("TaskbarButtonCreated");
            Win32Properties.AddWndProcHookCallback(window, (IntPtr _, uint msg, IntPtr wParam, IntPtr _, ref bool handled) =>
            {
                if (msg == taskbarCreated)
                {
                    buttons._added = false;
                    buttons.Add();
                }
                else if (msg == WM_COMMAND && ((int)wParam >> 16 & 0xFFFF) == THBN_CLICKED)
                {
                    switch ((uint)wParam & 0xFFFF)
                    {
                        case IdPrevious: actions.Previous(); handled = true; break;
                        case IdPlayPause: actions.PlayPause(); handled = true; break;
                        case IdNext: actions.Next(); handled = true; break;
                    }
                }
                return IntPtr.Zero;
            });
            buttons.Add();
            return buttons;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Mostra pausa mentre suona e play quando è fermo.</summary>
    public void SetPlaying(bool playing)
    {
        _playing = playing;
        if (!_added) return;
        var button = Button(IdPlayPause);
        try { _taskbar.ThumbBarUpdateButtons(_hwnd, 1, &button); } catch (Exception) { }
    }

    private void Add()
    {
        if (_added) return;
        var list = stackalloc THUMBBUTTON[3];
        list[0] = Button(IdPrevious);
        list[1] = Button(IdPlayPause);
        list[2] = Button(IdNext);
        try { _added = _taskbar.ThumbBarAddButtons(_hwnd, 3, list) == 0; } catch (Exception) { }
    }

    private THUMBBUTTON Button(uint id)
    {
        var (icon, tip) = id switch
        {
            IdPrevious => (_iconPrevious, "Precedente"),
            IdNext => (_iconNext, "Successivo"),
            _ => _playing ? (_iconPause, "Pausa") : (_iconPlay, "Riproduci"),
        };
        var b = new THUMBBUTTON { dwMask = THB_ICON | THB_TOOLTIP | THB_FLAGS, iId = id, hIcon = icon, dwFlags = THBF_ENABLED };
        for (var i = 0; i < tip.Length && i < 259; i++) b.szTip[i] = tip[i];
        return b;
    }

    /// <summary>Disegna l'icona del tema in bianco e la trasforma in un'icona di Windows.</summary>
    private static IntPtr MakeIcon(Window window, string key)
    {
        if (window.FindResource(key) is not Geometry geometry) return IntPtr.Zero;
        const int size = 32;
        var icon = new StrokeIcon { Data = geometry, Foreground = Brushes.White, Width = size, Height = size, StrokeThickness = 2.2 };
        icon.Measure(new Size(size, size));
        icon.Arrange(new Rect(0, 0, size, size));
        using var bitmap = new RenderTargetBitmap(new PixelSize(size, size));
        bitmap.Render(icon);
        using var png = new MemoryStream();
        bitmap.Save(png, new PngBitmapEncoderOptions());
        var bytes = png.ToArray();
        fixed (byte* data = bytes)
            return CreateIconFromResourceEx(data, (uint)bytes.Length, 1, 0x00030000, size, size, 0);
    }

    // ---------- Interop ----------

    [StructLayout(LayoutKind.Sequential)]
    internal struct THUMBBUTTON
    {
        public uint dwMask;
        public uint iId;
        public uint iBitmap;
        public IntPtr hIcon;
        public fixed char szTip[260];
        public uint dwFlags;
    }

    [GeneratedComInterface]
    [Guid("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf")]
    internal partial interface ITaskbarList3
    {
        // ITaskbarList
        void HrInit();
        void AddTab(IntPtr hwnd);
        void DeleteTab(IntPtr hwnd);
        void ActivateTab(IntPtr hwnd);
        void SetActiveAlt(IntPtr hwnd);
        // ITaskbarList2
        void MarkFullscreenWindow(IntPtr hwnd, int fullscreen);
        // ITaskbarList3
        void SetProgressValue(IntPtr hwnd, ulong completed, ulong total);
        void SetProgressState(IntPtr hwnd, int flags);
        void RegisterTab(IntPtr tab, IntPtr mdi);
        void UnregisterTab(IntPtr tab);
        void SetTabOrder(IntPtr tab, IntPtr insertBefore);
        void SetTabActive(IntPtr tab, IntPtr mdi, uint reserved);
        [PreserveSig] int ThumbBarAddButtons(IntPtr hwnd, uint count, THUMBBUTTON* buttons);
        [PreserveSig] int ThumbBarUpdateButtons(IntPtr hwnd, uint count, THUMBBUTTON* buttons);
        void ThumbBarSetImageList(IntPtr hwnd, IntPtr imageList);
        void SetOverlayIcon(IntPtr hwnd, IntPtr icon, IntPtr description);
        void SetThumbnailTooltip(IntPtr hwnd, IntPtr tip);
        void SetThumbnailClip(IntPtr hwnd, IntPtr clip);
    }

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid clsid, IntPtr outer, uint context, in Guid iid, out IntPtr instance);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterWindowMessageW(string name);

    [LibraryImport("user32.dll")]
    private static partial IntPtr CreateIconFromResourceEx(byte* data, uint size, int isIcon, uint version, int cx, int cy, uint flags);
}
