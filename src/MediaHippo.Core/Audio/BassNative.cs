using System.Runtime.InteropServices;

namespace MediaHippo.Core.Audio;

/// <summary>
/// Interop minimale verso BASS e BASSmix (https://www.un4seen.com), scritta a mano
/// per essere compatibile con Native AOT. Le DLL vanno accanto all'eseguibile
/// (vedi tools/get-bass.ps1).
/// </summary>
internal static unsafe partial class BassNative
{
    private const string Bass = "bass";
    private const string BassMix = "bassmix";

    public const int BASS_SAMPLE_FLOAT = 0x100;
    public const int BASS_STREAM_DECODE = 0x200000;
    public const int BASS_STREAM_AUTOFREE = 0x40000;
    public const int BASS_ASYNCFILE = 0x40000000;
    public const int BASS_UNICODE = unchecked((int)0x80000000);

    public const int BASS_MIXER_NONSTOP = 0x20000;
    public const int BASS_MIXER_CHAN_BUFFER = 0x2000;
    public const int BASS_MIXER_CHAN_NORAMPIN = 0x800000;

    public const int BASS_POS_BYTE = 0;
    public const int BASS_POS_MIXER_RESET = 0x10000;

    public const int BASS_SYNC_END = 2;
    public const int BASS_SYNC_POS = 0;
    public const int BASS_MIXER_ENV_VOL = 2;
    public const int BASS_SYNC_MIXTIME = 0x40000000;

    public const int BASS_ATTRIB_VOL = 2;
    /// <summary>Volume applicato ai dati (anche dei canali di decodifica); sopra 1.0 amplifica. BASS 2.4.17+.</summary>
    public const int BASS_ATTRIB_VOLDSP = 19;
    public const int BASS_ATTRIB_FREQ = 1;

    public const int BASS_ACTIVE_STOPPED = 0;
    public const int BASS_ACTIVE_PLAYING = 1;
    public const int BASS_ACTIVE_PAUSED = 3;

    public const int BASS_ERROR_ALREADY = 14;

    [StructLayout(LayoutKind.Sequential)]
    public struct BassChannelInfo
    {
        public int Freq;
        public int Chans;
        public int Flags;
        public int CType;
        public int OrigRes;
        public int Plugin;
        public int Sample;
        public nint Filename;
    }

    [LibraryImport(Bass, EntryPoint = "BASS_Init")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool Init(int device, int freq, int flags, nint win, nint clsid);

    [LibraryImport(Bass, EntryPoint = "BASS_Free")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool Free();

    [LibraryImport(Bass, EntryPoint = "BASS_ErrorGetCode")]
    public static partial int ErrorGetCode();

    [LibraryImport(Bass, EntryPoint = "BASS_PluginLoad", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int PluginLoad(string file, int flags);

    [LibraryImport(Bass, EntryPoint = "BASS_StreamCreateFile", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int StreamCreateFile([MarshalAs(UnmanagedType.Bool)] bool mem, string file, long offset, long length, int flags);

    [LibraryImport(Bass, EntryPoint = "BASS_StreamFree")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool StreamFree(int handle);

    [LibraryImport(Bass, EntryPoint = "BASS_ChannelGetInfo")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ChannelGetInfo(int handle, out BassChannelInfo info);

    [LibraryImport(Bass, EntryPoint = "BASS_ChannelPlay")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ChannelPlay(int handle, [MarshalAs(UnmanagedType.Bool)] bool restart);

    [LibraryImport(Bass, EntryPoint = "BASS_ChannelPause")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ChannelPause(int handle);

    [LibraryImport(Bass, EntryPoint = "BASS_ChannelStop")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ChannelStop(int handle);

    [LibraryImport(Bass, EntryPoint = "BASS_ChannelIsActive")]
    public static partial int ChannelIsActive(int handle);

    [LibraryImport(Bass, EntryPoint = "BASS_ChannelGetLength")]
    public static partial long ChannelGetLength(int handle, int mode);

    [LibraryImport(Bass, EntryPoint = "BASS_ChannelBytes2Seconds")]
    public static partial double ChannelBytes2Seconds(int handle, long pos);

    [LibraryImport(Bass, EntryPoint = "BASS_ChannelSeconds2Bytes")]
    public static partial long ChannelSeconds2Bytes(int handle, double pos);

    [LibraryImport(Bass, EntryPoint = "BASS_ChannelSetPosition")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ChannelSetPosition(int handle, long pos, int mode);

    [LibraryImport(Bass, EntryPoint = "BASS_ChannelSetAttribute")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ChannelSetAttribute(int handle, int attrib, float value);

    [LibraryImport(Bass, EntryPoint = "BASS_ChannelGetData")]
    public static partial int ChannelGetData(int handle, void* buffer, int length);

    [LibraryImport(Bass, EntryPoint = "BASS_ChannelSetSync")]
    public static partial int ChannelSetSync(int handle, int type, long param, delegate* unmanaged[Stdcall]<int, int, int, nint, void> proc, nint user);

    [LibraryImport(BassMix, EntryPoint = "BASS_Mixer_StreamCreate")]
    public static partial int MixerStreamCreate(int freq, int chans, int flags);

    [LibraryImport(BassMix, EntryPoint = "BASS_Mixer_StreamAddChannel")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool MixerStreamAddChannel(int handle, int channel, int flags);

    [LibraryImport(BassMix, EntryPoint = "BASS_Mixer_ChannelRemove")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool MixerChannelRemove(int handle);

    [LibraryImport(BassMix, EntryPoint = "BASS_Mixer_ChannelGetPosition")]
    public static partial long MixerChannelGetPosition(int handle, int mode);

    /// <summary>Un punto dell'inviluppo di volume: posizione in byte (formato del mixer) e valore.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct BASS_MIXER_NODE
    {
        public long Pos;
        public float Value;
    }

    [LibraryImport(BassMix, EntryPoint = "BASS_Mixer_ChannelSetEnvelope")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool MixerChannelSetEnvelope(int handle, int type, BASS_MIXER_NODE* nodes, int count);

    [LibraryImport(BassMix, EntryPoint = "BASS_Mixer_ChannelSetEnvelopePos")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool MixerChannelSetEnvelopePos(int handle, int type, long pos);

    [LibraryImport(BassMix, EntryPoint = "BASS_Mixer_ChannelSetPosition")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool MixerChannelSetPosition(int handle, long pos, int mode);

    // ---------- Effetti (equalizzatore) ----------

    /// <summary>Equalizzatore parametrico a una banda, incluso in BASS.</summary>
    public const int BASS_FX_DX8_PARAMEQ = 7;
    /// <summary>Guadagno sui dati, usato come preamplificazione dell'equalizzatore. BASS 2.4.15+.</summary>
    public const int BASS_FX_VOLUME = 9;

    [StructLayout(LayoutKind.Sequential)]
    public struct BASS_DX8_PARAMEQ
    {
        public float Center;     // Hz, 80–16000
        public float Bandwidth;  // semitoni, 1–36
        public float Gain;       // dB, -15–15
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BASS_FX_VOLUME_PARAM
    {
        public float Target;
        public float Current;
        public float Time;
        public int Curve;
    }

    [LibraryImport(Bass, EntryPoint = "BASS_ChannelSetFX")]
    public static partial int ChannelSetFX(int handle, int type, int priority);

    [LibraryImport(Bass, EntryPoint = "BASS_ChannelRemoveFX")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ChannelRemoveFX(int handle, int fx);

    [LibraryImport(Bass, EntryPoint = "BASS_FXSetParameters")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool FXSetParameters(int fx, void* parameters);
}
