using System.Runtime.InteropServices;

namespace EgoBone.Live2D.CubismInterop;

/// <summary>
/// RAII native aligned memory buffer enforcing Live2DCubismCore alignment guarantees:
/// 64-byte alignment for MOC buffers (csmAlignofMoc) and 16-byte alignment for Model buffers (csmAlignofModel).
/// </summary>
public sealed unsafe class AlignedNativeBuffer : IDisposable
{
    public const nuint MocAlignment = 64;
    public const nuint ModelAlignment = 16;

    private void* _pointer;
    private bool _disposed;

    public nuint ByteLength { get; }
    public nuint Alignment { get; }
    public nint Address => _disposed ? nint.Zero : (nint)_pointer;
    public bool IsAligned => Address != nint.Zero && ((nuint)Address % Alignment) == 0;

    public AlignedNativeBuffer(nuint byteLength, nuint alignment)
    {
        if (byteLength == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(byteLength), "Aligned native buffer length must be positive.");
        }

        if (alignment == 0 || (alignment & (alignment - 1)) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(alignment), "Alignment must be a positive power of two.");
        }

        ByteLength = byteLength;
        Alignment = alignment;
        _pointer = NativeMemory.AlignedAlloc(byteLength, alignment);
        NativeMemory.Clear(_pointer, byteLength);
    }

    public static AlignedNativeBuffer AllocateMoc(ReadOnlySpan<byte> mocBytes)
    {
        AlignedNativeBuffer buffer = new((nuint)mocBytes.Length, MocAlignment);
        mocBytes.CopyTo(buffer.AsSpan());
        return buffer;
    }

    public static AlignedNativeBuffer AllocateModel(nuint modelByteSize) =>
        new(modelByteSize, ModelAlignment);

    public Span<byte> AsSpan()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return new Span<byte>(_pointer, checked((int)ByteLength));
    }

    public void* DangerousGetPointer()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _pointer;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_pointer is not null)
        {
            NativeMemory.AlignedFree(_pointer);
            _pointer = null;
        }

        GC.SuppressFinalize(this);
    }

    ~AlignedNativeBuffer()
    {
        Dispose();
    }
}
