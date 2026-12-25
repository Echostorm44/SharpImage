using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace SharpImage.Core;

/// <summary>
/// Buffers for whole pictures. <see cref="ArrayPool{T}.Shared"/> keeps the last array of every size for each thread
/// that returned one, and more for each processor, and lets go of them only in a later full collection: with pictures
/// decoded on many threads that came to hundreds of megabytes that nothing used. Here all threads share what is kept,
/// it is never more than <see cref="MostKept"/>, and a few seconds after the last use all of it is let go. Small
/// buffers still come from the shared pool, which is made for them.
/// </summary>
internal sealed class LargeBufferPool<T> : ArrayPool<T>
{
    /// <summary>From this many bytes on a buffer is kept here.</summary>
    internal const int SmallestKept = 128 * 1024;

    private static readonly TimeSpan idleTime = TimeSpan.FromSeconds(5);

    private readonly Lock gate = new();
    private readonly Stack<T[]>?[] kept = new Stack<T[]>?[32];
    private readonly long mostKept;
    private readonly Timer letGo;
    private long bytesKept;
    private long lastUse;
    private bool isTimerSet;

    internal LargeBufferPool(long mostKept)
    {
        this.mostKept = mostKept;
        letGo = new Timer(static pool => ((LargeBufferPool<T>)pool!).LetGoWhenIdle(), this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>The most that is kept of one kind of buffer, in bytes.</summary>
    internal const long MostKept = 64L * 1024 * 1024;

    public static new LargeBufferPool<T> Shared { get; } = new(MostKept);

    /// <summary>What is kept now, in bytes.</summary>
    internal long BytesKept
    {
        get
        {
            lock (gate)
            {
                return bytesKept;
            }
        }
    }

    public override T[] Rent(int minimumLength)
    {
        // Judged by what is handed out, as Return does: else one from the shared pool would come to stay here.
        if (minimumLength is < 2 or > 1 << 30 || !IsLarge((int)BitOperations.RoundUpToPowerOf2((uint)minimumLength)))
        {
            return ArrayPool<T>.Shared.Rent(minimumLength);
        }
        int size = BitOperations.Log2((uint)minimumLength - 1) + 1;
        lock (gate)
        {
            if (kept[size] is { Count: > 0 } ofThisSize)
            {
                T[] array = ofThisSize.Pop();
                bytesKept -= BytesOf(array.Length);
                lastUse = Environment.TickCount64;
                return array;
            }
        }
        return GC.AllocateUninitializedArray<T>(1 << size);
    }

    public override void Return(T[] array, bool clearArray = false)
    {
        ArgumentNullException.ThrowIfNull(array);
        if (!IsLarge(array.Length) || !BitOperations.IsPow2(array.Length))
        {
            ArrayPool<T>.Shared.Return(array, clearArray);
            return;
        }
        if (clearArray)
        {
            Array.Clear(array);
        }
        long bytes = BytesOf(array.Length);
        lock (gate)
        {
            int size = BitOperations.Log2((uint)array.Length);
            // One huge picture must not leave the ordinary ones without: the largest go first.
            for (int larger = kept.Length - 1; larger > size && bytesKept + bytes > mostKept; larger--)
            {
                while (bytesKept + bytes > mostKept && kept[larger] is { Count: > 0 } ofThatSize)
                {
                    bytesKept -= BytesOf(ofThatSize.Pop().Length);
                }
            }
            if (bytesKept + bytes > mostKept)
            {
                return;
            }
            (kept[size] ??= new Stack<T[]>()).Push(array);
            bytesKept += bytes;
            lastUse = Environment.TickCount64;
            if (!isTimerSet)
            {
                isTimerSet = true;
                letGo.Change(idleTime, Timeout.InfiniteTimeSpan);
            }
        }
    }

    /// <summary>Lets go of everything that is kept.</summary>
    internal void LetGo()
    {
        lock (gate)
        {
            Array.Clear(kept);
            bytesKept = 0;
        }
    }

    private void LetGoWhenIdle()
    {
        lock (gate)
        {
            TimeSpan idle = TimeSpan.FromMilliseconds(Environment.TickCount64 - lastUse);
            if (bytesKept > 0 && idle < idleTime)
            {
                letGo.Change(idleTime - idle, Timeout.InfiniteTimeSpan);
                return;
            }
            isTimerSet = false;
            LetGo();
        }
    }

    private static bool IsLarge(int length) => BytesOf(length) >= SmallestKept;

    private static long BytesOf(int length) => (long)length * Unsafe.SizeOf<T>();
}
