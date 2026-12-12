namespace AcqBridge.Tests;

public class PipelineTests
{
    [Fact]
    public void Options_start_with_engine_defaults()
    {
        using var pipeline = new ProcessingPipeline();
        PipelineOptions options = pipeline.Options;
        Assert.True(options.OffsetEnabled && options.GainEnabled && options.DefectEnabled);
        Assert.True(options.DenoiseEnabled && options.EnhanceEnabled);
        Assert.Equal(5, options.DenoiseDiameter);
        Assert.Equal(4, options.EnhanceLevels);
        Assert.Equal(1.5, options.EnhanceDetailGain);
    }

    [Fact]
    public void Offset_and_gain_give_the_same_values_as_the_engine_tests()
    {
        // 엔진 시험 GainUsesDarkSubtractedFlat과 같은 수치.
        using var dark = TestSupport.Uniform(8, 4, 100);
        using var flat = TestSupport.Generate(8, 4, (x, _) => (ushort)(x < 4 ? 2100 : 1100));
        using var input = TestSupport.Generate(8, 4, (x, _) => (ushort)(x < 4 ? 1100 : 600));
        using var calibration = new CalibrationStore();
        calibration.SetDark(dark);
        calibration.SetFlat(flat);
        Assert.True(calibration.HasDark && calibration.HasFlat);
        Assert.False(calibration.HasDefectMap);

        using var pipeline = new ProcessingPipeline();
        TestSupport.DisableAll(pipeline.Options);
        pipeline.Options.OffsetEnabled = true;
        pipeline.Options.GainEnabled = true;

        using ManagedImage output = pipeline.Process(input, calibration);
        Assert.All(output.ToArray(), value => Assert.Equal(750, value));
        Assert.Equal(1100, input.ToArray()[0]); // 입력은 바뀌지 않는다
    }

    [Fact]
    public void Defect_map_from_managed_array_is_applied()
    {
        ushort[] pixels = Enumerable.Repeat((ushort)500, 36).ToArray();
        pixels[2 * 6 + 2] = 4000;
        using var input = ManagedImage.FromPixels(pixels, 6, 6);
        var map = new byte[36];
        map[2 * 6 + 2] = 1;
        using var calibration = new CalibrationStore();
        calibration.SetDefectMap(map, 6, 6);

        using var pipeline = new ProcessingPipeline();
        TestSupport.DisableAll(pipeline.Options);
        pipeline.Options.DefectEnabled = true;
        using ManagedImage output = pipeline.Process(input, calibration);
        Assert.Equal(500, output.ToArray()[2 * 6 + 2]);
    }

    [Fact]
    public void Calibration_survives_save_and_load()
    {
        string path = Path.Combine(Path.GetTempPath(), "acq-bridge-" + Guid.NewGuid().ToString("N") + ".acqcal");
        try
        {
            using (var dark = TestSupport.Uniform(4, 4, 100))
            using (var saved = new CalibrationStore())
            {
                saved.SetDark(dark);
                saved.Save(path);
            }

            using var loaded = new CalibrationStore();
            loaded.Load(path);
            Assert.True(loaded.HasDark);
            Assert.False(loaded.HasFlat);

            using var input = TestSupport.Uniform(4, 4, 1000);
            using var pipeline = new ProcessingPipeline();
            TestSupport.DisableAll(pipeline.Options);
            pipeline.Options.OffsetEnabled = true;
            using ManagedImage output = pipeline.Process(input, loaded);
            Assert.All(output.ToArray(), value => Assert.Equal(900, value));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Progress_events_and_timings_follow_enabled_stages()
    {
        using var input = TestSupport.Uniform(16, 16, 1000);
        using var pipeline = new ProcessingPipeline();
        TestSupport.DisableAll(pipeline.Options);
        pipeline.Options.DenoiseEnabled = true;
        pipeline.Options.EnhanceEnabled = true;

        var seen = new List<string>();
        int callerThread = Environment.CurrentManagedThreadId;
        pipeline.ProgressChanged += (sender, e) =>
        {
            Assert.Same(pipeline, sender);
            Assert.Equal(callerThread, Environment.CurrentManagedThreadId); // 브리지는 스레드를 만들지 않는다
            seen.Add($"{e.Completed}/{e.Total} {e.StageName}");
        };

        using ManagedImage output = pipeline.Process(input, null);

        Assert.Equal(["1/2 denoise", "2/2 enhance"], seen);
        Assert.Equal(["denoise", "enhance"], pipeline.LastTimings.Select(t => t.Name));
        Assert.All(pipeline.LastTimings, t => Assert.True(t.Milliseconds >= 0));
    }

    [Fact]
    public void Cancelling_between_stages_throws_OperationCanceledException()
    {
        using var input = TestSupport.Uniform(16, 16, 1000);
        using var pipeline = new ProcessingPipeline();
        TestSupport.DisableAll(pipeline.Options);
        pipeline.Options.DenoiseEnabled = true;
        pipeline.Options.EnhanceEnabled = true;

        using var cts = new CancellationTokenSource();
        int stagesDone = 0;
        pipeline.ProgressChanged += (_, _) =>
        {
            stagesDone++;
            cts.Cancel(); // 첫 단계가 끝나면 취소한다
        };

        var error = Assert.Throws<OperationCanceledException>(() => pipeline.Process(input, null, cts.Token));
        Assert.Equal(cts.Token, error.CancellationToken);
        Assert.Equal(1, stagesDone);
    }

    [Fact]
    public void Exception_from_progress_handler_stops_processing_and_is_rethrown()
    {
        using var input = TestSupport.Uniform(16, 16, 1000);
        using var pipeline = new ProcessingPipeline();
        TestSupport.DisableAll(pipeline.Options);
        pipeline.Options.DenoiseEnabled = true;
        pipeline.Options.EnhanceEnabled = true;

        int stagesDone = 0;
        pipeline.ProgressChanged += (_, _) =>
        {
            stagesDone++;
            throw new InvalidOperationException("handler failed");
        };

        var error = Assert.Throws<InvalidOperationException>(() => pipeline.Process(input, null));
        Assert.Equal("handler failed", error.Message);
        Assert.Equal(1, stagesDone);
    }

    [Fact]
    public void Disposed_pipeline_and_inputs_are_rejected()
    {
        var pipeline = new ProcessingPipeline();
        using var input = TestSupport.Uniform(4, 4, 1);
        pipeline.Dispose();
        Assert.Throws<ObjectDisposedException>(() => pipeline.Process(input, null));

        using var live = new ProcessingPipeline();
        var disposedInput = TestSupport.Uniform(4, 4, 1);
        disposedInput.Dispose();
        Assert.Throws<ObjectDisposedException>(() => live.Process(disposedInput, null));
    }
}
