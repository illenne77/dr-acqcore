using System.Runtime.CompilerServices;

// 누수 카운터는 프로세스 전체의 값이라, 시험을 한 번에 하나씩 돌린다.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace AcqBridge.Tests;

internal static class TestSupport
{
    public static ManagedImage Uniform(int width, int height, ushort value)
    {
        var pixels = new ushort[width * height];
        Array.Fill(pixels, value);
        return ManagedImage.FromPixels(pixels, width, height);
    }

    public static ManagedImage Generate(int width, int height, Func<int, int, ushort> f)
    {
        var pixels = new ushort[width * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                pixels[y * width + x] = f(x, y);
            }
        }
        return ManagedImage.FromPixels(pixels, width, height);
    }

    /// <summary>보정 단계를 모두 끈 설정으로 만든다.</summary>
    public static void DisableAll(PipelineOptions options)
    {
        options.OffsetEnabled = false;
        options.GainEnabled = false;
        options.DefectEnabled = false;
        options.DenoiseEnabled = false;
        options.EnhanceEnabled = false;
    }

    /// <summary>GC를 강제로 돌리고 종료자가 끝나기를 기다린다.</summary>
    public static void CollectAndFinalize()
    {
        for (int i = 0; i < 3; i++)
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true);
            GC.WaitForPendingFinalizers();
        }
    }

    /// <summary>Dispose하지 않고 영상을 만들어 버린다. JIT이 지역 변수를 붙들지 않게 따로 뗀 메서드다.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void AllocateWithoutDispose(int count)
    {
        for (int i = 0; i < count; i++)
        {
            _ = new ManagedImage(32, 32);
        }
    }
}
