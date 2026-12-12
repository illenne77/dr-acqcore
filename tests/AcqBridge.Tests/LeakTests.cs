namespace AcqBridge.Tests;

// 설계서 4장의 누수 감지 규칙을 확인한다.
public class LeakTests
{
    [Fact]
    public void Disposed_objects_leave_leak_counters_at_zero()
    {
        TestSupport.CollectAndFinalize();
        long finalizerReleasesBefore = ManagedImage.FinalizerReleaseCount;

        for (int i = 0; i < 50; i++)
        {
            using var input = TestSupport.Uniform(64, 64, 1000);
            using var dark = TestSupport.Uniform(64, 64, 100);
            using var flat = TestSupport.Uniform(64, 64, 2000);
            using var calibration = new CalibrationStore();
            calibration.SetDark(dark);
            calibration.SetFlat(flat);
            calibration.SetDefectMap(new byte[64 * 64], 64, 64);
            using var pipeline = new ProcessingPipeline();
            using ManagedImage output = pipeline.Process(input, calibration);
            _ = output.RenderToArray(output.AutoWindowLevel());
        }

        TestSupport.CollectAndFinalize();

        // 종료자가 대신 해제한 것이 없고, 엔진에 살아 있는 영상도 없다.
        Assert.Equal(0, ManagedImage.FinalizerReleaseCount - finalizerReleasesBefore);
        Assert.Equal(0, ManagedImage.LiveNativeCount);
    }

    [Fact]
    public void Finalizer_frees_and_counts_images_that_were_not_disposed()
    {
        TestSupport.CollectAndFinalize();
        long finalizerReleasesBefore = ManagedImage.FinalizerReleaseCount;

        TestSupport.AllocateWithoutDispose(5);
        TestSupport.CollectAndFinalize();

        // 누수 감지기가 실제로 잡아낸다: 5장 모두 종료자가 해제했고, 엔진에는 남은 것이 없다.
        Assert.Equal(5, ManagedImage.FinalizerReleaseCount - finalizerReleasesBefore);
        Assert.Equal(0, ManagedImage.LiveNativeCount);
    }

    [Fact]
    public void Failed_and_cancelled_calls_do_not_leak()
    {
        TestSupport.CollectAndFinalize();
        long finalizerReleasesBefore = ManagedImage.FinalizerReleaseCount;

        using (var input = TestSupport.Uniform(32, 32, 1000))
        using (var pipeline = new ProcessingPipeline())
        {
            // 보정 데이터 없음 → 오류
            Assert.Throws<BridgeException>(() => pipeline.Process(input, null));

            // 이미 취소된 토큰 → 취소
            TestSupport.DisableAll(pipeline.Options);
            pipeline.Options.DenoiseEnabled = true;
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            Assert.Throws<OperationCanceledException>(() => pipeline.Process(input, null, cts.Token));
        }
        Assert.Throws<BridgeException>(() => new ManagedImage(0, 0));

        TestSupport.CollectAndFinalize();
        Assert.Equal(0, ManagedImage.FinalizerReleaseCount - finalizerReleasesBefore);
        Assert.Equal(0, ManagedImage.LiveNativeCount);
    }
}
