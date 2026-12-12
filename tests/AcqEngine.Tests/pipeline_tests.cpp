#include <cmath>
#include <cstdio>
#include <string>
#include <vector>

#include "acq/pipeline.h"
#include "test_support.h"

using acq::CalibrationSet;
using acq::ErrorCode;
using acq::ImageBuffer;
using acq::Pipeline;
using acq::PipelineConfig;

namespace {

// 한 단계만 켠 설정.
PipelineConfig only(bool PipelineConfig::* stage) {
    PipelineConfig config;
    config.offsetEnabled = false;
    config.gainEnabled = false;
    config.defectEnabled = false;
    config.denoiseEnabled = false;
    config.enhanceEnabled = false;
    config.*stage = true;
    return config;
}

PipelineConfig allOff() {
    PipelineConfig config = only(&PipelineConfig::offsetEnabled);
    config.offsetEnabled = false;
    return config;
}

ImageBuffer run(const PipelineConfig& config, const ImageBuffer& input, const CalibrationSet* calibration = nullptr) {
    Pipeline pipeline;
    pipeline.setConfig(config);
    ImageBuffer output;
    pipeline.process(input, output, calibration);
    return output;
}

double standardDeviation(const ImageBuffer& image) {
    double sum = 0.0;
    double sumSquares = 0.0;
    for (std::size_t i = 0; i < image.pixelCount(); ++i) {
        const double v = image.data()[i];
        sum += v;
        sumSquares += v * v;
    }
    const double n = static_cast<double>(image.pixelCount());
    const double mean = sum / n;
    return std::sqrt(sumSquares / n - mean * mean);
}

// 시험마다 같은 값이 나오는 간단한 난수(선형 합동).
struct Lcg {
    std::uint32_t state = 12345u;
    int next(int range) {
        state = state * 1664525u + 1013904223u;
        return static_cast<int>((state >> 8) % static_cast<std::uint32_t>(range));
    }
};

class RecordingSink : public acq::IProgressSink {
public:
    int cancelAfter = -1; // 이 수만큼 단계가 끝나면 취소한다. -1이면 취소하지 않는다.
    std::vector<std::string> names;
    int lastTotal = 0;

    void onStageCompleted(int completed, int total, const char* stageName) override {
        EXPECT_EQ(completed, static_cast<int>(names.size()) + 1);
        names.emplace_back(stageName);
        lastTotal = total;
    }
    bool isCancelled() override { return cancelAfter >= 0 && static_cast<int>(names.size()) >= cancelAfter; }
};

} // namespace

TEST(Pipeline, AllStagesOffCopiesInput) {
    const ImageBuffer input = test::generate(9, 7, [](int x, int y) { return static_cast<std::uint16_t>(x * 1000 + y); });
    const ImageBuffer output = run(allOff(), input);
    ASSERT_EQ(output.width(), 9);
    ASSERT_EQ(output.height(), 7);
    EXPECT_NE(output.data(), input.data());
    for (std::size_t i = 0; i < input.pixelCount(); ++i) {
        EXPECT_EQ(output.data()[i], input.data()[i]);
    }
}

TEST(Pipeline, OffsetSubtractsDarkAndClampsAtZero) {
    CalibrationSet calibration;
    calibration.setDark(test::uniform(4, 4, 100));
    ImageBuffer input = test::uniform(4, 4, 1000);
    input.row(1)[2] = 40; // 다크보다 어두운 화소

    const ImageBuffer output = run(only(&PipelineConfig::offsetEnabled), input, &calibration);
    EXPECT_EQ(output.row(0)[0], 900);
    EXPECT_EQ(output.row(3)[3], 900);
    EXPECT_EQ(output.row(1)[2], 0);
}

TEST(Pipeline, GainFlattensSensitivityDifference) {
    // 왼쪽 절반이 오른쪽보다 두 배 민감한 디텍터. 플랫 평균은 1500.
    CalibrationSet calibration;
    calibration.setFlat(test::generate(8, 4, [](int x, int) { return static_cast<std::uint16_t>(x < 4 ? 2000 : 1000); }));
    const ImageBuffer input = test::uniform(8, 4, 1000);

    const ImageBuffer output = run(only(&PipelineConfig::gainEnabled), input, &calibration);
    EXPECT_EQ(output.row(0)[0], 750);  // 1000 * 1500 / 2000
    EXPECT_EQ(output.row(3)[7], 1500); // 1000 * 1500 / 1000
}

TEST(Pipeline, GainUsesDarkSubtractedFlat) {
    CalibrationSet calibration;
    calibration.setDark(test::uniform(8, 4, 100));
    calibration.setFlat(test::generate(8, 4, [](int x, int) { return static_cast<std::uint16_t>(x < 4 ? 2100 : 1100); }));
    // 같은 조사량을 받은 영상: 다크 100 위에 민감도만큼 신호가 얹힌다.
    const ImageBuffer input = test::generate(8, 4, [](int x, int) { return static_cast<std::uint16_t>(x < 4 ? 1100 : 600); });

    PipelineConfig config = only(&PipelineConfig::offsetEnabled);
    config.gainEnabled = true;
    const ImageBuffer output = run(config, input, &calibration);
    EXPECT_EQ(output.row(0)[0], 750); // (1100-100) * 1500 / 2000
    EXPECT_EQ(output.row(0)[7], 750); // (600-100) * 1500 / 1000
}

TEST(Pipeline, GainLeavesDeadFlatPixelsUntouched) {
    CalibrationSet calibration;
    ImageBuffer flat = test::uniform(4, 4, 1000);
    flat.row(2)[2] = 0;
    calibration.setFlat(flat);
    const ImageBuffer output = run(only(&PipelineConfig::gainEnabled), test::uniform(4, 4, 500), &calibration);
    EXPECT_EQ(output.row(2)[2], 500);
    EXPECT_EQ(output.row(0)[0], 500);
}

TEST(Pipeline, DefectPixelsAreFilledFromGoodNeighbours) {
    ImageBuffer input = test::uniform(6, 6, 500);
    input.row(2)[2] = 4000; // 가운데 불량
    input.row(0)[0] = 0;    // 모서리 불량
    input.row(4)[4] = 9000; // 지도에 없는 화소는 그대로 둔다
    std::vector<std::uint8_t> map(36, 0);
    map[2 * 6 + 2] = 1;
    map[0] = 1;
    CalibrationSet calibration;
    calibration.setDefectMap(map.data(), 6, 6);

    const ImageBuffer output = run(only(&PipelineConfig::defectEnabled), input, &calibration);
    EXPECT_EQ(output.row(2)[2], 500);
    EXPECT_EQ(output.row(0)[0], 500);
    EXPECT_EQ(output.row(4)[4], 9000);
}

TEST(Pipeline, DefectClusterUsesWiderWindow) {
    // 3x3 덩어리 전체가 불량이면 가운데 화소는 5x5 창의 정상 화소로 채운다.
    ImageBuffer input = test::uniform(9, 9, 700);
    std::vector<std::uint8_t> map(81, 0);
    for (int y = 3; y <= 5; ++y) {
        for (int x = 3; x <= 5; ++x) {
            map[static_cast<std::size_t>(y * 9 + x)] = 1;
            input.row(y)[x] = 0;
        }
    }
    CalibrationSet calibration;
    calibration.setDefectMap(map.data(), 9, 9);
    const ImageBuffer output = run(only(&PipelineConfig::defectEnabled), input, &calibration);
    EXPECT_EQ(output.row(4)[4], 700);
    EXPECT_EQ(output.row(3)[3], 700);
}

TEST(Pipeline, DenoiseKeepsUniformImage) {
    const ImageBuffer output = run(only(&PipelineConfig::denoiseEnabled), test::uniform(16, 16, 1234));
    for (std::size_t i = 0; i < output.pixelCount(); ++i) {
        EXPECT_EQ(output.data()[i], 1234);
    }
}

TEST(Pipeline, DenoiseReducesNoiseButKeepsEdge) {
    // 왼쪽 1000, 오른쪽 3000인 계단에 ±20 노이즈를 얹는다.
    Lcg random;
    const ImageBuffer noisy = test::generate(32, 32, [&](int x, int) {
        return static_cast<std::uint16_t>((x < 16 ? 1000 : 3000) + random.next(41) - 20);
    });
    const ImageBuffer output = run(only(&PipelineConfig::denoiseEnabled), noisy);

    auto sideDeviation = [](const ImageBuffer& image, int x0, int x1) {
        double sum = 0.0;
        double sumSquares = 0.0;
        int n = 0;
        for (int y = 0; y < image.height(); ++y) {
            for (int x = x0; x < x1; ++x) {
                const double v = image.row(y)[x];
                sum += v;
                sumSquares += v * v;
                ++n;
            }
        }
        const double mean = sum / n;
        return std::sqrt(sumSquares / n - mean * mean);
    };
    EXPECT_LT(sideDeviation(output, 0, 16), sideDeviation(noisy, 0, 16) * 0.7);
    EXPECT_LT(sideDeviation(output, 16, 32), sideDeviation(noisy, 16, 32) * 0.7);
    // 에지 바로 양옆 화소가 서로 섞이지 않는다.
    EXPECT_NEAR(output.row(10)[15], 1000, 25);
    EXPECT_NEAR(output.row(10)[16], 3000, 25);
}

TEST(Pipeline, EnhanceWithUnitGainReconstructsInput) {
    Lcg random;
    const ImageBuffer input = test::generate(37, 29, [&](int, int) { return static_cast<std::uint16_t>(2000 + random.next(3000)); });
    PipelineConfig config = only(&PipelineConfig::enhanceEnabled);
    config.enhanceDetailGain = 1.0;
    const ImageBuffer output = run(config, input);
    for (std::size_t i = 0; i < input.pixelCount(); ++i) {
        EXPECT_NEAR(output.data()[i], input.data()[i], 1);
    }
}

TEST(Pipeline, EnhanceKeepsUniformImage) {
    const ImageBuffer output = run(only(&PipelineConfig::enhanceEnabled), test::uniform(40, 40, 3000));
    for (std::size_t i = 0; i < output.pixelCount(); ++i) {
        EXPECT_NEAR(output.data()[i], 3000, 1);
    }
}

TEST(Pipeline, EnhanceRaisesLocalContrast) {
    // 평균 8000 위에 진폭 200짜리 줄무늬.
    const ImageBuffer input = test::generate(64, 64, [](int x, int) { return static_cast<std::uint16_t>(8000 + ((x / 2) % 2 == 0 ? 200 : -200)); });
    PipelineConfig config = only(&PipelineConfig::enhanceEnabled);
    config.enhanceDetailGain = 2.0;
    const ImageBuffer output = run(config, input);
    EXPECT_GT(standardDeviation(output), standardDeviation(input) * 1.5);
}

TEST(Pipeline, EnhanceHandlesTinyImages) {
    const ImageBuffer input = test::uniform(1, 1, 42);
    const ImageBuffer output = run(only(&PipelineConfig::enhanceEnabled), input);
    EXPECT_EQ(output.row(0)[0], 42);
}

TEST(Pipeline, OutputSaturatesAt16Bits) {
    CalibrationSet calibration;
    calibration.setFlat(test::generate(4, 1, [](int x, int) { return static_cast<std::uint16_t>(x == 0 ? 100 : 60000); }));
    const ImageBuffer output = run(only(&PipelineConfig::gainEnabled), test::uniform(4, 1, 60000), &calibration);
    EXPECT_EQ(output.row(0)[0], 65535);
}

TEST(Pipeline, InputAndOutputMayBeTheSameObject) {
    CalibrationSet calibration;
    calibration.setDark(test::uniform(4, 4, 100));
    ImageBuffer image = test::uniform(4, 4, 1000);
    Pipeline pipeline;
    pipeline.setConfig(only(&PipelineConfig::offsetEnabled));
    pipeline.process(image, image, &calibration);
    EXPECT_EQ(image.row(0)[0], 900);
}

TEST(Pipeline, ReportsProgressAndTimingsForEnabledStages) {
    CalibrationSet calibration;
    calibration.setDark(test::uniform(8, 8, 100));
    PipelineConfig config = only(&PipelineConfig::offsetEnabled);
    config.denoiseEnabled = true;
    config.enhanceEnabled = true;

    Pipeline pipeline;
    pipeline.setConfig(config);
    RecordingSink sink;
    ImageBuffer output;
    pipeline.process(test::uniform(8, 8, 1000), output, &calibration, &sink);

    const std::vector<std::string> expected{"offset", "denoise", "enhance"};
    EXPECT_EQ(sink.names, expected);
    EXPECT_EQ(sink.lastTotal, 3);
    ASSERT_EQ(pipeline.lastTimings().size(), 3u);
    EXPECT_STREQ(pipeline.lastTimings()[1].name, "denoise");
    for (const acq::StageTiming& timing : pipeline.lastTimings()) {
        EXPECT_GE(timing.milliseconds, 0.0);
    }
}

TEST(Pipeline, CancelStopsBetweenStages) {
    PipelineConfig config = only(&PipelineConfig::denoiseEnabled);
    config.enhanceEnabled = true;
    Pipeline pipeline;
    pipeline.setConfig(config);
    RecordingSink sink;
    sink.cancelAfter = 1;
    ImageBuffer output;
    const long long before = ImageBuffer::liveCount();
    test::expectError(ErrorCode::Cancelled, [&] { pipeline.process(test::uniform(8, 8, 1000), output, nullptr, &sink); });
    EXPECT_EQ(sink.names.size(), 1u);
    EXPECT_TRUE(output.empty());
    EXPECT_EQ(ImageBuffer::liveCount(), before); // 취소해도 새는 버퍼가 없다
}

TEST(Pipeline, RejectsBadInput) {
    Pipeline pipeline;
    ImageBuffer output;
    // 빈 입력
    test::expectError(ErrorCode::InvalidArgument, [&] { pipeline.process(ImageBuffer(), output); });
    // 보정 단계가 켜져 있는데 보정 데이터가 없음
    test::expectError(ErrorCode::CalibrationMissing, [&] { pipeline.process(test::uniform(4, 4, 1), output); });
    // 다크만 있고 플랫이 없음(기본 설정은 게인도 켜져 있다)
    CalibrationSet darkOnly;
    darkOnly.setDark(test::uniform(4, 4, 100));
    test::expectError(ErrorCode::CalibrationMissing, [&] { pipeline.process(test::uniform(4, 4, 1), output, &darkOnly); });
    // 크기가 다름
    pipeline.setConfig(only(&PipelineConfig::offsetEnabled));
    test::expectError(ErrorCode::SizeMismatch, [&] { pipeline.process(test::uniform(5, 4, 1), output, &darkOnly); });
}

TEST(Pipeline, RejectsBadConfig) {
    Pipeline pipeline;
    PipelineConfig config;
    config.denoiseDiameter = 0;
    test::expectError(ErrorCode::InvalidArgument, [&] { pipeline.setConfig(config); });
    config = PipelineConfig();
    config.denoiseSigmaColor = -1.0;
    test::expectError(ErrorCode::InvalidArgument, [&] { pipeline.setConfig(config); });
    config = PipelineConfig();
    config.enhanceLevels = 9;
    test::expectError(ErrorCode::InvalidArgument, [&] { pipeline.setConfig(config); });
    // 실패한 설정은 적용되지 않는다.
    EXPECT_EQ(pipeline.config().enhanceLevels, 4);
}

// 측정용. 평소에는 돌지 않는다.
// 실행: AcqEngine.Tests.exe --gtest_also_run_disabled_tests --gtest_filter=*Benchmark*
TEST(Pipeline, DISABLED_BenchmarkFullPipeline3000x3000) {
    const int size = 3000;
    Lcg random;
    const ImageBuffer input = test::generate(size, size, [&](int x, int y) {
        return static_cast<std::uint16_t>(2000 + (x + y) % 4000 + random.next(64));
    });
    CalibrationSet calibration;
    calibration.setDark(test::uniform(size, size, 100));
    calibration.setFlat(test::uniform(size, size, 20000));
    std::vector<std::uint8_t> map(static_cast<std::size_t>(size) * size, 0);
    for (std::size_t i = 0; i < map.size(); i += 9973) {
        map[i] = 1;
    }
    calibration.setDefectMap(map.data(), size, size);

    Pipeline pipeline;
    ImageBuffer output;
    for (int runIndex = 0; runIndex < 5; ++runIndex) {
        pipeline.process(input, output, &calibration);
        double total = 0.0;
        std::string line;
        for (const acq::StageTiming& timing : pipeline.lastTimings()) {
            total += timing.milliseconds;
            line += std::string(timing.name) + "=" + std::to_string(static_cast<int>(timing.milliseconds + 0.5)) + "ms ";
        }
        std::printf("run %d: %stotal=%dms\n", runIndex + 1, line.c_str(), static_cast<int>(total + 0.5));
    }
}
