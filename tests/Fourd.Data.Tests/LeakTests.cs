using System.Diagnostics;

namespace Fourd.Data.Tests;

/// <summary>Counts what the whole process holds, so it runs alone.</summary>
[CollectionDefinition(nameof(LeakTests), DisableParallelization = true)]
[Collection(nameof(LeakTests))]
public class LeakTests
{
    private static int Handles()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        return OperatingSystem.IsWindows()
            ? Process.GetCurrentProcess().HandleCount
            : Directory.GetFiles(OperatingSystem.IsLinux() ? "/proc/self/fd" : "/dev/fd").Length;
    }

    private static long Memory()
    {
        GC.Collect(2, GCCollectionMode.Aggressive, true, true);
        using var process = Process.GetCurrentProcess();
        return process.WorkingSet64;
    }

    [Fact]
    public void Ten_thousand_connections_leave_nothing_open()
    {
        using var server = new TestServer(scripted: true);
        void Cycle(int count)
        {
            for (var i = 0; i < count; i++)
            {
                using var connection = server.Open();
                if (i % 10 == 0)
                {
                    connection.Run("DELETE FROM t");
                }
            }
        }

        Cycle(500);
        var (handles, memory) = (Handles(), Memory());
        Cycle(10_000);
        Assert.Equal(10_500, server.Connections);
        Assert.InRange(Handles(), 0, handles + 20);
        Assert.InRange((Memory() - memory) >> 20, long.MinValue, 40);
    }

    [Fact]
    public void Thousands_of_queries_do_not_grow()
    {
        using var server = new TestServer(shared: true, handmade: true, name: "ErrorTests.An_error_in_a_later_page_comes_when_it_is_read");
        using var connection = server.Open("Pooling=false;Page Size=2");
        void Cycle(int count)
        {
            for (var i = 0; i < count; i++)
            {
                using var reader = connection.Query("SELECT 6 / id FROM T_LATE ORDER BY id DESC");
                Assert.True(reader.Read() && reader.Read());
                Assert.Throws<FourdException>(() => reader.Read());
            }
        }

        Cycle(500);
        var memory = Memory();
        Cycle(5_000);
        Assert.InRange((Memory() - memory) >> 20, long.MinValue, 40);
    }
}
