using System.Runtime.InteropServices;

namespace BiliVision.Interop;

internal enum MpvFormat
{
    None = 0,
    String = 1,
    OsdString = 2,
    Flag = 3,
    Int64 = 4,
    Double = 5,
    Node = 6,
    NodeArray = 7,
    NodeMap = 8,
    ByteArray = 9
}

internal enum MpvEventId
{
    None = 0,
    Shutdown = 1,
    LogMessage = 2,
    GetPropertyReply = 3,
    SetPropertyReply = 4,
    CommandReply = 5,
    StartFile = 6,
    EndFile = 7,
    FileLoaded = 8,
    Idle = 11,
    Tick = 14,
    ClientMessage = 16,
    VideoReconfig = 17,
    AudioReconfig = 18,
    Seek = 20,
    PlaybackRestart = 21,
    PropertyChange = 22,
    QueueOverflow = 24,
    Hook = 25
}

[StructLayout(LayoutKind.Sequential)]
internal struct MpvEvent
{
    public MpvEventId EventId;
    public int Error;
    public ulong ReplyUserdata;
    public nint Data;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MpvEventProperty
{
    public nint Name;
    public MpvFormat Format;
    public nint Data;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MpvEventEndFile
{
    public int Reason;
    public int Error;
    public long PlaylistEntryId;
    public long PlaylistInsertId;
    public int PlaylistInsertNumEntries;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MpvEventLogMessage
{
    public nint Prefix;
    public nint Level;
    public nint Text;
    public int LogLevel;
}

[StructLayout(LayoutKind.Explicit, Size = 16)]
internal struct MpvNode
{
    [FieldOffset(0)] public nint StringPtr;
    [FieldOffset(0)] public int Flag;
    [FieldOffset(0)] public long Int64;
    [FieldOffset(0)] public double Double;
    [FieldOffset(0)] public nint ListPtr;
    [FieldOffset(8)] public MpvFormat Format;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MpvNodeList
{
    public int Num;
    public nint Values;
    public nint Keys;
}

internal sealed class MpvException : Exception
{
    public int ErrorCode { get; }
    public MpvException(int errorCode, string context)
        : base($"{context}: {LibMpv.ErrorString(errorCode)} ({errorCode})")
    {
        ErrorCode = errorCode;
    }

    public static void ThrowIfError(int code, string context)
    {
        if (code < 0) throw new MpvException(code, context);
    }
}

internal static unsafe partial class LibMpv
{
    private const string DllName = "libmpv-2.dll";

    [LibraryImport(DllName)]
    public static partial uint mpv_client_api_version();

    [LibraryImport(DllName)]
    public static partial nint mpv_create();

    [LibraryImport(DllName)]
    public static partial int mpv_initialize(nint ctx);

    [LibraryImport(DllName)]
    public static partial void mpv_terminate_destroy(nint ctx);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int mpv_set_option_string(nint ctx, string name, string data);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int mpv_set_property_string(nint ctx, string name, string data);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int mpv_set_property(nint ctx, string name, MpvFormat format, void* data);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int mpv_get_property(nint ctx, string name, MpvFormat format, void* data);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint mpv_get_property_string(nint ctx, string name);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int mpv_observe_property(nint ctx, ulong replyUserdata, string name, MpvFormat format);

    [LibraryImport(DllName)]
    public static partial int mpv_command(nint ctx, byte** args);

    [LibraryImport(DllName)]
    public static partial int mpv_command_async(nint ctx, ulong replyUserdata, byte** args);

    [LibraryImport(DllName)]
    public static partial MpvEvent* mpv_wait_event(nint ctx, double timeout);

    [LibraryImport(DllName)]
    public static partial void mpv_wakeup(nint ctx);

    [LibraryImport(DllName)]
    public static partial void mpv_free(nint data);

    [LibraryImport(DllName)]
    public static partial nint mpv_error_string(int error);

    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Utf8)]
    public static partial int mpv_request_log_messages(nint ctx, string minLevel);

    public static string ErrorString(int error)
    {
        nint ptr = mpv_error_string(error);
        return ptr == 0 ? $"mpv error {error}" : Marshal.PtrToStringUTF8(ptr) ?? $"mpv error {error}";
    }

    public static string? GetPropertyString(nint ctx, string name)
    {
        nint ptr = mpv_get_property_string(ctx, name);
        if (ptr == 0) return null;
        try { return Marshal.PtrToStringUTF8(ptr); }
        finally { mpv_free(ptr); }
    }

    public static int Command(nint ctx, params string[] args)
    {
        byte** argv = stackalloc byte*[args.Length + 1];
        nint* allocs = stackalloc nint[args.Length];
        for (int i = 0; i < args.Length; i++)
        {
            allocs[i] = Marshal.StringToCoTaskMemUTF8(args[i]);
            argv[i] = (byte*)allocs[i];
        }
        argv[args.Length] = null;
        try
        {
            return mpv_command(ctx, argv);
        }
        finally
        {
            for (int i = 0; i < args.Length; i++)
                Marshal.FreeCoTaskMem(allocs[i]);
        }
    }

    /// <summary>
    /// Safely sets a string-list property (such as audio-files or http-header-fields)
    /// using MPV_FORMAT_NODE_ARRAY so URLs with commas or special characters never break parsing.
    /// </summary>
    public static int SetStringArrayProperty(nint ctx, string name, IReadOnlyList<string> values)
    {
        nint[] strPtrs = new nint[values.Count];
        MpvNode[] items = new MpvNode[values.Count];
        try
        {
            for (int i = 0; i < values.Count; i++)
            {
                strPtrs[i] = Marshal.StringToCoTaskMemUTF8(values[i]);
                items[i] = new MpvNode
                {
                    StringPtr = strPtrs[i],
                    Format = MpvFormat.String
                };
            }

            fixed (MpvNode* pItems = items)
            {
                var list = new MpvNodeList
                {
                    Num = values.Count,
                    Values = (nint)pItems,
                    Keys = 0
                };
                var root = new MpvNode
                {
                    ListPtr = (nint)(&list),
                    Format = MpvFormat.NodeArray
                };
                return mpv_set_property(ctx, name, MpvFormat.Node, &root);
            }
        }
        finally
        {
            foreach (nint ptr in strPtrs)
            {
                if (ptr != 0) Marshal.FreeCoTaskMem(ptr);
            }
        }
    }
}
