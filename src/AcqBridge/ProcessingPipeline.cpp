#include "ProcessingPipeline.h"

#include <memory>

#include <msclr/gcroot.h>

#include "acq/pipeline.h"

#include "Interop.h"

using namespace System;
using namespace System::Collections::Generic;
using namespace System::Threading;

namespace AcqBridge {
namespace Detail {

// Process 호출 한 번 동안의 상태. 네이티브 어댑터가 gcroot로 붙든다.
ref class CallContext sealed {
public:
    ProcessingPipeline^ Owner;
    CancellationToken Token;
    Exception^ HandlerError; // 진행률 처리기가 던진 예외
};

// 엔진의 IProgressSink를 받아 관리 이벤트와 CancellationToken으로 잇는 네이티브 어댑터.
class ProgressAdapter final : public acq::IProgressSink {
public:
    explicit ProgressAdapter(CallContext^ context) : context_(context) {}

    void onStageCompleted(int completed, int total, const char* stageName) override {
        CallContext^ context = context_;
        try {
            context->Owner->RaiseProgress(completed, total, gcnew String(stageName));
        } catch (Exception^ error) {
            // 관리 예외가 네이티브 엔진의 스택을 그대로 지나가게 두지 않는다.
            // 적어 두고 취소로 멈춘 뒤, Process에서 다시 던진다.
            context->HandlerError = error;
        }
    }

    bool isCancelled() override {
        CallContext^ context = context_;
        return context->HandlerError != nullptr || context->Token.IsCancellationRequested;
    }

private:
    msclr::gcroot<CallContext^> context_;
};

acq::PipelineConfig ToNative(PipelineOptions^ options) {
    acq::PipelineConfig config;
    config.offsetEnabled = options->OffsetEnabled;
    config.gainEnabled = options->GainEnabled;
    config.defectEnabled = options->DefectEnabled;
    config.denoiseEnabled = options->DenoiseEnabled;
    config.enhanceEnabled = options->EnhanceEnabled;
    config.denoiseDiameter = options->DenoiseDiameter;
    config.denoiseSigmaColor = options->DenoiseSigmaColor;
    config.denoiseSigmaSpace = options->DenoiseSigmaSpace;
    config.enhanceLevels = options->EnhanceLevels;
    config.enhanceDetailGain = options->EnhanceDetailGain;
    return config;
}

} // namespace Detail

PipelineOptions::PipelineOptions() {
    const acq::PipelineConfig defaults;
    OffsetEnabled = defaults.offsetEnabled;
    GainEnabled = defaults.gainEnabled;
    DefectEnabled = defaults.defectEnabled;
    DenoiseEnabled = defaults.denoiseEnabled;
    EnhanceEnabled = defaults.enhanceEnabled;
    DenoiseDiameter = defaults.denoiseDiameter;
    DenoiseSigmaColor = defaults.denoiseSigmaColor;
    DenoiseSigmaSpace = defaults.denoiseSigmaSpace;
    EnhanceLevels = defaults.enhanceLevels;
    EnhanceDetailGain = defaults.enhanceDetailGain;
}

ProcessingPipeline::ProcessingPipeline()
    : native_(new acq::Pipeline()),
      options_(gcnew PipelineOptions()),
      timings_(gcnew List<StageTiming>(0)) {}

ProcessingPipeline::~ProcessingPipeline() {
    this->!ProcessingPipeline();
}

ProcessingPipeline::!ProcessingPipeline() {
    acq::Pipeline* owned = native_;
    native_ = nullptr;
    delete owned;
}

void ProcessingPipeline::RaiseProgress(int completed, int total, String^ stageName) {
    ProgressChanged(this, gcnew StageProgressEventArgs(completed, total, stageName));
}

ManagedImage^ ProcessingPipeline::Process(ManagedImage^ input, CalibrationStore^ calibration) {
    return Process(input, calibration, CancellationToken::None);
}

ManagedImage^ ProcessingPipeline::Process(ManagedImage^ input, CalibrationStore^ calibration,
                                          CancellationToken cancellationToken) {
    if (input == nullptr) {
        throw gcnew ArgumentNullException("input");
    }
    if (native_ == nullptr) {
        throw gcnew ObjectDisposedException("ProcessingPipeline");
    }
    acq::ImageBuffer* nativeInput = input->Native();
    const acq::CalibrationSet* nativeCalibration = calibration != nullptr ? calibration->Native() : nullptr;

    Detail::CallContext^ context = gcnew Detail::CallContext();
    context->Owner = this;
    context->Token = cancellationToken;

    std::unique_ptr<acq::ImageBuffer> output(new acq::ImageBuffer());
    try {
        Detail::ProgressAdapter adapter(context);
        native_->setConfig(Detail::ToNative(options_));
        native_->process(*nativeInput, *output, nativeCalibration, &adapter);
    } catch (const acq::EngineError& error) {
        if (error.code() == acq::ErrorCode::Cancelled) {
            if (context->HandlerError != nullptr) {
                // 처리기의 예외를 원래 스택 정보와 함께 다시 던진다.
                System::Runtime::ExceptionServices::ExceptionDispatchInfo::Capture(context->HandlerError)->Throw();
            }
            throw gcnew OperationCanceledException(Detail::FromUtf8(error.what()), cancellationToken);
        }
        throw Detail::Translate(error);
    } catch (const std::exception& error) {
        throw Detail::Translate(error);
    }

    const std::vector<acq::StageTiming>& nativeTimings = native_->lastTimings();
    List<StageTiming>^ timings = gcnew List<StageTiming>(static_cast<int>(nativeTimings.size()));
    for (const acq::StageTiming& timing : nativeTimings) {
        StageTiming item;
        item.Name = gcnew String(timing.name);
        item.Milliseconds = timing.milliseconds;
        timings->Add(item);
    }
    timings_ = timings->AsReadOnly();

    GC::KeepAlive(input);
    GC::KeepAlive(calibration);
    GC::KeepAlive(this);
    return gcnew ManagedImage(output.release());
}

} // namespace AcqBridge
