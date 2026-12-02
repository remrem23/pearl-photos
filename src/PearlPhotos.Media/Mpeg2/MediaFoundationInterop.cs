using System.Runtime.InteropServices;

namespace PearlPhotos.Media.Mpeg2;

// T100: the Media Foundation interfaces Pearl's MPEG-2 decoder transform implements or calls, in vtable order.

[ComImport]
[Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFAttributes
{
    [PreserveSig] int GetItem([MarshalAs(UnmanagedType.LPStruct)] Guid key, IntPtr value);
    [PreserveSig] int GetItemType([MarshalAs(UnmanagedType.LPStruct)] Guid key, out int type);
    [PreserveSig] int CompareItem([MarshalAs(UnmanagedType.LPStruct)] Guid key, IntPtr value, out bool result);
    [PreserveSig] int Compare(IntPtr theirs, int matchType, out bool result);
    [PreserveSig] int GetUINT32([MarshalAs(UnmanagedType.LPStruct)] Guid key, out uint value);
    [PreserveSig] int GetUINT64([MarshalAs(UnmanagedType.LPStruct)] Guid key, out ulong value);
    [PreserveSig] int GetDouble([MarshalAs(UnmanagedType.LPStruct)] Guid key, out double value);
    [PreserveSig] int GetGUID([MarshalAs(UnmanagedType.LPStruct)] Guid key, out Guid value);
    [PreserveSig] int GetStringLength([MarshalAs(UnmanagedType.LPStruct)] Guid key, out int length);
    [PreserveSig] int GetString([MarshalAs(UnmanagedType.LPStruct)] Guid key, IntPtr value, int size, out int length);
    [PreserveSig] int GetAllocatedString([MarshalAs(UnmanagedType.LPStruct)] Guid key, out IntPtr value, out int length);
    [PreserveSig] int GetBlobSize([MarshalAs(UnmanagedType.LPStruct)] Guid key, out int size);
    [PreserveSig] int GetBlob([MarshalAs(UnmanagedType.LPStruct)] Guid key, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] byte[] buffer, int size, out int written);
    [PreserveSig] int GetAllocatedBlob([MarshalAs(UnmanagedType.LPStruct)] Guid key, out IntPtr buffer, out int size);
    [PreserveSig] int GetUnknown([MarshalAs(UnmanagedType.LPStruct)] Guid key, [MarshalAs(UnmanagedType.LPStruct)] Guid iid, out IntPtr value);
    [PreserveSig] int SetItem([MarshalAs(UnmanagedType.LPStruct)] Guid key, IntPtr value);
    [PreserveSig] int DeleteItem([MarshalAs(UnmanagedType.LPStruct)] Guid key);
    [PreserveSig] int DeleteAllItems();
    [PreserveSig] int SetUINT32([MarshalAs(UnmanagedType.LPStruct)] Guid key, uint value);
    [PreserveSig] int SetUINT64([MarshalAs(UnmanagedType.LPStruct)] Guid key, ulong value);
    [PreserveSig] int SetDouble([MarshalAs(UnmanagedType.LPStruct)] Guid key, double value);
    [PreserveSig] int SetGUID([MarshalAs(UnmanagedType.LPStruct)] Guid key, [MarshalAs(UnmanagedType.LPStruct)] Guid value);
    [PreserveSig] int SetString([MarshalAs(UnmanagedType.LPStruct)] Guid key, [MarshalAs(UnmanagedType.LPWStr)] string value);
    [PreserveSig] int SetBlob([MarshalAs(UnmanagedType.LPStruct)] Guid key, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] byte[] buffer, int size);
    [PreserveSig] int SetUnknown([MarshalAs(UnmanagedType.LPStruct)] Guid key, [MarshalAs(UnmanagedType.IUnknown)] object? value);
    [PreserveSig] int LockStore();
    [PreserveSig] int UnlockStore();
    [PreserveSig] int GetCount(out int count);
    [PreserveSig] int GetItemByIndex(int index, out Guid key, IntPtr value);
    [PreserveSig] int CopyAllItems(IMFAttributes destination);
}

[ComImport]
[Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFMediaType
{
    [PreserveSig] int GetItem([MarshalAs(UnmanagedType.LPStruct)] Guid key, IntPtr value);
    [PreserveSig] int GetItemType([MarshalAs(UnmanagedType.LPStruct)] Guid key, out int type);
    [PreserveSig] int CompareItem([MarshalAs(UnmanagedType.LPStruct)] Guid key, IntPtr value, out bool result);
    [PreserveSig] int Compare(IntPtr theirs, int matchType, out bool result);
    [PreserveSig] int GetUINT32([MarshalAs(UnmanagedType.LPStruct)] Guid key, out uint value);
    [PreserveSig] int GetUINT64([MarshalAs(UnmanagedType.LPStruct)] Guid key, out ulong value);
    [PreserveSig] int GetDouble([MarshalAs(UnmanagedType.LPStruct)] Guid key, out double value);
    [PreserveSig] int GetGUID([MarshalAs(UnmanagedType.LPStruct)] Guid key, out Guid value);
    [PreserveSig] int GetStringLength([MarshalAs(UnmanagedType.LPStruct)] Guid key, out int length);
    [PreserveSig] int GetString([MarshalAs(UnmanagedType.LPStruct)] Guid key, IntPtr value, int size, out int length);
    [PreserveSig] int GetAllocatedString([MarshalAs(UnmanagedType.LPStruct)] Guid key, out IntPtr value, out int length);
    [PreserveSig] int GetBlobSize([MarshalAs(UnmanagedType.LPStruct)] Guid key, out int size);
    [PreserveSig] int GetBlob([MarshalAs(UnmanagedType.LPStruct)] Guid key, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] byte[] buffer, int size, out int written);
    [PreserveSig] int GetAllocatedBlob([MarshalAs(UnmanagedType.LPStruct)] Guid key, out IntPtr buffer, out int size);
    [PreserveSig] int GetUnknown([MarshalAs(UnmanagedType.LPStruct)] Guid key, [MarshalAs(UnmanagedType.LPStruct)] Guid iid, out IntPtr value);
    [PreserveSig] int SetItem([MarshalAs(UnmanagedType.LPStruct)] Guid key, IntPtr value);
    [PreserveSig] int DeleteItem([MarshalAs(UnmanagedType.LPStruct)] Guid key);
    [PreserveSig] int DeleteAllItems();
    [PreserveSig] int SetUINT32([MarshalAs(UnmanagedType.LPStruct)] Guid key, uint value);
    [PreserveSig] int SetUINT64([MarshalAs(UnmanagedType.LPStruct)] Guid key, ulong value);
    [PreserveSig] int SetDouble([MarshalAs(UnmanagedType.LPStruct)] Guid key, double value);
    [PreserveSig] int SetGUID([MarshalAs(UnmanagedType.LPStruct)] Guid key, [MarshalAs(UnmanagedType.LPStruct)] Guid value);
    [PreserveSig] int SetString([MarshalAs(UnmanagedType.LPStruct)] Guid key, [MarshalAs(UnmanagedType.LPWStr)] string value);
    [PreserveSig] int SetBlob([MarshalAs(UnmanagedType.LPStruct)] Guid key, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] byte[] buffer, int size);
    [PreserveSig] int SetUnknown([MarshalAs(UnmanagedType.LPStruct)] Guid key, [MarshalAs(UnmanagedType.IUnknown)] object? value);
    [PreserveSig] int LockStore();
    [PreserveSig] int UnlockStore();
    [PreserveSig] int GetCount(out int count);
    [PreserveSig] int GetItemByIndex(int index, out Guid key, IntPtr value);
    [PreserveSig] int CopyAllItems(IMFAttributes destination);
    [PreserveSig] int GetMajorType(out Guid major);
    [PreserveSig] int IsCompressedFormat(out bool compressed);
    [PreserveSig] int IsEqual(IMFMediaType other, out int flags);
    [PreserveSig] int GetRepresentation(Guid representation, out IntPtr value);
    [PreserveSig] int FreeRepresentation(Guid representation, IntPtr value);
}

[ComImport]
[Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFSample
{
    [PreserveSig] int GetItem([MarshalAs(UnmanagedType.LPStruct)] Guid key, IntPtr value);
    [PreserveSig] int GetItemType([MarshalAs(UnmanagedType.LPStruct)] Guid key, out int type);
    [PreserveSig] int CompareItem([MarshalAs(UnmanagedType.LPStruct)] Guid key, IntPtr value, out bool result);
    [PreserveSig] int Compare(IntPtr theirs, int matchType, out bool result);
    [PreserveSig] int GetUINT32([MarshalAs(UnmanagedType.LPStruct)] Guid key, out uint value);
    [PreserveSig] int GetUINT64([MarshalAs(UnmanagedType.LPStruct)] Guid key, out ulong value);
    [PreserveSig] int GetDouble([MarshalAs(UnmanagedType.LPStruct)] Guid key, out double value);
    [PreserveSig] int GetGUID([MarshalAs(UnmanagedType.LPStruct)] Guid key, out Guid value);
    [PreserveSig] int GetStringLength([MarshalAs(UnmanagedType.LPStruct)] Guid key, out int length);
    [PreserveSig] int GetString([MarshalAs(UnmanagedType.LPStruct)] Guid key, IntPtr value, int size, out int length);
    [PreserveSig] int GetAllocatedString([MarshalAs(UnmanagedType.LPStruct)] Guid key, out IntPtr value, out int length);
    [PreserveSig] int GetBlobSize([MarshalAs(UnmanagedType.LPStruct)] Guid key, out int size);
    [PreserveSig] int GetBlob([MarshalAs(UnmanagedType.LPStruct)] Guid key, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] byte[] buffer, int size, out int written);
    [PreserveSig] int GetAllocatedBlob([MarshalAs(UnmanagedType.LPStruct)] Guid key, out IntPtr buffer, out int size);
    [PreserveSig] int GetUnknown([MarshalAs(UnmanagedType.LPStruct)] Guid key, [MarshalAs(UnmanagedType.LPStruct)] Guid iid, out IntPtr value);
    [PreserveSig] int SetItem([MarshalAs(UnmanagedType.LPStruct)] Guid key, IntPtr value);
    [PreserveSig] int DeleteItem([MarshalAs(UnmanagedType.LPStruct)] Guid key);
    [PreserveSig] int DeleteAllItems();
    [PreserveSig] int SetUINT32([MarshalAs(UnmanagedType.LPStruct)] Guid key, uint value);
    [PreserveSig] int SetUINT64([MarshalAs(UnmanagedType.LPStruct)] Guid key, ulong value);
    [PreserveSig] int SetDouble([MarshalAs(UnmanagedType.LPStruct)] Guid key, double value);
    [PreserveSig] int SetGUID([MarshalAs(UnmanagedType.LPStruct)] Guid key, [MarshalAs(UnmanagedType.LPStruct)] Guid value);
    [PreserveSig] int SetString([MarshalAs(UnmanagedType.LPStruct)] Guid key, [MarshalAs(UnmanagedType.LPWStr)] string value);
    [PreserveSig] int SetBlob([MarshalAs(UnmanagedType.LPStruct)] Guid key, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] byte[] buffer, int size);
    [PreserveSig] int SetUnknown([MarshalAs(UnmanagedType.LPStruct)] Guid key, [MarshalAs(UnmanagedType.IUnknown)] object? value);
    [PreserveSig] int LockStore();
    [PreserveSig] int UnlockStore();
    [PreserveSig] int GetCount(out int count);
    [PreserveSig] int GetItemByIndex(int index, out Guid key, IntPtr value);
    [PreserveSig] int CopyAllItems(IMFAttributes destination);
    [PreserveSig] int GetSampleFlags(out int flags);
    [PreserveSig] int SetSampleFlags(int flags);
    [PreserveSig] int GetSampleTime(out long time);
    [PreserveSig] int SetSampleTime(long time);
    [PreserveSig] int GetSampleDuration(out long duration);
    [PreserveSig] int SetSampleDuration(long duration);
    [PreserveSig] int GetBufferCount(out int count);
    [PreserveSig] int GetBufferByIndex(int index, out IMFMediaBuffer buffer);
    [PreserveSig] int ConvertToContiguousBuffer(out IMFMediaBuffer buffer);
    [PreserveSig] int AddBuffer(IMFMediaBuffer buffer);
    [PreserveSig] int RemoveBufferByIndex(int index);
    [PreserveSig] int RemoveAllBuffers();
    [PreserveSig] int GetTotalLength(out int length);
    [PreserveSig] int CopyToBuffer(IMFMediaBuffer buffer);
}

[ComImport]
[Guid("045fa593-8799-42b8-bc8d-8968c6453507")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFMediaBuffer
{
    [PreserveSig] int Lock(out IntPtr buffer, out int maxLength, out int currentLength);
    [PreserveSig] int Unlock();
    [PreserveSig] int GetCurrentLength(out int length);
    [PreserveSig] int SetCurrentLength(int length);
    [PreserveSig] int GetMaxLength(out int length);
}

[StructLayout(LayoutKind.Sequential)]
internal struct MftInputStreamInfo
{
    public long MaxLatency;
    public int Flags;
    public int Size;
    public int MaxLookahead;
    public int Alignment;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MftOutputStreamInfo
{
    public int Flags;
    public int Size;
    public int Alignment;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MftOutputDataBuffer
{
    public int StreamId;
    public IntPtr Sample;
    public int Status;
    public IntPtr Events;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MftRegisterTypeInfo
{
    public Guid Major;
    public Guid Subtype;
}

[ComImport]
[Guid("bf94c121-5b05-4e6f-8000-ba598961414d")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFTransform
{
    [PreserveSig] int GetStreamLimits(out int inputMinimum, out int inputMaximum, out int outputMinimum, out int outputMaximum);
    [PreserveSig] int GetStreamCount(out int inputStreams, out int outputStreams);
    [PreserveSig] int GetStreamIDs(int inputSize, IntPtr inputIds, int outputSize, IntPtr outputIds);
    [PreserveSig] int GetInputStreamInfo(int streamId, out MftInputStreamInfo info);
    [PreserveSig] int GetOutputStreamInfo(int streamId, out MftOutputStreamInfo info);
    [PreserveSig] int GetAttributes(out IMFAttributes? attributes);
    [PreserveSig] int GetInputStreamAttributes(int streamId, out IMFAttributes? attributes);
    [PreserveSig] int GetOutputStreamAttributes(int streamId, out IMFAttributes? attributes);
    [PreserveSig] int DeleteInputStream(int streamId);
    [PreserveSig] int AddInputStreams(int count, IntPtr ids);
    [PreserveSig] int GetInputAvailableType(int streamId, int index, out IMFMediaType? type);
    [PreserveSig] int GetOutputAvailableType(int streamId, int index, out IMFMediaType? type);
    [PreserveSig] int SetInputType(int streamId, IMFMediaType? type, int flags);
    [PreserveSig] int SetOutputType(int streamId, IMFMediaType? type, int flags);
    [PreserveSig] int GetInputCurrentType(int streamId, out IMFMediaType? type);
    [PreserveSig] int GetOutputCurrentType(int streamId, out IMFMediaType? type);
    [PreserveSig] int GetInputStatus(int streamId, out int flags);
    [PreserveSig] int GetOutputStatus(out int flags);
    [PreserveSig] int SetOutputBounds(long lower, long upper);
    [PreserveSig] int ProcessEvent(int streamId, IntPtr mediaEvent);
    [PreserveSig] int ProcessMessage(int message, IntPtr parameter);
    [PreserveSig] int ProcessInput(int streamId, IMFSample? sample, int flags);
    [PreserveSig] int ProcessOutput(int flags, int count, IntPtr buffers, out int status);
}

[ComImport]
[Guid("00000001-0000-0000-C000-000000000046")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IClassFactory
{
    [PreserveSig] int CreateInstance(IntPtr outer, ref Guid iid, out IntPtr instance);
    [PreserveSig] int LockServer(bool locked);
}

internal static class MediaFoundation
{
    public const int Version = 0x00020070;
    public const int StartupLite = 1;
    public const int ENotImplemented = unchecked((int)0x80004001);
    public const int ENoAggregation = unchecked((int)0x80040110);
    public const int InvalidStreamNumber = unchecked((int)0xC00D36B3);
    public const int InvalidMediaType = unchecked((int)0xC00D36B4);
    public const int NotAccepting = unchecked((int)0xC00D36B5);
    public const int NoMoreTypes = unchecked((int)0xC00D36B9);
    public const int TypeNotSet = unchecked((int)0xC00D6D60);
    public const int StreamChange = unchecked((int)0xC00D6D61);
    public const int NeedMoreInput = unchecked((int)0xC00D6D72);

    public static readonly Guid MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    public static readonly Guid Subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    public static readonly Guid FrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d");
    public static readonly Guid FrameRate = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    public static readonly Guid PixelAspectRatio = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
    public static readonly Guid InterlaceMode = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    public static readonly Guid DefaultStride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
    public static readonly Guid AllSamplesIndependent = new("c9173739-5e56-461c-b713-46fb995cb95f");
    public static readonly Guid FixedSizeSamples = new("b8ebefaf-b718-4e04-b0a9-116775e3321b");
    public static readonly Guid SampleSize = new("dad3ab78-1990-408b-bce2-eba673dacc10");
    public static readonly Guid YuvMatrix = new("3e23d450-2c75-4d25-a00e-b91670d12327");
    public static readonly Guid NominalRange = new("c21b8ee5-b956-4071-8daf-325edf5cab11");
    public static readonly Guid MpegSequenceHeader = new("3c036de7-3ad0-4c9e-9216-ee6d6ac21cb3");
    public static readonly Guid MediaTypeVideo = new("73646976-0000-0010-8000-00aa00389b71");
    public static readonly Guid VideoFormatMpeg2 = new("e06d8026-db46-11cf-b4d1-00805f6cbbea");
    public static readonly Guid VideoFormatNv12 = new("3231564e-0000-0010-8000-00aa00389b71");
    public static readonly Guid VideoDecoderCategory = new("d6c02d4b-6833-45b4-971a-05a4b04bab91");
    public static readonly Guid SampleCleanPoint = new("9cdf01d8-a0f0-43ba-b077-eaa06cbd728a");
    public static readonly Guid SampleDiscontinuity = new("9cdf01d9-a0f0-43ba-b077-eaa06cbd728a");
    public static readonly Guid SampleInterlaced = new("b1d5830a-deb8-40e3-90fa-389943716461");
    public static readonly Guid SampleBottomFieldFirst = new("941ce0a3-6ae3-4dda-9a08-a64298340617");
    public static readonly Guid SampleRepeatFirstField = new("304d257c-7493-4fbd-b149-9228de8d9a99");

    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFStartup(int version, int flags);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFCreateAttributes(out IMFAttributes attributes, int initialSize);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFCreateMediaType(out IMFMediaType mediaType);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFCreateSample(out IMFSample sample);

    [DllImport("mfplat.dll", ExactSpelling = true)]
    public static extern int MFCreateMemoryBuffer(int maxLength, out IMFMediaBuffer buffer);

    [DllImport("mfplat.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    public static extern int MFTRegisterLocal(
        IClassFactory factory,
        [MarshalAs(UnmanagedType.LPStruct)] Guid category,
        string name,
        int flags,
        int inputTypeCount,
        [In] MftRegisterTypeInfo[] inputTypes,
        int outputTypeCount,
        [In] MftRegisterTypeInfo[] outputTypes);

    public static void Check(int hr)
    {
        if (hr < 0)
        {
            Marshal.ThrowExceptionForHR(hr);
        }
    }
}
