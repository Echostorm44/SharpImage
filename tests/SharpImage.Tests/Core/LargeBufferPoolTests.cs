using SharpImage.Core;

namespace SharpImage.Tests.Core;

/// <summary>Tests what is kept of the buffers for whole pictures, and that it is let go.</summary>
public class LargeBufferPoolTests
{
    private const int Large = 200_000;

    [Test]
    public async Task ALargeBufferIsUsedAgain_OnAnyThread()
    {
        LargeBufferPool<ushort> pool = new(LargeBufferPool<ushort>.MostKept);
        ushort[] first = pool.Rent(Large);
        await Assert.That(first.Length).IsEqualTo(262_144);
        pool.Return(first);
        await Assert.That(pool.BytesKept).IsEqualTo(262_144L * 2);
        ushort[]? second = null;
        Thread other = new(() => second = pool.Rent(Large));
        other.Start();
        other.Join();
        await Assert.That(ReferenceEquals(first, second)).IsTrue();
        await Assert.That(pool.BytesKept).IsEqualTo(0);
    }

    [Test]
    public async Task NoMoreIsKeptThanAllowed()
    {
        LargeBufferPool<byte> pool = new(1024 * 1024);
        byte[][] rented = [.. Enumerable.Range(0, 10).Select(_ => pool.Rent(256 * 1024))];
        foreach (byte[] buffer in rented)
        {
            pool.Return(buffer);
        }
        await Assert.That(pool.BytesKept).IsEqualTo(1024 * 1024);
    }

    [Test]
    public async Task LargerOnesMakeRoom_SmallerOnesDoNot()
    {
        LargeBufferPool<byte> pool = new(1024 * 1024);
        byte[] whole = pool.Rent(1024 * 1024);
        byte[] part = pool.Rent(256 * 1024);
        pool.Return(whole);
        pool.Return(part);
        await Assert.That(pool.BytesKept).IsEqualTo(256 * 1024);
        await Assert.That(ReferenceEquals(pool.Rent(256 * 1024), part)).IsTrue();
        pool.Return(part);
        pool.Return(whole);
        await Assert.That(pool.BytesKept).IsEqualTo(256 * 1024);
    }

    [Test]
    [Arguments(65_000)]
    [Arguments(65_537)]
    [Arguments(131_071)]
    [Arguments(131_072)]
    public async Task WhatIsGivenBack_IsWhatTheNextOneGets(int length)
    {
        LargeBufferPool<byte> pool = new(LargeBufferPool<byte>.MostKept);
        for (int time = 0; time < 5; time++)
        {
            pool.Return(pool.Rent(length));
        }
        await Assert.That(pool.BytesKept).IsLessThanOrEqualTo(131_072);
        pool.Rent(length);
        await Assert.That(pool.BytesKept).IsEqualTo(0);
    }

    [Test]
    public async Task SmallBuffersAreNotKeptHere()
    {
        LargeBufferPool<byte> pool = new(LargeBufferPool<byte>.MostKept);
        pool.Return(pool.Rent(1000));
        await Assert.That(pool.BytesKept).IsEqualTo(0);
    }

    [Test]
    [Arguments(131_072)]
    [Arguments(131_073)]
    [Arguments(5_000_000)]
    public async Task ABufferIsAtLeastAsLargeAsAsked(int length)
    {
        LargeBufferPool<byte> pool = new(LargeBufferPool<byte>.MostKept);
        await Assert.That(pool.Rent(length).Length).IsGreaterThanOrEqualTo(length);
    }

    [Test]
    public async Task ItIsClearedWhenAsked()
    {
        LargeBufferPool<byte> pool = new(LargeBufferPool<byte>.MostKept);
        byte[] buffer = pool.Rent(Large);
        buffer.AsSpan().Fill(7);
        pool.Return(buffer, clearArray: true);
        await Assert.That(pool.Rent(Large).AsSpan().IndexOfAnyExcept((byte)0)).IsEqualTo(-1);
    }

    [Test]
    public async Task AllOfItIsLetGoAWhileAfterTheLastUse()
    {
        LargeBufferPool<byte> pool = new(LargeBufferPool<byte>.MostKept);
        pool.Return(pool.Rent(Large));
        long until = Environment.TickCount64 + 30_000;
        while (pool.BytesKept > 0 && Environment.TickCount64 < until)
        {
            await Task.Delay(100);
        }
        await Assert.That(pool.BytesKept).IsEqualTo(0);
        // It works on, and does so again.
        pool.Return(pool.Rent(Large));
        await Assert.That(pool.BytesKept).IsGreaterThan(0);
    }
}
