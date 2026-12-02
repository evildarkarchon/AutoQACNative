using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Logging;
using Microsoft.Extensions.Logging;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Logging;

public sealed class LogRingBufferTests
{
    [Fact]
    public void Append_EvictsOldestEntriesFifoAtDefaultCapacityOf2000()
    {
        var buffer = new LogRingBuffer();
        buffer.Capacity.ShouldBe(2_000);

        var startTime = new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
        for (var i = 1; i <= 2_050; i++)
        {
            buffer.Append(startTime.AddMilliseconds(i), LogLevel.Information, "Test.Category", $"Message #{i}");
        }

        buffer.Count.ShouldBe(2_000);
        var snapshot = buffer.Snapshot();
        snapshot.Count.ShouldBe(2_000);
        snapshot[0].Message.ShouldBe("Message #51");
        snapshot[0].SequenceId.ShouldBe(51);
        snapshot[^1].Message.ShouldBe("Message #2050");
        snapshot[^1].SequenceId.ShouldBe(2_050);
    }

    [Fact]
    public void AppendAndClear_RaiseChangeNotificationsWithConsistentSnapshots()
    {
        var buffer = new LogRingBuffer(capacity: 3);
        var events = new List<LogRingBufferChangedEventArgs>();
        buffer.Changed += (_, e) =>
        {
            // Verify subscriber can safely read Snapshot inside callback without deadlocking.
            _ = buffer.Snapshot();
            events.Add(e);
        };

        var now = new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
        buffer.Append(now, LogLevel.Warning, "Engine", "Warn 1");
        buffer.Append(now.AddSeconds(1), LogLevel.Error, "Engine", "Error 2", "System.IO.IOException: disk");
        buffer.Clear();

        events.Count.ShouldBe(3);
        events[0].ChangeKind.ShouldBe(LogRingBufferChangeKind.Added);
        events[0].Entry!.Message.ShouldBe("Warn 1");
        events[0].Count.ShouldBe(1);

        events[1].ChangeKind.ShouldBe(LogRingBufferChangeKind.Added);
        events[1].Entry!.Exception.ShouldBe("System.IO.IOException: disk");
        events[1].Count.ShouldBe(2);

        events[2].ChangeKind.ShouldBe(LogRingBufferChangeKind.Cleared);
        events[2].Entry.ShouldBeNull();
        events[2].Count.ShouldBe(0);

        buffer.Count.ShouldBe(0);
        buffer.Snapshot().ShouldBeEmpty();
    }

    [Fact]
    public async Task AppendAndSnapshot_AreThreadSafeUnderConcurrentWriters()
    {
        var buffer = new LogRingBuffer(capacity: 2_000);
        const int writerCount = 8;
        const int messagesPerWriter = 400;

        var tasks = Enumerable.Range(0, writerCount)
            .Select(writerId => Task.Run(() =>
            {
                for (var i = 0; i < messagesPerWriter; i++)
                {
                    buffer.Append(DateTimeOffset.UtcNow, LogLevel.Debug, $"Writer.{writerId}", $"Entry {writerId}-{i}");
                    if (i % 50 == 0)
                    {
                        _ = buffer.Snapshot();
                    }
                }
            }))
            .ToArray();

        await Task.WhenAll(tasks);

        var snapshot = buffer.Snapshot();
        buffer.Count.ShouldBe(2_000);
        snapshot.Count.ShouldBe(2_000);

        // Sequence IDs in the FIFO buffer must be strictly increasing with no gaps.
        for (var i = 1; i < snapshot.Count; i++)
        {
            snapshot[i].SequenceId.ShouldBe(snapshot[i - 1].SequenceId + 1);
        }

        snapshot[^1].SequenceId.ShouldBe(writerCount * messagesPerWriter);
    }
}
